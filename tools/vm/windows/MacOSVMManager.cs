// SPDX-License-Identifier: MIT
// Modern WPF Control Center for the Snapdragon ARM64 macOS 27 QEMU VM.
// Compiles standalone with Windows' built-in .NET Framework 4.x csc.exe (zero external deps).
//
// Features:
//   - Modern obsidian dark sidebar UI (high-DPI WPF) with live CPU/RAM/vGPU telemetry
//   - Adreno X1-85 vGPU orchestration (xm2v-server.exe: auto/dzn/qcvk) + SO_EXCLUSIVEADDRUSE
//   - Instant Pause/Resume (<1s, ~0% CPU) via QMP stop/cont + system tray integration
//   - Parallels-style Sharing & Integration:
//       * Built-in zero-admin HTTP Shared Folder bridge (127.0.0.1:8787 -> macOS 10.0.2.2:8787)
//         with HTML5 download + drag-and-drop upload from Safari back to Windows
//       * Window drag-and-drop file copy directly into Shared Folder
//       * Bidirectional Shared Clipboard (Windows <-> macOS via SSH pbcopy/pbpaste)
//       * Shared macOS Apps launcher (Coherence-lite) + Windows Desktop shortcut generator
//       * Quick key combos (Cmd+Space Spotlight, Cmd+Tab, Cmd+Q, Fullscreen), Screenshot, SSH terminal
//   - Full instacrash protection (running-QEMU conflict guard, live stderr streaming, exit code log)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace MacOSVMManager
{
    public class VmConfig
    {
        public string VmName { get; set; }
        public int RamMB { get; set; }
        public int CpuCores { get; set; }
        public string Accelerator { get; set; }
        public string DisplayMode { get; set; }
        public bool? EnableVgpu { get; set; }
        public string VgpuDriver { get; set; }
        public string AudioBackend { get; set; }
        public string QemuPath { get; set; }
        public string FirmwareCodePath { get; set; }
        public string FirmwareVarsPath { get; set; }
        public string BootDiskPath { get; set; }
        public string RootDiskPath { get; set; }
        public string DataDiskPath { get; set; }
        public bool RootReadOnly { get; set; }
        public bool AttachDataDisk { get; set; }
        public int DataDiskSizeGB { get; set; }
        public string ExtraArgs { get; set; }
        // Parallels-style integration options (optional, backwards-compatible)
        public bool? SharedFolderEnabled { get; set; }
        public string SharedFolderPath { get; set; }
        public int? SharedFolderPort { get; set; }
        public bool? SharedClipboardEnabled { get; set; }
        public int? SshPort { get; set; }
        public string SshUser { get; set; }
    }

    public class LogEntry
    {
        public string Time { get; set; }
        public string Tag { get; set; }
        public string Text { get; set; }
    }

    public class SharedFolderServer : IDisposable
    {
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private readonly string _rootDir;
        private readonly int _port;
        private readonly Action<string, string> _log;

        public bool IsRunning { get { return _running; } }
        public int Port { get { return _port; } }
        public string RootDir { get { return _rootDir; } }

        public SharedFolderServer(string rootDir, int port, Action<string, string> log)
        {
            _rootDir = rootDir;
            _port = port;
            _log = log;
        }

        public void Start()
        {
            if (_running) return;
            Directory.CreateDirectory(_rootDir);
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _running = true;
            _thread = new Thread(ListenLoop) { IsBackground = true };
            _thread.Start();
            _log("share", "Shared Folder HTTP bridge live at http://127.0.0.1:" + _port + " (macOS: http://10.0.2.2:" + _port + ") -> " + _rootDir);
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;
        }

        public void Dispose() { Stop(); }

        private void ListenLoop()
        {
            while (_running)
            {
                try
                {
                    var client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    client.SendTimeout = 10000;
                    var ns = client.GetStream();
                    var headerBytes = ReadHeaders(ns);
                    if (headerBytes == null || headerBytes.Length == 0) return;

                    string headerStr = Encoding.ASCII.GetString(headerBytes);
                    int splitIdx = headerStr.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    string headOnly = splitIdx >= 0 ? headerStr.Substring(0, splitIdx) : headerStr;
                    var lines = headOnly.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    var reqParts = lines[0].Split(' ');
                    if (reqParts.Length < 2) return;

                    string method = reqParts[0].ToUpperInvariant();
                    string rawPath = Uri.UnescapeDataString(reqParts[1].Split('?')[0]);
                    long contentLen = 0;
                    foreach (var line in lines)
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            long.TryParse(line.Substring(15).Trim(), out contentLen);
                    }

                    int bodyOffset = splitIdx >= 0 ? splitIdx + 4 : headerBytes.Length;
                    int bodyAlready = Math.Max(0, headerBytes.Length - bodyOffset);

                    if (method == "POST" && rawPath.StartsWith("/upload/", StringComparison.Ordinal))
                    {
                        string fname = Path.GetFileName(rawPath.Substring(8));
                        if (string.IsNullOrWhiteSpace(fname)) { SendText(ns, "400 Bad Request", "Missing filename"); return; }
                        string dst = Path.Combine(_rootDir, fname);
                        using (var fs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            if (bodyAlready > 0)
                            {
                                int take = (int)Math.Min(bodyAlready, contentLen > 0 ? contentLen : bodyAlready);
                                fs.Write(headerBytes, bodyOffset, take);
                                contentLen -= take;
                            }
                            var buf = new byte[65536];
                            while (contentLen > 0)
                            {
                                int r = ns.Read(buf, 0, (int)Math.Min(buf.Length, contentLen));
                                if (r <= 0) break;
                                fs.Write(buf, 0, r);
                                contentLen -= r;
                            }
                        }
                        _log("share", "Uploaded from macOS: " + fname);
                        SendText(ns, "200 OK", "OK");
                        return;
                    }

                    if (method == "GET" && (rawPath == "/" || rawPath == "/index.html"))
                    {
                        SendListing(ns);
                        return;
                    }

                    if (method == "GET")
                    {
                        string fname = Path.GetFileName(rawPath.TrimStart('/'));
                        string fpath = Path.Combine(_rootDir, fname);
                        if (string.IsNullOrEmpty(fname) || !File.Exists(fpath))
                        {
                            SendText(ns, "404 Not Found", "File not found");
                            return;
                        }
                        var fi = new FileInfo(fpath);
                        string hdr = "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=\"" +
                                     fname.Replace("\"", "") + "\"\r\nContent-Length: " + fi.Length + "\r\nConnection: close\r\n\r\n";
                        var hb = Encoding.ASCII.GetBytes(hdr);
                        ns.Write(hb, 0, hb.Length);
                        using (var fs = new FileStream(fpath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            fs.CopyTo(ns);
                        }
                        return;
                    }

                    SendText(ns, "405 Method Not Allowed", "Method not allowed");
                }
                catch { }
            }
        }

        private static byte[] ReadHeaders(NetworkStream ns)
        {
            using (var ms = new MemoryStream())
            {
                var buf = new byte[4096];
                int total = 0;
                while (total < 65536)
                {
                    int r = ns.Read(buf, 0, buf.Length);
                    if (r <= 0) break;
                    ms.Write(buf, 0, r);
                    total += r;
                    string s = Encoding.ASCII.GetString(ms.ToArray());
                    if (s.Contains("\r\n\r\n")) break;
                }
                return ms.ToArray();
            }
        }

        private void SendListing(NetworkStream ns)
        {
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>");
            sb.Append("<title>macOS VM Shared Folder</title>");
            sb.Append("<style>body{font-family:-apple-system,BlinkMacSystemFont,sans-serif;background:#0e1117;color:#f1f5f9;max-width:760px;margin:40px auto;padding:0 20px}");
            sb.Append("h1{font-size:22px;margin-bottom:6px}p.sub{color:#94a3b8;font-size:13px;margin-top:0}");
            sb.Append(".drop{border:2px dashed #334155;border-radius:12px;padding:24px;text-align:center;background:#131822;margin:20px 0;color:#94a3b8}");
            sb.Append("table{width:100%;border-collapse:collapse;background:#171d28;border-radius:12px;overflow:hidden}");
            sb.Append("th,td{padding:12px 16px;text-align:left;border-bottom:1px solid #232b3a;font-size:14px}");
            sb.Append("a{color:#60a5fa;text-decoration:none}a:hover{text-decoration:underline}tr:last-child td{border:none}</style></head><body>");
            sb.Append("<h1>Shared Folder · Windows Host</h1><p class='sub'>Files dropped into the VM Manager on Windows appear here automatically. Drop or choose files below to send back to Windows.</p>");
            sb.Append("<div class='drop'><input type='file' id='f' multiple> <button onclick='up()'>Upload to Windows</button> <span id='st'></span></div>");
            sb.Append("<table><tr><th>File</th><th>Size</th><th>Modified</th></tr>");
            if (Directory.Exists(_rootDir))
            {
                var files = new DirectoryInfo(_rootDir).GetFiles();
                Array.Sort(files, (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                foreach (var fi in files)
                {
                    string enc = WebUtility.HtmlEncode(fi.Name);
                    string url = "/" + Uri.EscapeDataString(fi.Name);
                    sb.Append("<tr><td><a href='").Append(url).Append("'>").Append(enc).Append("</a></td><td>")
                      .Append(FormatSize(fi.Length)).Append("</td><td>").Append(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")).Append("</td></tr>");
                }
                if (files.Length == 0) sb.Append("<tr><td colspan='3' style='color:#64748b'>Folder is empty. Drop files onto the VM Manager window on Windows!</td></tr>");
            }
            sb.Append("</table><script>async function up(){const fs=document.getElementById('f').files;const st=document.getElementById('st');");
            sb.Append("for(const f of fs){st.textContent='Uploading '+f.name+'...';await fetch('/upload/'+encodeURIComponent(f.name),{method:'POST',body:f});}");
            sb.Append("st.textContent='Done!';setTimeout(()=>location.reload(),400);}</script></body></html>");
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            string hdr = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hb, 0, hb.Length);
            ns.Write(body, 0, body.Length);
        }

        private static void SendText(NetworkStream ns, string status, string text)
        {
            byte[] body = Encoding.UTF8.GetBytes(text);
            string hdr = "HTTP/1.1 " + status + "\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hb, 0, hb.Length);
            ns.Write(body, 0, body.Length);
        }

        private static string FormatSize(long b)
        {
            if (b < 1024) return b + " B";
            if (b < 1024 * 1024) return (b / 1024.0).ToString("0.0") + " KB";
            if (b < 1024L * 1024 * 1024) return (b / (1024.0 * 1024.0)).ToString("0.0") + " MB";
            return (b / (1024.0 * 1024.0 * 1024.0)).ToString("0.00") + " GB";
        }
    }

    public class MainController
    {
        private const int QmpPort = 4444;
        private const int VgpuMuxPort = 7001;

        private readonly string _baseDir;
        private readonly string _configPath;
        private readonly EventWaitHandle _showEvent;
        private readonly Window _win;
        private readonly List<LogEntry> _logs = new List<LogEntry>();
        private readonly object _logLock = new object();

        private Process _qemuProc;
        private Process _vgpuProc;
        private SharedFolderServer _shareServer;
        private bool _isPaused;
        private bool _allowExit;
        private string _logFilter = "all";
        private string _lastClipboardHash = "";
        private volatile bool _sshReachable;
        private volatile bool _stopBackground;

        // Telemetry state
        private TimeSpan _lastQemuCpu = TimeSpan.Zero;
        private DateTime _lastCpuSample = DateTime.UtcNow;
        private readonly DispatcherTimer _telemetryTimer;
        private Thread _wakeThread;
        private Thread _clipThread;
        private Forms.NotifyIcon _trayIcon;
        private Forms.ToolStripMenuItem _trayPauseItem;

        // Controls bound from XAML
        private TextBlock _lblVmTitle, _lblStatusText, _lblHeroSub, _lblCpuVal, _lblRamVal, _lblVgpuVal, _lblIntVal;
        private Border _badgeStatus;
        private System.Windows.Shapes.Ellipse _dotStatus;
        private ProgressBar _barCpu, _barRam;
        private Button _btnStart, _btnPause, _btnStop, _btnShot;
        private ToggleButton _navOverview, _navApps, _navSharing, _navHardware, _navStorage, _navConsole;
        private Border _pageOverview, _pageApps, _pageSharing, _pageHardware, _pageStorage, _pageConsole;

        // Hardware controls
        private TextBox _txtVmName, _txtQemuPath, _txtExtraArgs;
        private Slider _sldRam, _sldCpu;
        private TextBlock _lblRamCfg, _lblCpuCfg, _lblRamHint;
        private ComboBox _cmbAccel, _cmbDisplay, _cmbVgpuDriver, _cmbAudio;
        private CheckBox _chkVgpu;

        // Storage controls
        private TextBox _txtBootDisk, _txtRootDisk, _txtDataDisk;
        private CheckBox _chkRootRo, _chkAttachData;
        private Slider _sldDiskGB;
        private TextBlock _lblDiskGB;

        // Sharing controls
        private CheckBox _chkSharedFolder, _chkSharedClipboard;
        private TextBox _txtSharedFolder, _txtSharePort, _txtSshPort, _txtSshUser;
        private TextBlock _lblShareStatus, _lblClipStatus, _lblAppStatus;

        // Console controls
        private TextBox _txtLog;

        // Overview quick status toggles
        private TextBlock _lblCardVgpu, _lblCardAudio, _lblCardClip, _lblCardShare;

        private const string MainXaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='macOS 27 VM Control Center'
        Width='1040' Height='700' MinWidth='900' MinHeight='600'
        WindowStartupLocation='CenterScreen'
        Background='#0E1117' Foreground='#F1F5F9'
        FontFamily='Segoe UI' AllowDrop='True'>
  <Window.Resources>
    <SolidColorBrush x:Key='BgSidebar' Color='#131822'/>
    <SolidColorBrush x:Key='BgCard' Color='#171D28'/>
    <SolidColorBrush x:Key='BgInput' Color='#0F141C'/>
    <SolidColorBrush x:Key='BorderSubtle' Color='#242D3E'/>
    <SolidColorBrush x:Key='TextPrimary' Color='#F1F5F9'/>
    <SolidColorBrush x:Key='TextMuted' Color='#94A3B8'/>
    <SolidColorBrush x:Key='Accent' Color='#3B82F6'/>

    <Style x:Key='NavItem' TargetType='ToggleButton'>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='Foreground' Value='#94A3B8'/>
      <Setter Property='FontSize' Value='13.5'/>
      <Setter Property='FontWeight' Value='Medium'/>
      <Setter Property='Height' Value='40'/>
      <Setter Property='Margin' Value='10,2'/>
      <Setter Property='Padding' Value='12,0'/>
      <Setter Property='HorizontalContentAlignment' Value='Left'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ToggleButton'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
              <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Left'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='#1C2433'/>
                <Setter Property='Foreground' Value='#E2E8F0'/>
              </Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='#21314B'/>
                <Setter Property='Foreground' Value='#FFFFFF'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Card' TargetType='Border'>
      <Setter Property='Background' Value='#171D28'/>
      <Setter Property='BorderBrush' Value='#242D3E'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='CornerRadius' Value='12'/>
      <Setter Property='Padding' Value='18'/>
    </Style>

    <Style x:Key='BtnPrimary' TargetType='Button'>
      <Setter Property='Background' Value='#2563EB'/>
      <Setter Property='Foreground' Value='White'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='Padding' Value='16,9'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Opacity' Value='0.9'/></Trigger>
              <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Bd' Property='Opacity' Value='0.4'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='BtnSecondary' TargetType='Button' BasedOn='{StaticResource BtnPrimary}'>
      <Setter Property='Background' Value='#1F2937'/>
      <Setter Property='Foreground' Value='#E2E8F0'/>
      <Setter Property='FontWeight' Value='Medium'/>
    </Style>

    <Style x:Key='BtnSuccess' TargetType='Button' BasedOn='{StaticResource BtnPrimary}'>
      <Setter Property='Background' Value='#16A34A'/>
    </Style>

    <Style x:Key='BtnAmber' TargetType='Button' BasedOn='{StaticResource BtnPrimary}'>
      <Setter Property='Background' Value='#D97706'/>
    </Style>

    <Style x:Key='BtnDanger' TargetType='Button' BasedOn='{StaticResource BtnPrimary}'>
      <Setter Property='Background' Value='#DC2626'/>
    </Style>

    <Style x:Key='AppTile' TargetType='Button'>
      <Setter Property='Background' Value='#171D28'/>
      <Setter Property='Foreground' Value='#F1F5F9'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Height' Value='82'/>
      <Setter Property='Margin' Value='0,0,10,10'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='#242D3E' BorderThickness='1' CornerRadius='12' Padding='14,10'>
              <ContentPresenter HorizontalAlignment='Left' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='#1E2736'/>
                <Setter TargetName='Bd' Property='BorderBrush' Value='#3B82F6'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='DarkInput' TargetType='TextBox'>
      <Setter Property='Background' Value='#0F141C'/>
      <Setter Property='Foreground' Value='#F1F5F9'/>
      <Setter Property='BorderBrush' Value='#2B364A'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Padding' Value='9,6'/>
      <Setter Property='CaretBrush' Value='White'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
    </Style>

    <Style TargetType='ProgressBar'>
      <Setter Property='Height' Value='6'/>
      <Setter Property='Background' Value='#0F141C'/>
      <Setter Property='Foreground' Value='#3B82F6'/>
      <Setter Property='BorderThickness' Value='0'/>
    </Style>

    <Style TargetType='CheckBox'>
      <Setter Property='Foreground' Value='#E2E8F0'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
    </Style>
  </Window.Resources>

  <Grid>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='228'/>
      <ColumnDefinition Width='*'/>
    </Grid.ColumnDefinitions>

    <!-- SIDEBAR -->
    <Border Grid.Column='0' Background='#131822' BorderBrush='#242D3E' BorderThickness='0,0,1,0'>
      <DockPanel>
        <StackPanel DockPanel.Dock='Top' Margin='18,22,18,18'>
          <StackPanel Orientation='Horizontal'>
            <Border Width='34' Height='34' CornerRadius='9' Background='#2563EB'>
              <TextBlock Text='&#x25C8;' Foreground='White' FontSize='18' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <StackPanel Margin='10,0,0,0' VerticalAlignment='Center'>
              <TextBlock Text='macOS 27 VM' FontSize='15' FontWeight='Bold' Foreground='White'/>
              <TextBlock Text='Control Center' FontSize='11' Foreground='#64748B'/>
            </StackPanel>
          </StackPanel>
        </StackPanel>

        <StackPanel DockPanel.Dock='Bottom' Margin='14,10,14,16'>
          <Border Background='#171D28' BorderBrush='#242D3E' BorderThickness='1' CornerRadius='10' Padding='12,10'>
            <StackPanel>
              <TextBlock Text='HOST PLATFORM' FontSize='10' FontWeight='Bold' Foreground='#64748B'/>
              <TextBlock Text='Snapdragon X Elite' FontSize='12.5' FontWeight='SemiBold' Foreground='#E2E8F0' Margin='0,3,0,0'/>
              <TextBlock Text='Adreno X1-85 · WHPX ARM64' FontSize='11' Foreground='#94A3B8' Margin='0,1,0,0'/>
            </StackPanel>
          </Border>
        </StackPanel>

        <StackPanel>
          <TextBlock Text='WORKSPACE' FontSize='10' FontWeight='Bold' Foreground='#64748B' Margin='22,4,0,6'/>
          <ToggleButton x:Name='NavOverview' Style='{StaticResource NavItem}' IsChecked='True' Content='&#xE80F;   Overview' FontFamily='Segoe MDL2 Assets, Segoe UI'/>
          <ToggleButton x:Name='NavApps' Style='{StaticResource NavItem}' Content='&#xE71D;   Apps &amp; Coherence' FontFamily='Segoe MDL2 Assets, Segoe UI'/>
          <ToggleButton x:Name='NavSharing' Style='{StaticResource NavItem}' Content='&#xE898;   Sharing &amp; Clipboard' FontFamily='Segoe MDL2 Assets, Segoe UI'/>
          <TextBlock Text='CONFIGURATION' FontSize='10' FontWeight='Bold' Foreground='#64748B' Margin='22,18,0,6'/>
          <ToggleButton x:Name='NavHardware' Style='{StaticResource NavItem}' Content='&#xE950;   Hardware &amp; GPU' FontFamily='Segoe MDL2 Assets, Segoe UI'/>
          <ToggleButton x:Name='NavStorage' Style='{StaticResource NavItem}' Content='&#xEDA2;   Storage &amp; Disks' FontFamily='Segoe MDL2 Assets, Segoe UI'/>
          <ToggleButton x:Name='NavConsole' Style='{StaticResource NavItem}' Content='&#xE756;   Console &amp; Logs' FontFamily='Segoe MDL2 Assets, Segoe UI'/>
        </StackPanel>
      </DockPanel>
    </Border>

    <!-- CONTENT AREA -->
    <Grid Grid.Column='1' Margin='26,22,26,22'>
      <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='*'/>
      </Grid.RowDefinitions>

      <!-- TOP HEADER -->
      <DockPanel Grid.Row='0' Margin='0,0,0,18'>
        <Border x:Name='BadgeStatus' DockPanel.Dock='Right' Background='#2A1619' BorderBrush='#5A2329' BorderThickness='1' CornerRadius='14' Padding='12,5' VerticalAlignment='Center'>
          <StackPanel Orientation='Horizontal'>
            <Ellipse x:Name='DotStatus' Width='8' Height='8' Fill='#EF4444' Margin='0,0,7,0'/>
            <TextBlock x:Name='LblStatusText' Text='Stopped' FontSize='12' FontWeight='SemiBold' Foreground='#FCA5A5'/>
          </StackPanel>
        </Border>
        <StackPanel>
          <TextBlock x:Name='LblVmTitle' Text='macOS 27 (Vivobook S15)' FontSize='22' FontWeight='Bold' Foreground='White'/>
          <TextBlock x:Name='LblHeroSub' Text='6 vCPU · 4 GB RAM · Adreno X1-85 (dzn) · VirtIO-SND' FontSize='12.5' Foreground='#94A3B8' Margin='0,3,0,0'/>
        </StackPanel>
      </DockPanel>

      <!-- PAGES -->
      <Grid Grid.Row='1'>
        <!-- OVERVIEW PAGE -->
        <Border x:Name='PageOverview' Visibility='Visible'>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <!-- Primary Action Bar -->
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <DockPanel>
                  <WrapPanel DockPanel.Dock='Left'>
                    <Button x:Name='BtnStart' Style='{StaticResource BtnSuccess}' Content='&#x25B6;  Start macOS' Margin='0,0,10,0' MinWidth='136'/>
                    <Button x:Name='BtnPause' Style='{StaticResource BtnAmber}' Content='&#x23F8;  Pause (0% CPU)' Margin='0,0,10,0' MinWidth='148' IsEnabled='False'/>
                    <Button x:Name='BtnStop' Style='{StaticResource BtnDanger}' Content='&#x25A0;  Stop VM' Margin='0,0,10,0' MinWidth='110' IsEnabled='False'/>
                    <Button x:Name='BtnShot' Style='{StaticResource BtnSecondary}' Content='Screenshot' MinWidth='104'/>
                  </WrapPanel>
                  <TextBlock Text='Tip: Drop files anywhere here to send to macOS' Foreground='#64748B' FontSize='12' VerticalAlignment='Center' HorizontalAlignment='Right' Margin='12,0,0,0'/>
                </DockPanel>
              </Border>

              <!-- Telemetry Grid -->
              <UniformGrid Columns='4' Margin='0,0,0,14'>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='CPU ACTIVITY' FontSize='10.5' FontWeight='Bold' Foreground='#64748B'/>
                    <TextBlock x:Name='LblCpuVal' Text='0%' FontSize='22' FontWeight='Bold' Foreground='White' Margin='0,6,0,8'/>
                    <ProgressBar x:Name='BarCpu' Maximum='100' Value='0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='MEMORY USED' FontSize='10.5' FontWeight='Bold' Foreground='#64748B'/>
                    <TextBlock x:Name='LblRamVal' Text='0 MB' FontSize='22' FontWeight='Bold' Foreground='White' Margin='0,6,0,8'/>
                    <ProgressBar x:Name='BarRam' Maximum='4096' Value='0' Foreground='#22C55E'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='vGPU WORKERS' FontSize='10.5' FontWeight='Bold' Foreground='#64748B'/>
                    <TextBlock x:Name='LblVgpuVal' Text='Idle' FontSize='22' FontWeight='Bold' Foreground='White' Margin='0,6,0,4'/>
                    <TextBlock Text='Adreno X1-85 (dzn)' FontSize='11.5' Foreground='#94A3B8'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}'>
                  <StackPanel>
                    <TextBlock Text='INTEGRATION' FontSize='10.5' FontWeight='Bold' Foreground='#64748B'/>
                    <TextBlock x:Name='LblIntVal' Text='Ready' FontSize='22' FontWeight='Bold' Foreground='#60A5FA' Margin='0,6,0,4'/>
                    <TextBlock Text='Tray · Share · SSH' FontSize='11.5' Foreground='#94A3B8'/>
                  </StackPanel>
                </Border>
              </UniformGrid>

              <!-- Feature Cards -->
              <UniformGrid Columns='2' Margin='0,0,0,14'>
                <Border Style='{StaticResource Card}' Margin='0,0,10,10'>
                  <StackPanel>
                    <TextBlock Text='Adreno X1-85 vGPU' FontSize='14.5' FontWeight='SemiBold' Foreground='White'/>
                    <TextBlock x:Name='LblCardVgpu' Text='Auto (D3D12 / dzn) · 0 crashes · 16 FPS peak' FontSize='12.5' Foreground='#94A3B8' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,0,10'>
                  <StackPanel>
                    <TextBlock Text='Audio &amp; Networking' FontSize='14.5' FontWeight='SemiBold' Foreground='White'/>
                    <TextBlock x:Name='LblCardAudio' Text='VirtIO-SND (dsound) · SLIRP Ethernet (en0)' FontSize='12.5' Foreground='#94A3B8' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='Shared Clipboard' FontSize='14.5' FontWeight='SemiBold' Foreground='White'/>
                    <TextBlock x:Name='LblCardClip' Text='Bidirectional Windows &#x2194; macOS (SSH)' FontSize='12.5' Foreground='#94A3B8' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}'>
                  <StackPanel>
                    <TextBlock Text='Shared Folder Bridge' FontSize='14.5' FontWeight='SemiBold' Foreground='White'/>
                    <TextBlock x:Name='LblCardShare' Text='http://10.0.2.2:8787 (upload &amp; download)' FontSize='12.5' Foreground='#94A3B8' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
              </UniformGrid>

              <!-- Drag & Drop target card -->
              <Border Style='{StaticResource Card}' BorderBrush='#334155' Background='#121822' AllowDrop='True' x:Name='DropZone'>
                <StackPanel HorizontalAlignment='Center' Margin='0,6'>
                  <TextBlock Text='Drag &amp; Drop Files to Send to macOS' FontSize='14' FontWeight='SemiBold' Foreground='#E2E8F0' HorizontalAlignment='Center'/>
                  <TextBlock Text='Files are instantly placed in your Shared Folder and downloadable in Safari at http://10.0.2.2:8787' FontSize='12' Foreground='#64748B' HorizontalAlignment='Center' Margin='0,4,0,0'/>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- APPS & COHERENCE PAGE -->
        <Border x:Name='PageApps' Visibility='Collapsed'>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='macOS App Launcher (Coherence-lite)' FontSize='15.5' FontWeight='SemiBold' Foreground='White'/>
                  <TextBlock Text='Launch macOS apps directly from Windows or the tray menu via SSH (127.0.0.1:2222). Requires Remote Login enabled in macOS System Settings.' FontSize='12.5' Foreground='#94A3B8' Margin='0,4,0,14' TextWrapping='Wrap'/>
                  <UniformGrid Columns='4'>
                    <Button Style='{StaticResource AppTile}' Tag='Finder' x:Name='BtnAppFinder'><StackPanel><TextBlock Text='Finder' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='File manager' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Safari' x:Name='BtnAppSafari'><StackPanel><TextBlock Text='Safari' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Web browser' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Terminal' x:Name='BtnAppTerminal'><StackPanel><TextBlock Text='Terminal' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Shell console' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='System Settings' x:Name='BtnAppSettings'><StackPanel><TextBlock Text='Settings' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Preferences' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Activity Monitor' x:Name='BtnAppActivity'><StackPanel><TextBlock Text='Activity' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Task monitor' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='TextEdit' x:Name='BtnAppTextEdit'><StackPanel><TextBlock Text='TextEdit' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Notes &amp; text' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Notes' x:Name='BtnAppNotes'><StackPanel><TextBlock Text='Notes' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Apple Notes' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Preview' x:Name='BtnAppPreview'><StackPanel><TextBlock Text='Preview' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='PDF &amp; images' FontSize='11' Foreground='#94A3B8'/></StackPanel></Button>
                  </UniformGrid>
                  <TextBlock x:Name='LblAppStatus' Text='Status: Start macOS and enable Remote Login (SSH) to launch apps directly.' FontSize='12' Foreground='#64748B' Margin='0,4,0,0'/>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Quick macOS Shortcuts &amp; Actions' FontSize='15' FontWeight='SemiBold' Foreground='White' Margin='0,0,0,10'/>
                  <WrapPanel>
                    <Button x:Name='BtnKeySpotlight' Style='{StaticResource BtnSecondary}' Content='Spotlight (Cmd+Space)' Margin='0,0,8,8'/>
                    <Button x:Name='BtnKeyCmdTab' Style='{StaticResource BtnSecondary}' Content='App Switcher (Cmd+Tab)' Margin='0,0,8,8'/>
                    <Button x:Name='BtnKeyCmdQ' Style='{StaticResource BtnSecondary}' Content='Quit App (Cmd+Q)' Margin='0,0,8,8'/>
                    <Button x:Name='BtnKeyFullscreen' Style='{StaticResource BtnSecondary}' Content='Toggle Fullscreen' Margin='0,0,8,8'/>
                    <Button x:Name='BtnOpenSsh' Style='{StaticResource BtnPrimary}' Content='Open SSH Shell' Margin='0,0,8,8'/>
                    <Button x:Name='BtnPinShortcuts' Style='{StaticResource BtnSecondary}' Content='Pin Apps to Desktop' Margin='0,0,8,8'/>
                  </WrapPanel>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- SHARING & CLIPBOARD PAGE -->
        <Border x:Name='PageSharing' Visibility='Collapsed'>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Shared Folder (Zero-Setup HTTP Bridge)' FontSize='15.5' FontWeight='SemiBold' Foreground='White'/>
                  <TextBlock Text='Serves a clean web file manager with upload &amp; download directly to macOS Safari at http://10.0.2.2:8787 (no admin or drivers needed).' FontSize='12.5' Foreground='#94A3B8' Margin='0,4,0,12' TextWrapping='Wrap'/>
                  <CheckBox x:Name='ChkSharedFolder' Content='Enable Shared Folder Bridge automatically' IsChecked='True' Margin='0,0,0,12'/>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width='*'/>
                      <ColumnDefinition Width='Auto'/>
                      <ColumnDefinition Width='Auto'/>
                    </Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtSharedFolder' Style='{StaticResource DarkInput}' Grid.Column='0' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseShare' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1' Margin='0,0,8,0'/>
                    <Button x:Name='BtnOpenShare' Style='{StaticResource BtnPrimary}' Content='Open Folder' Grid.Column='2'/>
                  </Grid>
                  <StackPanel Orientation='Horizontal'>
                    <TextBlock Text='Bridge Port:' VerticalAlignment='Center' Foreground='#94A3B8' Margin='0,0,8,0'/>
                    <TextBox x:Name='TxtSharePort' Style='{StaticResource DarkInput}' Width='80' Text='8787'/>
                    <Button x:Name='BtnCopyShareUrl' Style='{StaticResource BtnSecondary}' Content='Copy macOS URL' Margin='12,0,0,0'/>
                    <TextBlock x:Name='LblShareStatus' Text='' Foreground='#22C55E' VerticalAlignment='Center' Margin='12,0,0,0' FontSize='12'/>
                  </StackPanel>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Shared Clipboard (Windows &#x2194; macOS)' FontSize='15.5' FontWeight='SemiBold' Foreground='White'/>
                  <TextBlock Text='Syncs text clipboard bidirectionally over SSH (pbcopy / pbpaste). Uses key auth or ssh-agent for unattended background sync.' FontSize='12.5' Foreground='#94A3B8' Margin='0,4,0,12' TextWrapping='Wrap'/>
                  <CheckBox x:Name='ChkSharedClipboard' Content='Enable automatic background clipboard sync' IsChecked='True' Margin='0,0,0,12'/>
                  <WrapPanel>
                    <Button x:Name='BtnClipPush' Style='{StaticResource BtnPrimary}' Content='Push Windows &#x2192; macOS' Margin='0,0,8,0'/>
                    <Button x:Name='BtnClipPull' Style='{StaticResource BtnSecondary}' Content='Pull macOS &#x2192; Windows' Margin='0,0,12,0'/>
                    <TextBlock x:Name='LblClipStatus' Text='Waiting for SSH' Foreground='#94A3B8' VerticalAlignment='Center' FontSize='12.5'/>
                  </WrapPanel>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}'>
                <StackPanel>
                  <TextBlock Text='Guest SSH Connection' FontSize='15' FontWeight='SemiBold' Foreground='White' Margin='0,0,0,10'/>
                  <StackPanel Orientation='Horizontal'>
                    <TextBlock Text='Port:' VerticalAlignment='Center' Foreground='#94A3B8' Margin='0,0,8,0'/>
                    <TextBox x:Name='TxtSshPort' Style='{StaticResource DarkInput}' Width='80' Text='2222' Margin='0,0,16,0'/>
                    <TextBlock Text='User:' VerticalAlignment='Center' Foreground='#94A3B8' Margin='0,0,8,0'/>
                    <TextBox x:Name='TxtSshUser' Style='{StaticResource DarkInput}' Width='120' Text='macos' Margin='0,0,16,0'/>
                    <Button x:Name='BtnTestSsh' Style='{StaticResource BtnSecondary}' Content='Test Connection'/>
                  </StackPanel>
                  <TextBlock Text='Default VM login: macos / macos. Enable System Settings &#x2192; General &#x2192; Sharing &#x2192; Remote Login inside macOS.' FontSize='11.5' Foreground='#64748B' Margin='0,10,0,0'/>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- HARDWARE & GPU PAGE -->
        <Border x:Name='PageHardware' Visibility='Collapsed'>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Compute &amp; Memory' FontSize='15.5' FontWeight='SemiBold' Foreground='White' Margin='0,0,0,12'/>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
                    <TextBlock Text='VM Name' VerticalAlignment='Center' Foreground='#94A3B8'/>
                    <TextBox x:Name='TxtVmName' Style='{StaticResource DarkInput}' Grid.Column='1'/>
                  </Grid>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/><ColumnDefinition Width='95'/></Grid.ColumnDefinitions>
                    <TextBlock Text='Memory (RAM)' VerticalAlignment='Center' Foreground='#94A3B8'/>
                    <Slider x:Name='SldRam' Grid.Column='1' Minimum='2048' Maximum='12288' TickFrequency='512' IsSnapToTickEnabled='True' VerticalAlignment='Center' Margin='0,0,14,0'/>
                    <TextBlock x:Name='LblRamCfg' Grid.Column='2' Text='4096 MB' FontWeight='SemiBold' VerticalAlignment='Center' HorizontalAlignment='Right'/>
                  </Grid>
                  <TextBlock x:Name='LblRamHint' Text='Optimal for 16 GB hosts (leaves plenty of RAM for Windows &amp; Adreno D3D12 shader workers).' FontSize='11.5' Foreground='#22C55E' Margin='170,-6,0,12'/>
                  <Grid>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/><ColumnDefinition Width='95'/></Grid.ColumnDefinitions>
                    <TextBlock Text='Processor Cores' VerticalAlignment='Center' Foreground='#94A3B8'/>
                    <Slider x:Name='SldCpu' Grid.Column='1' Minimum='1' Maximum='12' TickFrequency='1' IsSnapToTickEnabled='True' VerticalAlignment='Center' Margin='0,0,14,0'/>
                    <TextBlock x:Name='LblCpuCfg' Grid.Column='2' Text='6 vCPUs' FontWeight='SemiBold' VerticalAlignment='Center' HorizontalAlignment='Right'/>
                  </Grid>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Graphics, vGPU &amp; Audio' FontSize='15.5' FontWeight='SemiBold' Foreground='White' Margin='0,0,0,12'/>
                  <CheckBox x:Name='ChkVgpu' Content='Enable Adreno X1-85 Hardware vGPU Acceleration (xm2v-server)' IsChecked='True' Margin='0,0,0,12'/>
                  <UniformGrid Columns='2' Margin='0,0,0,8'>
                    <StackPanel Margin='0,0,12,10'>
                      <TextBlock Text='vGPU Backend' FontSize='12' Foreground='#94A3B8' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbVgpuDriver' Height='32'/>
                    </StackPanel>
                    <StackPanel Margin='0,0,0,10'>
                      <TextBlock Text='Hypervisor Accelerator' FontSize='12' Foreground='#94A3B8' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbAccel' Height='32'/>
                    </StackPanel>
                    <StackPanel Margin='0,0,12,0'>
                      <TextBlock Text='Display Controller' FontSize='12' Foreground='#94A3B8' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbDisplay' Height='32'/>
                    </StackPanel>
                    <StackPanel>
                      <TextBlock Text='Audio Backend (VirtIO-SND)' FontSize='12' Foreground='#94A3B8' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbAudio' Height='32'/>
                    </StackPanel>
                  </UniformGrid>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}'>
                <StackPanel>
                  <TextBlock Text='Advanced' FontSize='15' FontWeight='SemiBold' Foreground='White' Margin='0,0,0,10'/>
                  <Grid Margin='0,0,0,10'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='140'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBlock Text='QEMU Executable' VerticalAlignment='Center' Foreground='#94A3B8'/>
                    <TextBox x:Name='TxtQemuPath' Style='{StaticResource DarkInput}' Grid.Column='1' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseQemu' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='2'/>
                  </Grid>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='140'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
                    <TextBlock Text='Extra Flags' VerticalAlignment='Center' Foreground='#94A3B8'/>
                    <TextBox x:Name='TxtExtraArgs' Style='{StaticResource DarkInput}' Grid.Column='1'/>
                  </Grid>
                  <Button x:Name='BtnSaveHw' Style='{StaticResource BtnPrimary}' Content='Save Settings' HorizontalAlignment='Right' MinWidth='140'/>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- STORAGE PAGE -->
        <Border x:Name='PageStorage' Visibility='Collapsed'>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Virtual Disks' FontSize='15.5' FontWeight='SemiBold' Foreground='White' Margin='0,0,0,14'/>
                  <TextBlock Text='Boot ESP Image (virtio-blk-pci)' FontSize='12' Foreground='#94A3B8' Margin='0,0,0,4'/>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtBootDisk' Style='{StaticResource DarkInput}' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseBoot' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1'/>
                  </Grid>
                  <TextBlock Text='macOS Root Container (os-full.raw)' FontSize='12' Foreground='#94A3B8' Margin='0,0,0,4'/>
                  <Grid Margin='0,0,0,8'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtRootDisk' Style='{StaticResource DarkInput}' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseRoot' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1'/>
                  </Grid>
                  <CheckBox x:Name='ChkRootRo' Content='Mount root container read-only' Margin='0,0,0,14'/>
                  <TextBlock Text='User Data Virtual Disk (secondary slot 27)' FontSize='12' Foreground='#94A3B8' Margin='0,0,0,4'/>
                  <Grid Margin='0,0,0,8'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtDataDisk' Style='{StaticResource DarkInput}' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseData' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1'/>
                  </Grid>
                  <CheckBox x:Name='ChkAttachData' Content='Attach user data virtual disk on boot'/>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}'>
                <StackPanel>
                  <TextBlock Text='Disk &amp; Firmware Tools' FontSize='15' FontWeight='SemiBold' Foreground='White' Margin='0,0,0,12'/>
                  <Grid Margin='0,0,0,14'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/><ColumnDefinition Width='80'/></Grid.ColumnDefinitions>
                    <TextBlock Text='New Virtual Disk Size' VerticalAlignment='Center' Foreground='#94A3B8'/>
                    <Slider x:Name='SldDiskGB' Grid.Column='1' Minimum='1' Maximum='256' Value='15' IsSnapToTickEnabled='True' TickFrequency='1' VerticalAlignment='Center' Margin='0,0,14,0'/>
                    <TextBlock x:Name='LblDiskGB' Grid.Column='2' Text='15 GB' FontWeight='SemiBold' VerticalAlignment='Center' HorizontalAlignment='Right'/>
                  </Grid>
                  <WrapPanel>
                    <Button x:Name='BtnCreateDisk' Style='{StaticResource BtnPrimary}' Content='Create Data Disk' Margin='0,0,10,8'/>
                    <Button x:Name='BtnSaveStorage' Style='{StaticResource BtnSecondary}' Content='Save Settings' Margin='0,0,10,8'/>
                    <Button x:Name='BtnResetNvram' Style='{StaticResource BtnSecondary}' Content='Reset NVRAM' Margin='0,0,10,8'/>
                    <Button x:Name='BtnWipeSetup' Style='{StaticResource BtnDanger}' Content='Wipe &amp; Run Setup' Margin='0,0,10,8'/>
                    <Button x:Name='BtnOpenFolder' Style='{StaticResource BtnSecondary}' Content='Open VM Folder' Margin='0,0,0,8'/>
                  </WrapPanel>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- CONSOLE & LOGS PAGE -->
        <Border x:Name='PageConsole' Visibility='Collapsed' Style='{StaticResource Card}' Padding='14'>
          <DockPanel>
            <DockPanel DockPanel.Dock='Top' Margin='0,0,0,10'>
              <WrapPanel DockPanel.Dock='Left'>
                <Button x:Name='BtnFiltAll' Style='{StaticResource BtnPrimary}' Content='All' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnFiltQemu' Style='{StaticResource BtnSecondary}' Content='QEMU' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnFiltVgpu' Style='{StaticResource BtnSecondary}' Content='vGPU' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnFiltShare' Style='{StaticResource BtnSecondary}' Content='Sharing' Padding='12,5' Margin='0,0,6,0'/>
              </WrapPanel>
              <WrapPanel HorizontalAlignment='Right'>
                <Button x:Name='BtnCopyLog' Style='{StaticResource BtnSecondary}' Content='Copy Log' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnClearLog' Style='{StaticResource BtnSecondary}' Content='Clear' Padding='12,5'/>
              </WrapPanel>
            </DockPanel>
            <TextBox x:Name='TxtLog' Background='#0A0D12' Foreground='#CBD5E1' BorderBrush='#1E293B' BorderThickness='1'
                     FontFamily='Cascadia Mono, Consolas' FontSize='11.5' IsReadOnly='True' TextWrapping='NoWrap'
                     VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Auto' Padding='10'/>
          </DockPanel>
        </Border>
      </Grid>
    </Grid>
  </Grid>
</Window>";

        public MainController(EventWaitHandle showEvent)
        {
            _showEvent = showEvent;
            _baseDir = ResolveBaseDir();
            _configPath = Path.Combine(_baseDir, "vm-launcher-config.json");

            _win = (Window)XamlReader.Parse(MainXaml);
            BindControls();
            WireEvents();
            BuildTray();
            LoadConfig();
            StartSharedFolderIfEnabled();
            StartWakeListener();
            StartClipboardSyncLoop();

            _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _telemetryTimer.Tick += (s, e) => UpdateTelemetry();
            _telemetryTimer.Start();

            _win.Closing += (s, e) =>
            {
                if (!_allowExit && _isPaused && _qemuProc != null && !_qemuProc.HasExited)
                {
                    e.Cancel = true;
                    _win.Hide();
                    return;
                }
                _stopBackground = true;
                try { _showEvent.Set(); } catch { }
                if (_shareServer != null) _shareServer.Dispose();
                StopVm();
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            };
        }

        public Window Window { get { return _win; } }

        private static string ResolveBaseDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(exeDir, "qemu", "qemu-system-aarch64.exe"))) return exeDir;
            string link = Path.Combine(exeDir, "vm-base.txt");
            if (File.Exists(link))
            {
                string linked = File.ReadAllText(link).Trim();
                if (Directory.Exists(linked)) return linked;
            }
            return exeDir;
        }

        private T F<T>(string name) where T : class { return (T)_win.FindName(name); }

        private void BindControls()
        {
            _lblVmTitle = F<TextBlock>("LblVmTitle");
            _lblHeroSub = F<TextBlock>("LblHeroSub");
            _badgeStatus = F<Border>("BadgeStatus");
            _dotStatus = F<System.Windows.Shapes.Ellipse>("DotStatus");
            _lblStatusText = F<TextBlock>("LblStatusText");
            _lblCpuVal = F<TextBlock>("LblCpuVal");
            _lblRamVal = F<TextBlock>("LblRamVal");
            _lblVgpuVal = F<TextBlock>("LblVgpuVal");
            _lblIntVal = F<TextBlock>("LblIntVal");
            _barCpu = F<ProgressBar>("BarCpu");
            _barRam = F<ProgressBar>("BarRam");
            _btnStart = F<Button>("BtnStart");
            _btnPause = F<Button>("BtnPause");
            _btnStop = F<Button>("BtnStop");
            _btnShot = F<Button>("BtnShot");

            _navOverview = F<ToggleButton>("NavOverview");
            _navApps = F<ToggleButton>("NavApps");
            _navSharing = F<ToggleButton>("NavSharing");
            _navHardware = F<ToggleButton>("NavHardware");
            _navStorage = F<ToggleButton>("NavStorage");
            _navConsole = F<ToggleButton>("NavConsole");

            _pageOverview = F<Border>("PageOverview");
            _pageApps = F<Border>("PageApps");
            _pageSharing = F<Border>("PageSharing");
            _pageHardware = F<Border>("PageHardware");
            _pageStorage = F<Border>("PageStorage");
            _pageConsole = F<Border>("PageConsole");

            _txtVmName = F<TextBox>("TxtVmName");
            _sldRam = F<Slider>("SldRam");
            _sldCpu = F<Slider>("SldCpu");
            _lblRamCfg = F<TextBlock>("LblRamCfg");
            _lblCpuCfg = F<TextBlock>("LblCpuCfg");
            _lblRamHint = F<TextBlock>("LblRamHint");
            _chkVgpu = F<CheckBox>("ChkVgpu");
            _cmbVgpuDriver = F<ComboBox>("CmbVgpuDriver");
            _cmbAccel = F<ComboBox>("CmbAccel");
            _cmbDisplay = F<ComboBox>("CmbDisplay");
            _cmbAudio = F<ComboBox>("CmbAudio");
            _txtQemuPath = F<TextBox>("TxtQemuPath");
            _txtExtraArgs = F<TextBox>("TxtExtraArgs");

            _cmbVgpuDriver.ItemsSource = new[] { "auto (recommended)", "dzn (Adreno via D3D12)", "qcvk (Adreno Vulkan)" };
            _cmbAccel.ItemsSource = new[] { "whpx", "tcg" };
            _cmbDisplay.ItemsSource = new[] { "ramfb (sdl)", "ramfb (gtk)", "virtio-gpu-pci (sdl)" };
            _cmbAudio.ItemsSource = new[] { "dsound", "sdl", "none" };

            _txtBootDisk = F<TextBox>("TxtBootDisk");
            _txtRootDisk = F<TextBox>("TxtRootDisk");
            _txtDataDisk = F<TextBox>("TxtDataDisk");
            _chkRootRo = F<CheckBox>("ChkRootRo");
            _chkAttachData = F<CheckBox>("ChkAttachData");
            _sldDiskGB = F<Slider>("SldDiskGB");
            _lblDiskGB = F<TextBlock>("LblDiskGB");

            _chkSharedFolder = F<CheckBox>("ChkSharedFolder");
            _chkSharedClipboard = F<CheckBox>("ChkSharedClipboard");
            _txtSharedFolder = F<TextBox>("TxtSharedFolder");
            _txtSharePort = F<TextBox>("TxtSharePort");
            _txtSshPort = F<TextBox>("TxtSshPort");
            _txtSshUser = F<TextBox>("TxtSshUser");
            _lblShareStatus = F<TextBlock>("LblShareStatus");
            _lblClipStatus = F<TextBlock>("LblClipStatus");
            _lblAppStatus = F<TextBlock>("LblAppStatus");

            _txtLog = F<TextBox>("TxtLog");
            _lblCardVgpu = F<TextBlock>("LblCardVgpu");
            _lblCardAudio = F<TextBlock>("LblCardAudio");
            _lblCardClip = F<TextBlock>("LblCardClip");
            _lblCardShare = F<TextBlock>("LblCardShare");
        }

        private void WireEvents()
        {
            _navOverview.Click += (s, e) => SelectPage(_navOverview, _pageOverview);
            _navApps.Click += (s, e) => SelectPage(_navApps, _pageApps);
            _navSharing.Click += (s, e) => SelectPage(_navSharing, _pageSharing);
            _navHardware.Click += (s, e) => SelectPage(_navHardware, _pageHardware);
            _navStorage.Click += (s, e) => SelectPage(_navStorage, _pageStorage);
            _navConsole.Click += (s, e) => SelectPage(_navConsole, _pageConsole);

            _btnStart.Click += (s, e) => StartVm();
            _btnPause.Click += (s, e) => TogglePause();
            _btnStop.Click += (s, e) => StopVm();
            _btnShot.Click += (s, e) => TakeScreenshot();

            _win.DragOver += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy; };
            _win.Drop += OnFilesDropped;

            foreach (string nm in new[] { "BtnAppFinder", "BtnAppSafari", "BtnAppTerminal", "BtnAppSettings", "BtnAppActivity", "BtnAppTextEdit", "BtnAppNotes", "BtnAppPreview" })
            {
                var btn = F<Button>(nm);
                btn.Click += (s, e) => LaunchMacApp((string)btn.Tag);
            }
            F<Button>("BtnKeySpotlight").Click += (s, e) => SendQmpKeys(new[] { "meta_l", "spc" }, "Spotlight (Cmd+Space)");
            F<Button>("BtnKeyCmdTab").Click += (s, e) => SendQmpKeys(new[] { "meta_l", "tab" }, "App Switcher (Cmd+Tab)");
            F<Button>("BtnKeyCmdQ").Click += (s, e) => SendQmpKeys(new[] { "meta_l", "q" }, "Quit App (Cmd+Q)");
            F<Button>("BtnKeyFullscreen").Click += (s, e) => SendQmpKeys(new[] { "ctrl", "meta_l", "f" }, "Toggle Fullscreen");
            F<Button>("BtnOpenSsh").Click += (s, e) => OpenSshShell();
            F<Button>("BtnPinShortcuts").Click += (s, e) => PinAppsToDesktop();

            F<Button>("BtnBrowseShare").Click += (s, e) => BrowseFolder(_txtSharedFolder);
            F<Button>("BtnOpenShare").Click += (s, e) => { Directory.CreateDirectory(_txtSharedFolder.Text); Process.Start("explorer.exe", _txtSharedFolder.Text); };
            F<Button>("BtnCopyShareUrl").Click += (s, e) => { Clipboard.SetText("http://10.0.2.2:" + ParsePort(_txtSharePort.Text, 8787)); _lblShareStatus.Text = "Copied!"; };
            _chkSharedFolder.Click += (s, e) => { SaveConfig(); RestartSharedFolder(); };
            _chkSharedClipboard.Click += (s, e) => SaveConfig();
            F<Button>("BtnClipPush").Click += (s, e) => PushClipboardAsync(true);
            F<Button>("BtnClipPull").Click += (s, e) => PullClipboardAsync(true);
            F<Button>("BtnTestSsh").Click += (s, e) => TestSshAsync();

            _sldRam.ValueChanged += (s, e) => UpdateSliderLabels();
            _sldCpu.ValueChanged += (s, e) => UpdateSliderLabels();
            _sldDiskGB.ValueChanged += (s, e) => { _lblDiskGB.Text = ((int)_sldDiskGB.Value) + " GB"; };

            F<Button>("BtnBrowseQemu").Click += (s, e) => BrowseFile(_txtQemuPath, "Executables (*.exe)|*.exe|All files (*.*)|*.*");
            F<Button>("BtnBrowseBoot").Click += (s, e) => BrowseFile(_txtBootDisk, "Disk images (*.img)|*.img|All files (*.*)|*.*");
            F<Button>("BtnBrowseRoot").Click += (s, e) => BrowseFile(_txtRootDisk, "Disk images (*.raw;*.img)|*.raw;*.img|All files (*.*)|*.*");
            F<Button>("BtnBrowseData").Click += (s, e) => BrowseFile(_txtDataDisk, "Disk images (*.img;*.raw;*.qcow2)|*.img;*.raw;*.qcow2|All files (*.*)|*.*");

            F<Button>("BtnSaveHw").Click += (s, e) => { SaveConfig(); RefreshHeader(); AddLog("sys", "Hardware settings saved."); };
            F<Button>("BtnSaveStorage").Click += (s, e) => { SaveConfig(); AddLog("sys", "Storage settings saved."); };
            F<Button>("BtnCreateDisk").Click += (s, e) => CreateDataDisk();
            F<Button>("BtnResetNvram").Click += (s, e) => ResetNvram();
            F<Button>("BtnWipeSetup").Click += (s, e) => WipeAndRunSetup();
            F<Button>("BtnOpenFolder").Click += (s, e) => Process.Start("explorer.exe", _baseDir);

            F<Button>("BtnFiltAll").Click += (s, e) => SetLogFilter("all");
            F<Button>("BtnFiltQemu").Click += (s, e) => SetLogFilter("qemu");
            F<Button>("BtnFiltVgpu").Click += (s, e) => SetLogFilter("xm2v");
            F<Button>("BtnFiltShare").Click += (s, e) => SetLogFilter("share");
            F<Button>("BtnCopyLog").Click += (s, e) => { Clipboard.SetText(_txtLog.Text); };
            F<Button>("BtnClearLog").Click += (s, e) => { lock (_logLock) _logs.Clear(); RenderLogs(); };
        }

        private void SelectPage(ToggleButton active, Border page)
        {
            foreach (var tb in new[] { _navOverview, _navApps, _navSharing, _navHardware, _navStorage, _navConsole })
                tb.IsChecked = (tb == active);
            foreach (var p in new[] { _pageOverview, _pageApps, _pageSharing, _pageHardware, _pageStorage, _pageConsole })
                p.Visibility = (p == page) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildTray()
        {
            var menu = new Forms.ContextMenuStrip();
            var showItem = new Forms.ToolStripMenuItem("Show Control Center");
            showItem.Click += (s, e) => RestoreAndResume();
            _trayPauseItem = new Forms.ToolStripMenuItem("Pause / Resume (<1s)") { Enabled = false };
            _trayPauseItem.Click += (s, e) => TogglePause();

            var appsMenu = new Forms.ToolStripMenuItem("macOS Apps");
            foreach (string app in new[] { "Finder", "Safari", "Terminal", "System Settings", "Activity Monitor" })
            {
                string captured = app;
                var mi = new Forms.ToolStripMenuItem(app);
                mi.Click += (s, e) => LaunchMacApp(captured);
                appsMenu.DropDownItems.Add(mi);
            }

            var shareMenu = new Forms.ToolStripMenuItem("Sharing");
            var openShare = new Forms.ToolStripMenuItem("Open Shared Folder");
            openShare.Click += (s, e) => { if (Directory.Exists(_txtSharedFolder.Text)) Process.Start("explorer.exe", _txtSharedFolder.Text); };
            var pushClip = new Forms.ToolStripMenuItem("Push Clipboard -> macOS");
            pushClip.Click += (s, e) => PushClipboardAsync(true);
            var pullClip = new Forms.ToolStripMenuItem("Pull Clipboard <- macOS");
            pullClip.Click += (s, e) => PullClipboardAsync(true);
            shareMenu.DropDownItems.AddRange(new Forms.ToolStripItem[] { openShare, pushClip, pullClip });

            var shotItem = new Forms.ToolStripMenuItem("Take Screenshot");
            shotItem.Click += (s, e) => TakeScreenshot();
            var stopItem = new Forms.ToolStripMenuItem("Stop VM");
            stopItem.Click += (s, e) => { _win.Show(); _win.Activate(); StopVm(); };
            var exitItem = new Forms.ToolStripMenuItem("Exit");
            exitItem.Click += (s, e) => { _allowExit = true; _win.Close(); };

            menu.Items.AddRange(new Forms.ToolStripItem[] {
                showItem, _trayPauseItem, new Forms.ToolStripSeparator(),
                appsMenu, shareMenu, shotItem, new Forms.ToolStripSeparator(),
                stopItem, exitItem
            });

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = Drawing.SystemIcons.Application,
                Text = "macOS 27 VM Control Center",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => RestoreAndResume();
        }

        private void StartWakeListener()
        {
            _wakeThread = new Thread(() =>
            {
                while (!_stopBackground)
                {
                    try
                    {
                        _showEvent.WaitOne();
                        if (_stopBackground) break;
                        _win.Dispatcher.BeginInvoke(new Action(RestoreAndResume));
                    }
                    catch { break; }
                }
            }) { IsBackground = true };
            _wakeThread.Start();
        }

        private void RestoreAndResume()
        {
            _win.Show();
            if (_win.WindowState == WindowState.Minimized) _win.WindowState = WindowState.Normal;
            _win.Activate();
            if (_isPaused && _qemuProc != null && !_qemuProc.HasExited) TogglePause();
        }

        private VmConfig DefaultConfig()
        {
            string defaultShare = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-Shared");
            return new VmConfig
            {
                VmName = "macOS 27 (Vivobook S15)",
                RamMB = 4096,
                CpuCores = 6,
                Accelerator = "whpx",
                DisplayMode = "ramfb (sdl)",
                EnableVgpu = true,
                VgpuDriver = "auto",
                AudioBackend = "dsound",
                QemuPath = Path.Combine(_baseDir, "qemu", "qemu-system-aarch64.exe"),
                FirmwareCodePath = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-code.fd"),
                FirmwareVarsPath = Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd"),
                BootDiskPath = Path.Combine(_baseDir, "disk", "boot-esp.img"),
                RootDiskPath = Path.Combine(_baseDir, "apfs-work", "os-full.raw"),
                DataDiskPath = Path.Combine(_baseDir, "disk", "macos-15g.img"),
                RootReadOnly = false,
                AttachDataDisk = false,
                DataDiskSizeGB = 15,
                ExtraArgs = "",
                SharedFolderEnabled = true,
                SharedFolderPath = defaultShare,
                SharedFolderPort = 8787,
                SharedClipboardEnabled = true,
                SshPort = 2222,
                SshUser = "macos"
            };
        }

        private void LoadConfig()
        {
            VmConfig cfg = DefaultConfig();
            if (File.Exists(_configPath))
            {
                try
                {
                    var loaded = new JavaScriptSerializer().Deserialize<VmConfig>(File.ReadAllText(_configPath));
                    if (loaded != null) cfg = loaded;
                }
                catch (Exception ex) { AddLog("sys", "Config load warning: " + ex.Message); }
            }
            string defShare = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-Shared");

            _txtVmName.Text = cfg.VmName ?? "macOS 27 (Vivobook S15)";
            _sldRam.Value = Math.Max(2048, Math.Min(12288, cfg.RamMB > 0 ? cfg.RamMB : 4096));
            _sldCpu.Value = Math.Max(1, Math.Min(12, cfg.CpuCores > 0 ? cfg.CpuCores : 6));
            _cmbAccel.SelectedItem = cfg.Accelerator == "tcg" ? "tcg" : "whpx";
            _cmbDisplay.SelectedItem = _cmbDisplay.Items.Contains(cfg.DisplayMode) ? cfg.DisplayMode : "ramfb (sdl)";
            _chkVgpu.IsChecked = cfg.EnableVgpu ?? true;
            string drv = (cfg.VgpuDriver ?? "auto").ToLowerInvariant();
            _cmbVgpuDriver.SelectedIndex = drv == "dzn" ? 1 : drv == "qcvk" ? 2 : 0;
            _cmbAudio.SelectedItem = (!string.IsNullOrEmpty(cfg.AudioBackend) && _cmbAudio.Items.Contains(cfg.AudioBackend)) ? cfg.AudioBackend : "dsound";
            _txtQemuPath.Text = cfg.QemuPath ?? "";
            _txtBootDisk.Text = cfg.BootDiskPath ?? "";
            _txtRootDisk.Text = cfg.RootDiskPath ?? "";
            _txtDataDisk.Text = cfg.DataDiskPath ?? "";
            _chkRootRo.IsChecked = cfg.RootReadOnly;
            _chkAttachData.IsChecked = cfg.AttachDataDisk;
            _sldDiskGB.Value = Math.Max(1, Math.Min(256, cfg.DataDiskSizeGB > 0 ? cfg.DataDiskSizeGB : 15));
            _txtExtraArgs.Text = cfg.ExtraArgs ?? "";

            _chkSharedFolder.IsChecked = cfg.SharedFolderEnabled ?? true;
            _txtSharedFolder.Text = !string.IsNullOrEmpty(cfg.SharedFolderPath) ? cfg.SharedFolderPath : defShare;
            _txtSharePort.Text = (cfg.SharedFolderPort ?? 8787).ToString();
            _chkSharedClipboard.IsChecked = cfg.SharedClipboardEnabled ?? true;
            _txtSshPort.Text = (cfg.SshPort ?? 2222).ToString();
            _txtSshUser.Text = !string.IsNullOrEmpty(cfg.SshUser) ? cfg.SshUser : "macos";

            UpdateSliderLabels();
            RefreshHeader();
            AddLog("sys", "Control Center ready. Base dir: " + _baseDir);
        }

        private VmConfig ReadConfig()
        {
            return new VmConfig
            {
                VmName = _txtVmName.Text.Trim(),
                RamMB = (int)_sldRam.Value,
                CpuCores = (int)_sldCpu.Value,
                Accelerator = (_cmbAccel.SelectedItem ?? "whpx").ToString(),
                DisplayMode = (_cmbDisplay.SelectedItem ?? "ramfb (sdl)").ToString(),
                EnableVgpu = _chkVgpu.IsChecked ?? true,
                VgpuDriver = _cmbVgpuDriver.SelectedIndex == 1 ? "dzn" : _cmbVgpuDriver.SelectedIndex == 2 ? "qcvk" : "auto",
                AudioBackend = (_cmbAudio.SelectedItem ?? "dsound").ToString(),
                QemuPath = _txtQemuPath.Text.Trim(),
                FirmwareCodePath = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-code.fd"),
                FirmwareVarsPath = Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd"),
                BootDiskPath = _txtBootDisk.Text.Trim(),
                RootDiskPath = _txtRootDisk.Text.Trim(),
                DataDiskPath = _txtDataDisk.Text.Trim(),
                RootReadOnly = _chkRootRo.IsChecked ?? false,
                AttachDataDisk = _chkAttachData.IsChecked ?? false,
                DataDiskSizeGB = (int)_sldDiskGB.Value,
                ExtraArgs = _txtExtraArgs.Text.Trim(),
                SharedFolderEnabled = _chkSharedFolder.IsChecked ?? true,
                SharedFolderPath = _txtSharedFolder.Text.Trim(),
                SharedFolderPort = ParsePort(_txtSharePort.Text, 8787),
                SharedClipboardEnabled = _chkSharedClipboard.IsChecked ?? true,
                SshPort = ParsePort(_txtSshPort.Text, 2222),
                SshUser = string.IsNullOrWhiteSpace(_txtSshUser.Text) ? "macos" : _txtSshUser.Text.Trim()
            };
        }

        private void SaveConfig()
        {
            File.WriteAllText(_configPath, new JavaScriptSerializer().Serialize(ReadConfig()));
            RefreshHeader();
        }

        private void UpdateSliderLabels()
        {
            int ram = (int)_sldRam.Value;
            int cpu = (int)_sldCpu.Value;
            _lblRamCfg.Text = ram + " MB";
            _lblCpuCfg.Text = cpu + (cpu == 1 ? " vCPU" : " vCPUs");
            _barRam.Maximum = ram;
            if (ram <= 6144)
            {
                _lblRamHint.Text = "Optimal for 16 GB hosts (leaves plenty of RAM for Windows & Adreno D3D12 shader workers).";
                _lblRamHint.Foreground = BrushFromHex("#22C55E");
            }
            else if (ram <= 8192)
            {
                _lblRamHint.Text = "Moderate memory budget. Close heavy host apps while running macOS.";
                _lblRamHint.Foreground = BrushFromHex("#F59E0B");
            }
            else
            {
                _lblRamHint.Text = "High memory allocation may starve Windows D3D12/WHPX and slow boot times.";
                _lblRamHint.Foreground = BrushFromHex("#EF4444");
            }
        }

        private void RefreshHeader()
        {
            var cfg = ReadConfig();
            _lblVmTitle.Text = string.IsNullOrEmpty(cfg.VmName) ? "macOS 27 VM" : cfg.VmName;
            string gpu = (cfg.EnableVgpu ?? true) ? "Adreno X1-85 (" + cfg.VgpuDriver + ")" : "CPU Metal";
            _lblHeroSub.Text = cfg.CpuCores + " vCPU · " + (cfg.RamMB / 1024.0).ToString("0.#") + " GB RAM · " + gpu + " · VirtIO-SND (" + cfg.AudioBackend + ")";
            _lblCardVgpu.Text = (cfg.EnableVgpu ?? true) ? "Backend: " + cfg.VgpuDriver + " (D3D12 / Vulkan)" : "Disabled (software fallback)";
            _lblCardAudio.Text = "VirtIO-SND (" + cfg.AudioBackend + ") · SLIRP Ethernet (en0)";
            _lblCardClip.Text = (cfg.SharedClipboardEnabled ?? true) ? "Enabled (SSH pbcopy/pbpaste)" : "Disabled";
            _lblCardShare.Text = (cfg.SharedFolderEnabled ?? true) ? "http://10.0.2.2:" + (cfg.SharedFolderPort ?? 8787) : "Disabled";
        }

        private void StartSharedFolderIfEnabled()
        {
            if (_shareServer != null) { _shareServer.Dispose(); _shareServer = null; }
            if (!(_chkSharedFolder.IsChecked ?? true))
            {
                _lblShareStatus.Text = "Stopped";
                _lblShareStatus.Foreground = BrushFromHex("#94A3B8");
                return;
            }
            try
            {
                int port = ParsePort(_txtSharePort.Text, 8787);
                string dir = _txtSharedFolder.Text.Trim();
                Directory.CreateDirectory(dir);
                _shareServer = new SharedFolderServer(dir, port, (tag, msg) => AddLogSafe(tag, msg));
                _shareServer.Start();
                _lblShareStatus.Text = "Live on :" + port;
                _lblShareStatus.Foreground = BrushFromHex("#22C55E");
            }
            catch (Exception ex)
            {
                _lblShareStatus.Text = "Error: " + ex.Message;
                _lblShareStatus.Foreground = BrushFromHex("#EF4444");
                AddLog("share", "Shared Folder start failed: " + ex.Message);
            }
        }

        private void RestartSharedFolder() { StartSharedFolderIfEnabled(); }

        private void OnFilesDropped(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files == null || files.Length == 0) return;
            string dstDir = _txtSharedFolder.Text.Trim();
            Directory.CreateDirectory(dstDir);
            int copied = 0;
            foreach (var f in files)
            {
                try
                {
                    if (File.Exists(f))
                    {
                        File.Copy(f, Path.Combine(dstDir, Path.GetFileName(f)), true);
                        copied++;
                        AddLog("share", "Shared file ready for macOS: " + Path.GetFileName(f));
                    }
                }
                catch (Exception ex) { AddLog("share", "Drop copy failed (" + f + "): " + ex.Message); }
            }
            if (copied > 0)
            {
                _lblShareStatus.Text = copied + " file(s) shared!";
                _lblShareStatus.Foreground = BrushFromHex("#22C55E");
            }
        }

        private bool StartVgpuServer(string vgpuDriver)
        {
            string srvExe = Path.Combine(_baseDir, "xm2v-server.exe");
            if (!File.Exists(srvExe))
            {
                AddLog("xm2v", "WARNING: xm2v-server.exe not found — continuing without vGPU.");
                return false;
            }
            StopVgpuServer();
            foreach (var old in Process.GetProcessesByName("xm2v-server"))
            {
                try { old.Kill(); old.WaitForExit(1000); } catch { }
            }
            string icdToken = (vgpuDriver == "dzn" || vgpuDriver == "qcvk") ? vgpuDriver : "auto";
            string loaderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vulkan-1.dll");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = srvExe,
                    Arguments = string.Format("--mux 127.0.0.1:{0} \"{1}\" {2}", VgpuMuxPort, loaderPath, icdToken),
                    WorkingDirectory = _baseDir,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                _vgpuProc = Process.Start(psi);
                _vgpuProc.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) AddLogSafe("xm2v", e.Data); };
                _vgpuProc.BeginErrorReadLine();
                Thread.Sleep(350);
                if (_vgpuProc.HasExited)
                {
                    AddLog("xm2v", "WARNING: xm2v-server exited early (code " + _vgpuProc.ExitCode + ").");
                    _vgpuProc = null;
                    return false;
                }
                AddLog("xm2v", "Started xm2v-server (PID " + _vgpuProc.Id + ", backend=" + icdToken + ") on 127.0.0.1:" + VgpuMuxPort);
                return true;
            }
            catch (Exception ex)
            {
                AddLog("xm2v", "Launch failed: " + ex.Message);
                return false;
            }
        }

        private void StopVgpuServer()
        {
            if (_vgpuProc != null)
            {
                try { if (!_vgpuProc.HasExited) _vgpuProc.Kill(); } catch { }
                _vgpuProc = null;
            }
            foreach (var old in Process.GetProcessesByName("xm2v-server"))
            {
                try { old.Kill(); } catch { }
            }
        }

        private void StartVm()
        {
            if (_qemuProc != null && !_qemuProc.HasExited) return;

            var existingQemu = Process.GetProcessesByName("qemu-system-aarch64");
            if (existingQemu.Length > 0)
            {
                var ans = MessageBox.Show(
                    "Another QEMU VM process is already running and locking the disk images / ports.\n\nStop it and launch this VM?",
                    "VM Already Running", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ans != MessageBoxResult.Yes) { AddLog("qemu", "Launch cancelled: existing QEMU still running."); return; }
                foreach (var p in existingQemu) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
                StopVgpuServer();
                Thread.Sleep(250);
            }

            var cfg = ReadConfig();
            SaveConfig();
            if (!File.Exists(cfg.QemuPath)) { AddLog("qemu", "ERROR: QEMU not found: " + cfg.QemuPath); return; }
            if (!File.Exists(cfg.FirmwareCodePath)) { AddLog("qemu", "ERROR: Firmware code not found: " + cfg.FirmwareCodePath); return; }
            if (!File.Exists(cfg.BootDiskPath)) { AddLog("qemu", "ERROR: Boot ESP disk not found: " + cfg.BootDiskPath); return; }
            if (!File.Exists(cfg.RootDiskPath)) { AddLog("qemu", "ERROR: Root disk not found: " + cfg.RootDiskPath); return; }

            string srcVars = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            if (!File.Exists(cfg.FirmwareVarsPath) && File.Exists(srcVars)) File.Copy(srcVars, cfg.FirmwareVarsPath, false);

            bool vgpuActive = (cfg.EnableVgpu ?? true) && StartVgpuServer(cfg.VgpuDriver ?? "auto");
            string audioBackend = string.IsNullOrEmpty(cfg.AudioBackend) ? "dsound" : cfg.AudioBackend;
            string displayDev = cfg.DisplayMode.StartsWith("virtio-gpu") ? "virtio-gpu-pci" : "ramfb";
            string displayUi = cfg.DisplayMode.Contains("gtk") ? "gtk" : "sdl";
            int sshPort = cfg.SshPort ?? 2222;

            var args = new List<string>
            {
                "-accel", cfg.Accelerator,
                "-M", "virt,gic-version=3,highmem-ecam=off",
                "-cpu", "max",
                "-smp", cfg.CpuCores.ToString(),
                "-m", cfg.RamMB.ToString(),
                "-global", "virtio-mmio.force-legacy=false",
                "-drive", string.Format("\"if=pflash,format=raw,readonly=on,file={0}\"", cfg.FirmwareCodePath),
                "-drive", string.Format("\"if=pflash,format=raw,file={0}\"", cfg.FirmwareVarsPath),
                "-device", displayDev,
                "-drive", string.Format("\"file={0},format=raw,if=none,id=esp0,cache=writeback,aio=threads\"", cfg.BootDiskPath),
                "-device", "virtio-blk-pci,drive=esp0",
                "-drive", string.Format("\"file={0},format=raw,if=none,id=os0,cache=writeback,aio=threads{1}\"", cfg.RootDiskPath, cfg.RootReadOnly ? ",readonly=on" : ""),
                "-device", "virtio-blk-device,drive=os0",
                "-netdev", string.Format("user,id=net0,hostfwd=tcp:127.0.0.1:{0}-:22", sshPort),
                "-device", "virtio-net-device,netdev=net0",
                "-audiodev", audioBackend + ",id=aud0",
                "-device", "virtio-sound-device,audiodev=aud0,streams=2"
            };
            if (vgpuActive)
            {
                args.Add("-chardev");
                args.Add(string.Format("socket,id=m2v,host=127.0.0.1,port={0},reconnect-ms=500", VgpuMuxPort));
                args.Add("-device");
                args.Add("virtio-serial-device,max_ports=1");
                args.Add("-device");
                args.Add("virtconsole,chardev=m2v");
            }
            if (cfg.AttachDataDisk && !string.IsNullOrEmpty(cfg.DataDiskPath) && File.Exists(cfg.DataDiskPath)
                && !string.Equals(Path.GetFullPath(cfg.DataDiskPath), Path.GetFullPath(cfg.RootDiskPath), StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-drive");
                args.Add(string.Format("\"file={0},format=raw,if=none,id=data0,cache=writeback,aio=threads\"", cfg.DataDiskPath));
                args.Add("-device");
                args.Add("virtio-blk-device,drive=data0");
            }
            args.AddRange(new[]
            {
                "-device", "virtio-keyboard-pci",
                "-device", "virtio-tablet-pci",
                "-rtc", "base=localtime",
                "-qmp", string.Format("tcp:127.0.0.1:{0},server,nowait", QmpPort),
                "-display", displayUi,
                "-name", "\"" + cfg.VmName.Replace("\"", "") + "\""
            });
            if (!string.IsNullOrEmpty(cfg.ExtraArgs)) args.Add(cfg.ExtraArgs);

            var psi = new ProcessStartInfo
            {
                FileName = cfg.QemuPath,
                Arguments = string.Join(" ", args.ToArray()),
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = _baseDir
            };
            try
            {
                _qemuProc = Process.Start(psi);
                _qemuProc.EnableRaisingEvents = true;
                _qemuProc.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) AddLogSafe("qemu", e.Data); };
                _qemuProc.OutputDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) AddLogSafe("qemu", e.Data); };
                _qemuProc.BeginErrorReadLine();
                _qemuProc.BeginOutputReadLine();
                _qemuProc.Exited += (s, e) =>
                {
                    int code = -1;
                    try { code = ((Process)s).ExitCode; } catch { }
                    _win.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        AddLog("qemu", "VM exited (code " + code + ").");
                        StopVgpuServer();
                        _isPaused = false;
                        SetState(false, false);
                        _win.Show();
                    }));
                };
                Thread.Sleep(500);
                if (_qemuProc.HasExited)
                {
                    AddLog("qemu", "ERROR: QEMU exited immediately (code " + _qemuProc.ExitCode + "). Check Console & Logs.");
                    StopVgpuServer();
                    SetState(false, false);
                    return;
                }
                _lastQemuCpu = TimeSpan.Zero;
                _lastCpuSample = DateTime.UtcNow;
                _isPaused = false;
                SetState(true, false);
                AddLog("qemu", "Started VM (PID " + _qemuProc.Id + ", vGPU=" + vgpuActive + ", driver=" + cfg.VgpuDriver + ", audio=" + audioBackend + ", " + cfg.RamMB + "MB, " + cfg.CpuCores + " vCPU)");
            }
            catch (Exception ex)
            {
                StopVgpuServer();
                AddLog("qemu", "Launch error: " + ex.Message);
                SetState(false, false);
            }
        }

        private void StopVm()
        {
            if (_qemuProc != null && !_qemuProc.HasExited)
            {
                try { _qemuProc.Kill(); } catch { }
                AddLog("qemu", "Stopped VM.");
            }
            StopVgpuServer();
            _isPaused = false;
            _sshReachable = false;
            SetState(false, false);
        }

        private void TogglePause()
        {
            if (_qemuProc == null || _qemuProc.HasExited) return;
            string reply;
            if (!_isPaused)
            {
                if (SendQmpJson("{\"execute\":\"stop\"}", out reply))
                {
                    _isPaused = true;
                    SetState(true, true);
                    AddLog("qemu", "VM paused (~0% CPU) and minimized to tray.");
                    _trayIcon.ShowBalloonTip(1800, "macOS 27 VM Paused", "CPU paused at ~0%. Double-click tray icon to resume instantly.", Forms.ToolTipIcon.Info);
                    _win.Hide();
                }
                else AddLog("qemu", "QMP stop failed: " + reply);
            }
            else
            {
                if (SendQmpJson("{\"execute\":\"cont\"}", out reply))
                {
                    _isPaused = false;
                    SetState(true, false);
                    AddLog("qemu", "VM resumed instantly.");
                }
                else AddLog("qemu", "QMP cont failed: " + reply);
            }
        }

        private bool SendQmpJson(string cmdJson, out string reply)
        {
            reply = "";
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect("127.0.0.1", QmpPort, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(1500)) return false;
                    client.EndConnect(ar);
                    client.ReceiveTimeout = 2500;
                    client.SendTimeout = 2500;
                    using (var ns = client.GetStream())
                    using (var reader = new StreamReader(ns, Encoding.UTF8))
                    using (var writer = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" })
                    {
                        reader.ReadLine();
                        writer.WriteLine("{\"execute\":\"qmp_capabilities\"}");
                        reader.ReadLine();
                        writer.WriteLine(cmdJson);
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.Contains("\"return\"") || line.Contains("\"error\""))
                            {
                                reply = line;
                                return line.Contains("\"return\"");
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { reply = ex.Message; }
            return false;
        }

        private void SendQmpKeys(string[] qcodes, string label)
        {
            var sb = new StringBuilder();
            sb.Append("{\"execute\":\"send-key\",\"arguments\":{\"keys\":[");
            for (int i = 0; i < qcodes.Length; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append("{\"type\":\"qcode\",\"data\":\"").Append(qcodes[i]).Append("\"}");
            }
            sb.Append("]}}");
            string reply;
            if (SendQmpJson(sb.ToString(), out reply)) AddLog("qemu", "Sent shortcut: " + label);
            else AddLog("qemu", "Shortcut failed (" + label + "): " + reply);
        }

        private void TakeScreenshot()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-VM-Shots");
            Directory.CreateDirectory(dir);
            string ppm = Path.Combine(dir, "macOS-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".ppm");
            string json = "{\"execute\":\"screendump\",\"arguments\":{\"filename\":\"" + ppm.Replace("\\", "\\\\") + "\"}}";
            string reply;
            if (SendQmpJson(json, out reply))
            {
                AddLog("qemu", "Screenshot saved: " + ppm);
                Process.Start("explorer.exe", "/select,\"" + ppm + "\"");
            }
            else AddLog("qemu", "Screenshot failed (is VM running?): " + reply);
        }

        private void UpdateTelemetry()
        {
            bool running = _qemuProc != null && !_qemuProc.HasExited;
            if (!running)
            {
                _lblCpuVal.Text = "0%";
                _barCpu.Value = 0;
                _lblRamVal.Text = "0 MB";
                _barRam.Value = 0;
                _lblVgpuVal.Text = "Idle";
                _lblIntVal.Text = (_shareServer != null && _shareServer.IsRunning) ? "Share On" : "Ready";
                return;
            }
            try
            {
                _qemuProc.Refresh();
                var now = DateTime.UtcNow;
                double dt = Math.Max(0.2, (now - _lastCpuSample).TotalSeconds);
                double cpuDelta = (_qemuProc.TotalProcessorTime - _lastQemuCpu).TotalSeconds;
                _lastQemuCpu = _qemuProc.TotalProcessorTime;
                _lastCpuSample = now;
                double pct = Math.Min(100.0, Math.Max(0.0, (cpuDelta / (dt * Math.Max(1, Environment.ProcessorCount))) * 100.0));
                long wsMb = _qemuProc.WorkingSet64 / (1024 * 1024);
                _lblCpuVal.Text = _isPaused ? "0%" : pct.ToString("0.0") + "%";
                _barCpu.Value = _isPaused ? 0 : pct;
                _lblRamVal.Text = wsMb + " MB";
                _barRam.Value = Math.Min(_barRam.Maximum, wsMb);
            }
            catch { }

            int workers = Process.GetProcessesByName("xm2v-server").Length;
            _lblVgpuVal.Text = workers > 0 ? (workers + " active") : "Off";
            _lblIntVal.Text = _sshReachable ? "SSH Live" : ((_shareServer != null && _shareServer.IsRunning) ? "Share Live" : "Waiting");
        }

        private bool IsSshPortOpen(int port)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect("127.0.0.1", port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(250)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        private string RunSsh(string remoteCmd, string stdinData, int timeoutMs)
        {
            int port = ParsePort(_txtSshPort.Dispatcher.Invoke(() => _txtSshPort.Text), 2222);
            string user = _txtSshUser.Dispatcher.Invoke(() => string.IsNullOrWhiteSpace(_txtSshUser.Text) ? "macos" : _txtSshUser.Text.Trim());
            var psi = new ProcessStartInfo
            {
                FileName = "ssh.exe",
                Arguments = string.Format("-o BatchMode=yes -o ConnectTimeout=2 -o StrictHostKeyChecking=no -p {0} {1}@127.0.0.1 \"{2}\"",
                    port, user, remoteCmd.Replace("\"", "\\\"")),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdinData != null,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                if (stdinData != null)
                {
                    p.StandardInput.Write(stdinData);
                    p.StandardInput.Close();
                }
                string outStr = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return null; }
                return p.ExitCode == 0 ? outStr : null;
            }
        }

        private void LaunchMacApp(string appName)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string res = RunSsh("open -a '" + appName.Replace("'", "'\\''") + "'", null, 5000);
                _win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (res != null)
                    {
                        _lblAppStatus.Text = "Launched " + appName + " inside macOS.";
                        _lblAppStatus.Foreground = BrushFromHex("#22C55E");
                        AddLog("share", "Launched macOS app: " + appName);
                    }
                    else
                    {
                        _lblAppStatus.Text = "Could not reach macOS SSH for " + appName + " (enable Remote Login + key auth).";
                        _lblAppStatus.Foreground = BrushFromHex("#F59E0B");
                        AddLog("share", "SSH app launch unavailable for " + appName);
                    }
                }));
            });
        }

        private void OpenSshShell()
        {
            int port = ParsePort(_txtSshPort.Text, 2222);
            string user = string.IsNullOrWhiteSpace(_txtSshUser.Text) ? "macos" : _txtSshUser.Text.Trim();
            Process.Start("cmd.exe", string.Format("/k ssh -o StrictHostKeyChecking=no -p {0} {1}@127.0.0.1", port, user));
        }

        private void PinAppsToDesktop()
        {
            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string dir = Path.Combine(desktop, "macOS Apps");
            Directory.CreateDirectory(dir);
            try
            {
                Type shType = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(shType);
                foreach (string app in new[] { "Safari", "Terminal", "Finder", "System Settings" })
                {
                    dynamic sc = shell.CreateShortcut(Path.Combine(dir, app + " (macOS).lnk"));
                    sc.TargetPath = exePath;
                    sc.Arguments = "--launch-app \"" + app + "\"";
                    sc.WorkingDirectory = Path.GetDirectoryName(exePath);
                    sc.Description = "Launch " + app + " inside Snapdragon macOS 27 VM";
                    sc.Save();
                }
                _lblAppStatus.Text = "Created 4 macOS app shortcuts in Desktop\\macOS Apps!";
                _lblAppStatus.Foreground = BrushFromHex("#22C55E");
                AddLog("share", "Pinned macOS app shortcuts to " + dir);
                Process.Start("explorer.exe", dir);
            }
            catch (Exception ex) { AddLog("share", "Shortcut error: " + ex.Message); }
        }

        private void StartClipboardSyncLoop()
        {
            _clipThread = new Thread(() =>
            {
                while (!_stopBackground)
                {
                    Thread.Sleep(2500);
                    if (_qemuProc == null || _qemuProc.HasExited || _isPaused)
                    {
                        _sshReachable = false;
                        continue;
                    }
                    bool enabled = false;
                    int port = 2222;
                    try
                    {
                        _win.Dispatcher.Invoke(() =>
                        {
                            enabled = _chkSharedClipboard.IsChecked ?? false;
                            port = ParsePort(_txtSshPort.Text, 2222);
                        });
                    }
                    catch { continue; }
                    if (!enabled) continue;
                    _sshReachable = IsSshPortOpen(port);
                    if (!_sshReachable) continue;
                    // Best-effort non-blocking clipboard check using SSH BatchMode
                    try
                    {
                        string winText = "";
                        _win.Dispatcher.Invoke(() => { if (Clipboard.ContainsText()) winText = Clipboard.GetText(); });
                        string hash = winText.Length + ":" + (winText.GetHashCode());
                        if (!string.IsNullOrEmpty(winText) && hash != _lastClipboardHash)
                        {
                            if (RunSsh("pbcopy", winText, 3000) != null)
                            {
                                _lastClipboardHash = hash;
                                UpdateClipStatus("Synced -> macOS", "#22C55E");
                            }
                        }
                    }
                    catch { }
                }
            }) { IsBackground = true };
            _clipThread.Start();
        }

        private void PushClipboardAsync(bool verbose)
        {
            string txt = "";
            if (Clipboard.ContainsText()) txt = Clipboard.GetText();
            if (string.IsNullOrEmpty(txt)) { UpdateClipStatus("Windows clipboard is empty", "#94A3B8"); return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = RunSsh("pbcopy", txt, 4000) != null;
                if (ok) { _lastClipboardHash = txt.Length + ":" + txt.GetHashCode(); UpdateClipStatus("Pushed to macOS!", "#22C55E"); }
                else if (verbose) UpdateClipStatus("SSH unavailable (enable Remote Login)", "#F59E0B");
            });
        }

        private void PullClipboardAsync(bool verbose)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string res = RunSsh("pbpaste", null, 4000);
                if (res != null)
                {
                    _lastClipboardHash = res.Length + ":" + res.GetHashCode();
                    _win.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Clipboard.SetText(res);
                        UpdateClipStatus("Pulled from macOS (" + res.Length + " chars)", "#22C55E");
                    }));
                }
                else if (verbose) UpdateClipStatus("SSH unavailable (enable Remote Login)", "#F59E0B");
            });
        }

        private void TestSshAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string res = RunSsh("sw_vers -productVersion", null, 4000);
                if (res != null) UpdateClipStatus("SSH Connected (macOS " + res.Trim() + ")", "#22C55E");
                else UpdateClipStatus("SSH unreachable (start VM & enable Remote Login)", "#F59E0B");
            });
        }

        private void UpdateClipStatus(string text, string hex)
        {
            _win.Dispatcher.BeginInvoke(new Action(() =>
            {
                _lblClipStatus.Text = text;
                _lblClipStatus.Foreground = BrushFromHex(hex);
            }));
        }

        private void CreateDataDisk()
        {
            var cfg = ReadConfig();
            string qemuImg = Path.Combine(Path.GetDirectoryName(cfg.QemuPath) ?? "", "qemu-img.exe");
            if (!File.Exists(qemuImg)) { AddLog("sys", "ERROR: qemu-img.exe not found."); return; }
            string target = cfg.DataDiskPath;
            if (string.IsNullOrEmpty(target))
            {
                target = Path.Combine(_baseDir, "disk", string.Format("macos-{0}g.img", cfg.DataDiskSizeGB));
                _txtDataDisk.Text = target;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var psi = new ProcessStartInfo
            {
                FileName = qemuImg,
                Arguments = string.Format("create -f raw \"{0}\" {1}G", target, cfg.DataDiskSizeGB),
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                string so = p.StandardOutput.ReadToEnd(), se = p.StandardError.ReadToEnd();
                p.WaitForExit();
                AddLog("sys", p.ExitCode == 0 ? ("Created virtual disk: " + target + " " + so.Trim()) : ("qemu-img error: " + se.Trim()));
            }
            SaveConfig();
        }

        private void ResetNvram()
        {
            if (MessageBox.Show("Reset UEFI NVRAM from clean template?", "Reset NVRAM", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            string src = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            string dst = Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd");
            try { File.Copy(src, dst, true); AddLog("sys", "NVRAM reset cleanly."); }
            catch (Exception ex) { AddLog("sys", "NVRAM reset error: " + ex.Message); }
        }

        private void WipeAndRunSetup()
        {
            var ans = MessageBox.Show(
                "Reset macOS VM back to the GUI Setup Assistant?\n\n" +
                "This will:\n" +
                "  1. Reset UEFI NVRAM to clean defaults\n" +
                "  2. Restore os-full.clean.raw if a clean backup exists, OR remove /var/db/.AppleSetupDone via SSH when macOS is running\n" +
                "  3. Optionally recreate your user data virtual disk\n\n" +
                "Continue?",
                "Wipe & Run macOS Setup Assistant",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes) return;

            bool vmRunning = _qemuProc != null && !_qemuProc.HasExited;
            if (vmRunning)
            {
                string res = RunSsh("rm -f /var/db/.AppleSetupDone && sudo reboot", null, 5000);
                if (res != null)
                {
                    AddLog("sys", "Removed /var/db/.AppleSetupDone and triggered macOS Setup Assistant reboot.");
                    return;
                }
                AddLog("sys", "SSH unavailable while VM is running — stopping VM to reset NVRAM and check clean backup.");
                StopVm();
            }

            string srcVars = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            string dstVars = Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd");
            try { if (File.Exists(srcVars)) File.Copy(srcVars, dstVars, true); AddLog("sys", "NVRAM reset cleanly."); }
            catch (Exception ex) { AddLog("sys", "NVRAM reset error: " + ex.Message); }

            var cfg = ReadConfig();
            string cleanBackup = Path.Combine(_baseDir, "apfs-work", "os-full.clean.raw");
            if (File.Exists(cleanBackup) && File.Exists(cfg.RootDiskPath))
            {
                try
                {
                    File.Copy(cleanBackup, cfg.RootDiskPath, true);
                    AddLog("sys", "Restored clean macOS container from os-full.clean.raw — next boot enters Setup Assistant.");
                }
                catch (Exception ex) { AddLog("sys", "Restore backup error: " + ex.Message); }
            }
            else
            {
                AddLog("sys", "No os-full.clean.raw backup found. Boot macOS with Remote Login (SSH) enabled, then click 'Wipe & Run Setup' to delete /var/db/.AppleSetupDone automatically.");
            }
        }

        private void SetState(bool running, bool paused)
        {
            _btnStart.IsEnabled = !running;
            _btnStop.IsEnabled = running;
            _btnPause.IsEnabled = running;
            _trayPauseItem.Enabled = running;
            if (!running)
            {
                _btnPause.Content = "\u23F8  Pause (0% CPU)";
                _lblStatusText.Text = "Stopped";
                _lblStatusText.Foreground = BrushFromHex("#FCA5A5");
                _dotStatus.Fill = BrushFromHex("#EF4444");
                _badgeStatus.Background = BrushFromHex("#2A1619");
                _badgeStatus.BorderBrush = BrushFromHex("#5A2329");
                _trayIcon.Text = "macOS 27 VM (Stopped)";
            }
            else if (paused)
            {
                _btnPause.Content = "\u25B6  Resume (<1s)";
                _lblStatusText.Text = "Paused (0% CPU)";
                _lblStatusText.Foreground = BrushFromHex("#FCD34D");
                _dotStatus.Fill = BrushFromHex("#F59E0B");
                _badgeStatus.Background = BrushFromHex("#2B2312");
                _badgeStatus.BorderBrush = BrushFromHex("#5C461A");
                _trayIcon.Text = "macOS 27 VM (Paused)";
            }
            else
            {
                _btnPause.Content = "\u23F8  Pause (0% CPU)";
                _lblStatusText.Text = "Running";
                _lblStatusText.Foreground = BrushFromHex("#86EFAC");
                _dotStatus.Fill = BrushFromHex("#22C55E");
                _badgeStatus.Background = BrushFromHex("#122A1B");
                _badgeStatus.BorderBrush = BrushFromHex("#1E5432");
                _trayIcon.Text = "macOS 27 VM (Running)";
            }
        }

        private void AddLog(string tag, string text)
        {
            lock (_logLock)
            {
                _logs.Add(new LogEntry { Time = DateTime.Now.ToString("HH:mm:ss"), Tag = tag, Text = text });
                if (_logs.Count > 1000) _logs.RemoveAt(0);
            }
            RenderLogs();
        }

        private void AddLogSafe(string tag, string text)
        {
            _win.Dispatcher.BeginInvoke(new Action(() => AddLog(tag, text)));
        }

        private void SetLogFilter(string filter)
        {
            _logFilter = filter;
            RenderLogs();
        }

        private void RenderLogs()
        {
            var sb = new StringBuilder();
            lock (_logLock)
            {
                foreach (var e in _logs)
                {
                    if (_logFilter != "all" && !string.Equals(e.Tag, _logFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    sb.Append("[").Append(e.Time).Append("] [").Append(e.Tag).Append("] ").AppendLine(e.Text);
                }
            }
            _txtLog.Text = sb.ToString();
            _txtLog.ScrollToEnd();
        }

        private static void BrowseFile(TextBox tb, string filter)
        {
            using (var dlg = new Forms.OpenFileDialog { Filter = filter })
            {
                if (dlg.ShowDialog() == Forms.DialogResult.OK) tb.Text = dlg.FileName;
            }
        }

        private static void BrowseFolder(TextBox tb)
        {
            using (var dlg = new Forms.FolderBrowserDialog { SelectedPath = tb.Text })
            {
                if (dlg.ShowDialog() == Forms.DialogResult.OK) tb.Text = dlg.SelectedPath;
            }
        }

        private static int ParsePort(string s, int fallback)
        {
            int v;
            return (int.TryParse(s, out v) && v > 0 && v < 65536) ? v : fallback;
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        [STAThread]
        static void Main(string[] args)
        {
            // CLI shortcut support: MacOSVMManager.exe --launch-app "Safari"
            if (args.Length >= 2 && args[0] == "--launch-app")
            {
                string app = args[1];
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "ssh.exe",
                        Arguments = "-o BatchMode=yes -o ConnectTimeout=2 -o StrictHostKeyChecking=no -p 2222 macos@127.0.0.1 \"open -a '" + app.Replace("'", "'\\''") + "'\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi)) { p.WaitForExit(5000); }
                }
                catch { }
                return;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\SnapdragonMacOSVMManager_Single", out createdNew))
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SnapdragonMacOSVMManager_Show"))
            {
                if (!createdNew) { showEvent.Set(); return; }
                string crashLog = Path.Combine(ResolveBaseDir(), "manager-crash.log");
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    try { File.AppendAllText(crashLog, "[" + DateTime.Now.ToString("s") + "] UNHANDLED: " + e.ExceptionObject + Environment.NewLine); } catch { }
                };
                try
                {
                    var app = new Application();
                    app.DispatcherUnhandledException += (s, e) =>
                    {
                        try { File.AppendAllText(crashLog, "[" + DateTime.Now.ToString("s") + "] DISPATCHER: " + e.Exception + Environment.NewLine); } catch { }
                        MessageBox.Show("Unexpected error (logged to manager-crash.log):\n\n" + e.Exception.Message, "macOS 27 VM Control Center", MessageBoxButton.OK, MessageBoxImage.Error);
                        e.Handled = true;
                    };
                    var ctl = new MainController(showEvent);
                    app.Run(ctl.Window);
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(crashLog, "[" + DateTime.Now.ToString("s") + "] FATAL: " + ex + Environment.NewLine); } catch { }
                    MessageBox.Show("Failed to start macOS 27 VM Control Center:\n\n" + ex.Message, "macOS 27 VM Control Center", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }
}
