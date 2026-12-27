// SPDX-License-Identifier: MIT
// Parallels Desktop 20-inspired WPF Control Center for the Snapdragon ARM64 macOS 27 QEMU VM.
// Compiles standalone with Windows' built-in .NET Framework 4.x csc.exe (zero external deps).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using IOPath = System.IO.Path;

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
        public bool? SharedFolderEnabled { get; set; }
        public string SharedFolderPath { get; set; }
        public int? SharedFolderPort { get; set; }
        public bool? SharedClipboardEnabled { get; set; }
        public int? SshPort { get; set; }
        public string SshUser { get; set; }
        public string Theme { get; set; }
        public string Resolution { get; set; }
    }

    public class LogEntry
    {
        public string Time { get; set; }
        public string Tag { get; set; }
        public string Text { get; set; }
    }

    internal static class NativeHost
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [DllImport("dwmapi.dll", PreserveSig = true)]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        public static int GetHostTotalRamMB()
        {
            var mem = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(mem) && mem.ullTotalPhys > 0)
                return (int)(mem.ullTotalPhys / (1024UL * 1024UL));
            return 16384;
        }

        public static void ApplyDwmChrome(Window win, bool dark)
        {
            try
            {
                var hwnd = new WindowInteropHelper(win).Handle;
                if (hwnd == IntPtr.Zero) return;
                int corner = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
                int isDark = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref isDark, sizeof(int));
            }
            catch { }
        }

        public static Drawing.Icon CreateAppleBadgeIcon(bool lightAccent)
        {
            const int sz = 64;
            using (var bmp = new Drawing.Bitmap(sz, sz))
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Drawing.Color.Transparent);
                using (var bg = new Drawing2D.GraphicsPath())
                {
                    int r = 14;
                    bg.AddArc(2, 2, r * 2, r * 2, 180, 90);
                    bg.AddArc(sz - 2 - r * 2, 2, r * 2, r * 2, 270, 90);
                    bg.AddArc(sz - 2 - r * 2, sz - 2 - r * 2, r * 2, r * 2, 0, 90);
                    bg.AddArc(2, sz - 2 - r * 2, r * 2, r * 2, 90, 90);
                    bg.CloseFigure();
                    using (var brush = new Drawing2D.LinearGradientBrush(
                        new Drawing.Rectangle(0, 0, sz, sz),
                        lightAccent ? Drawing.Color.FromArgb(37, 99, 235) : Drawing.Color.FromArgb(28, 36, 52),
                        lightAccent ? Drawing.Color.FromArgb(29, 78, 216) : Drawing.Color.FromArgb(15, 23, 42),
                        90f))
                    {
                        g.FillPath(brush, bg);
                    }
                }
                // Crisp Apple silhouette drawn using WPF Geometry -> simplified GDI+ path
                var geo = Geometry.Parse("M18.71,19.5C17.88,20.74 17,21.95 15.66,21.97C14.32,22 13.89,21.18 12.37,21.18C10.84,21.18 10.37,21.95 9.1,22C7.79,22.05 6.8,20.68 5.96,19.47C4.25,17 2.94,12.45 4.7,9.39C5.57,7.87 7.13,6.91 8.82,6.88C10.1,6.86 11.32,7.75 12.11,7.75C12.89,7.75 14.37,6.68 15.92,6.84C16.57,6.87 18.39,7.1 19.56,8.82C19.47,8.88 17.39,10.1 17.41,12.63C17.44,15.65 20.06,16.66 20.09,16.67C20.06,16.74 19.67,18.11 18.71,19.5M13,3.5C13.73,2.67 14.94,2.04 15.94,2C16.07,3.17 15.6,4.35 14.9,5.19C14.21,6.04 13.07,6.7 11.95,6.61C11.8,5.46 12.36,4.26 13,3.5Z");
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.PushTransform(new ScaleTransform(1.9, 1.9));
                    dc.PushTransform(new TranslateTransform(4.8, 4.2));
                    dc.DrawGeometry(Brushes.White, null, geo);
                }
                var rtb = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var ms = new MemoryStream())
                {
                    enc.Save(ms);
                    ms.Position = 0;
                    using (var appleBmp = new Drawing.Bitmap(ms))
                    {
                        g.DrawImage(appleBmp, 0, 0, sz, sz);
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                var icon = (Drawing.Icon)Drawing.Icon.FromHandle(hIcon).Clone();
                DestroyIcon(hIcon);
                return icon;
            }
        }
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
                catch { if (!_running) break; }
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
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            long.TryParse(line.Substring(15).Trim(), out contentLen);

                    int bodyOffset = splitIdx >= 0 ? splitIdx + 4 : headerBytes.Length;
                    int bodyAlready = Math.Max(0, headerBytes.Length - bodyOffset);

                    if (method == "POST" && rawPath.StartsWith("/upload/", StringComparison.Ordinal))
                    {
                        string fname = IOPath.GetFileName(rawPath.Substring(8));
                        if (string.IsNullOrWhiteSpace(fname)) { SendText(ns, "400 Bad Request", "Missing filename"); return; }
                        string dst = IOPath.Combine(_rootDir, fname);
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
                        string fname = IOPath.GetFileName(rawPath.TrimStart('/'));
                        string fpath = IOPath.Combine(_rootDir, fname);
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
                        using (var fs = new FileStream(fpath, FileMode.Open, FileAccess.Read, FileShare.Read)) fs.CopyTo(ns);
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
                    if (Encoding.ASCII.GetString(ms.ToArray()).Contains("\r\n\r\n")) break;
                }
                return ms.ToArray();
            }
        }

        private void SendListing(NetworkStream ns)
        {
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>");
            sb.Append("<title>macOS VM Shared Folder</title>");
            sb.Append("<style>body{font-family:-apple-system,BlinkMacSystemFont,sans-serif;background:#f5f7fa;color:#0f172a;max-width:780px;margin:40px auto;padding:0 20px}");
            sb.Append("h1{font-size:22px;margin-bottom:4px;font-weight:600}p.sub{color:#64748b;font-size:13px;margin-top:0}");
            sb.Append(".card{background:#fff;border:1px solid #e2e8f0;border-radius:12px;padding:18px;box-shadow:0 4px 16px rgba(15,23,42,.04);margin:18px 0}");
            sb.Append(".btn{background:#2563eb;color:#fff;border:none;border-radius:8px;padding:7px 14px;cursor:pointer;font-size:13px;font-weight:500}");
            sb.Append("table{width:100%;border-collapse:collapse}th,td{padding:11px 12px;text-align:left;border-bottom:1px solid #f1f5f9;font-size:13.5px}");
            sb.Append("a{color:#2563eb;text-decoration:none;font-weight:500}a:hover{text-decoration:underline}tr:last-child td{border:none}</style></head><body>");
            sb.Append("<h1>Shared Folder · Windows Host</h1><p class='sub'>Files dropped into the VM Control Center appear here automatically. Download Guest Tools or upload files back to Windows.</p>");
            sb.Append("<div class='card'><input type='file' id='f' multiple> <button class='btn' onclick='up()'>Upload to Windows</button> <span id='st' style='margin-left:10px;color:#64748b;font-size:13px'></span></div>");
            sb.Append("<div class='card' style='padding:6px 12px'><table><tr><th>Name</th><th>Size</th><th>Modified</th></tr>");
            if (Directory.Exists(_rootDir))
            {
                var files = new DirectoryInfo(_rootDir).GetFiles();
                Array.Sort(files, (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                foreach (var fi in files)
                {
                    sb.Append("<tr><td><a href='/").Append(Uri.EscapeDataString(fi.Name)).Append("'>")
                      .Append(WebUtility.HtmlEncode(fi.Name)).Append("</a></td><td>")
                      .Append(FormatSize(fi.Length)).Append("</td><td>")
                      .Append(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")).Append("</td></tr>");
                }
                if (files.Length == 0) sb.Append("<tr><td colspan='3' style='color:#64748b'>Folder is empty. Drag files onto the Control Center window on Windows.</td></tr>");
            }
            sb.Append("</table></div><script>async function up(){const fs=document.getElementById('f').files;const st=document.getElementById('st');");
            sb.Append("for(const f of fs){st.textContent='Uploading '+f.name+'...';await fetch('/upload/'+encodeURIComponent(f.name),{method:'POST',body:f});}");
            sb.Append("st.textContent='Uploaded!';setTimeout(()=>location.reload(),350);}</script></body></html>");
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
        // Updated empirically in Step 1 if 8 GiB ADT is verified on this host.
        private const int VerifiedMaxAdtRamMB = 8192;
        private const bool UseCpuHost = false;

        private readonly string _baseDir;
        private readonly string _configPath;
        private readonly EventWaitHandle _showEvent;
        private readonly Window _win;
        private readonly List<LogEntry> _logs = new List<LogEntry>();
        private readonly object _logLock = new object();
        private readonly int _hostCores;
        private readonly int _hostRamMB;

        private Process _qemuProc;
        private Process _vgpuProc;
        private SharedFolderServer _shareServer;
        private bool _isPaused;
        private bool _isDark;
        private bool _allowExit;
        private string _logFilter = "all";
        private string _lastClipboardHash = "";
        private volatile bool _sshReachable;
        private volatile bool _stopBackground;

        private TimeSpan _lastQemuCpu = TimeSpan.Zero;
        private DateTime _lastCpuSample = DateTime.UtcNow;
        private readonly DispatcherTimer _telemetryTimer;
        private Thread _wakeThread;
        private Thread _clipThread;
        private Forms.NotifyIcon _trayIcon;
        private Forms.ToolStripMenuItem _trayPauseItem;
        private Drawing.Icon _appIcon;

        // UI bindings
        private TextBlock _lblVmTitle, _lblHeroSub, _lblStatusText, _lblCpuVal, _lblRamVal, _lblVgpuVal, _lblIntVal;
        private TextBlock _lblPauseText, _lblThemeText, _lblHostBadge, _lblPresetNotice;
        private Border _badgeStatus;
        private Ellipse _dotStatus;
        private System.Windows.Shapes.Path _icoPause;
        private ProgressBar _barCpu, _barRam;
        private Button _btnStart, _btnPause, _btnStop, _btnShutdown, _btnMaxOut, _btnShot;
        private ToggleButton _navOverview, _navApps, _navSharing, _navHardware, _navStorage, _navConsole;
        private Border _pageOverview, _pageApps, _pageSharing, _pageHardware, _pageStorage, _pageConsole;

        private TextBox _txtVmName, _txtQemuPath, _txtExtraArgs;
        private Slider _sldRam, _sldCpu, _sldDiskGB;
        private TextBlock _lblRamCfg, _lblCpuCfg, _lblRamHint, _lblDiskGB;
        private ComboBox _cmbAccel, _cmbDisplay, _cmbVgpuDriver, _cmbAudio, _cmbRes;
        private CheckBox _chkVgpu, _chkRootRo, _chkAttachData, _chkSharedFolder, _chkSharedClipboard;
        private TextBox _txtBootDisk, _txtRootDisk, _txtDataDisk, _txtSharedFolder, _txtSharePort, _txtSshPort, _txtSshUser, _txtLog;
        private TextBlock _lblShareStatus, _lblClipStatus, _lblAppStatus, _lblBackupStatus;
        private TextBlock _lblCardVgpu, _lblCardAudio, _lblCardClip, _lblCardShare;

        private const string PausePathData = "M6,5 H10 V19 H6 Z M14,5 H18 V19 H14 Z";
        private const string PlayPathData = "M7,4 L20,12 L7,20 Z";

        private const string MainXaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='macOS 27 Control Center'
        Width='1080' Height='720' MinWidth='940' MinHeight='620'
        WindowStartupLocation='CenterScreen'
        Background='{DynamicResource BgApp}'
        Foreground='{DynamicResource TextPrimary}'
        FontFamily='Segoe UI Variable Text, Segoe UI'
        TextOptions.TextFormattingMode='Display'
        UseLayoutRounding='True'
        SnapsToDevicePixels='True'
        AllowDrop='True'>
  <Window.Resources>
    <!-- Light Parallels Desktop 20 Default Palette -->
    <SolidColorBrush x:Key='BgApp' Color='#FFFFFF'/>
    <SolidColorBrush x:Key='BgSidebar' Color='#F5F7FA'/>
    <SolidColorBrush x:Key='BgCard' Color='#FFFFFF'/>
    <SolidColorBrush x:Key='BgCardAlt' Color='#F8FAFC'/>
    <SolidColorBrush x:Key='BgInput' Color='#F8FAFC'/>
    <SolidColorBrush x:Key='BgNavHover' Color='#EAEFF6'/>
    <SolidColorBrush x:Key='BgNavActive' Color='#EBF2FE'/>
    <SolidColorBrush x:Key='FgNav' Color='#475569'/>
    <SolidColorBrush x:Key='FgNavActive' Color='#1D4ED8'/>
    <SolidColorBrush x:Key='BorderSubtle' Color='#E4E8F0'/>
    <SolidColorBrush x:Key='BorderInput' Color='#CBD5E1'/>
    <SolidColorBrush x:Key='TextPrimary' Color='#0F172A'/>
    <SolidColorBrush x:Key='TextSecondary' Color='#475569'/>
    <SolidColorBrush x:Key='TextMuted' Color='#64748B'/>
    <SolidColorBrush x:Key='Accent' Color='#2563EB'/>
    <SolidColorBrush x:Key='HeaderTop' Color='#EEF4FC'/>
    <SolidColorBrush x:Key='HeaderBottom' Color='#FFFFFF'/>
    <SolidColorBrush x:Key='ConsoleBg' Color='#0F172A'/>
    <SolidColorBrush x:Key='ConsoleFg' Color='#E2E8F0'/>

    <LinearGradientBrush x:Key='HeaderShimmer' StartPoint='0,0' EndPoint='1,1'>
      <GradientStop Color='#EFF4FC' Offset='0'/>
      <GradientStop Color='#F8FAFD' Offset='0.55'/>
      <GradientStop Color='#FFFFFF' Offset='1'/>
    </LinearGradientBrush>

    <DropShadowEffect x:Key='CardShadow' BlurRadius='16' ShadowDepth='2' Direction='270' Color='#0F172A' Opacity='0.055'/>

    <!-- Thin Modern ScrollBar -->
    <Style TargetType='ScrollBar'>
      <Setter Property='Width' Value='8'/>
      <Setter Property='Margin' Value='4,0,0,0'/>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ScrollBar'>
            <Grid Background='Transparent'>
              <Track x:Name='PART_Track' IsDirectionReversed='True' Margin='1,4'>
                <Track.Thumb>
                  <Thumb>
                    <Thumb.Template>
                      <ControlTemplate TargetType='Thumb'>
                        <Border Background='#CBD5E1' Opacity='0.55' CornerRadius='3' Margin='1,0'/>
                      </ControlTemplate>
                    </Thumb.Template>
                  </Thumb>
                </Track.Thumb>
                <Track.DecreaseRepeatButton>
                  <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/>
                </Track.DecreaseRepeatButton>
                <Track.IncreaseRepeatButton>
                  <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/>
                </Track.IncreaseRepeatButton>
              </Track>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Sidebar Nav ToggleButton (zero MDL2 / pure Path icons!) -->
    <Style x:Key='NavItem' TargetType='ToggleButton'>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='Foreground' Value='{DynamicResource FgNav}'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='FontWeight' Value='Medium'/>
      <Setter Property='Height' Value='38'/>
      <Setter Property='Margin' Value='10,2'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ToggleButton'>
            <Grid>
              <Border x:Name='Bd' Background='{TemplateBinding Background}' CornerRadius='8' Padding='12,0'>
                <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Left'/>
              </Border>
              <Border x:Name='Bar' Width='3' Height='18' CornerRadius='1.5' Background='{DynamicResource Accent}'
                      HorizontalAlignment='Left' VerticalAlignment='Center' Margin='2,0,0,0' Visibility='Collapsed'/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='{DynamicResource BgNavHover}'/>
                <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
              </Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='{DynamicResource BgNavActive}'/>
                <Setter TargetName='Bar' Property='Visibility' Value='Visible'/>
                <Setter Property='Foreground' Value='{DynamicResource FgNavActive}'/>
                <Setter Property='FontWeight' Value='SemiBold'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Card' TargetType='Border'>
      <Setter Property='Background' Value='{DynamicResource BgCard}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource BorderSubtle}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='CornerRadius' Value='12'/>
      <Setter Property='Padding' Value='18'/>
      <Setter Property='Effect' Value='{StaticResource CardShadow}'/>
    </Style>

    <Style x:Key='BtnBase' TargetType='Button'>
      <Setter Property='FontSize' Value='12.5'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='Padding' Value='14,8'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='BorderBrush' Value='Transparent'/>
      <Setter Property='Foreground' Value='White'/>
      <Setter Property='Background' Value='#2563EB'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                    BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Opacity' Value='0.88'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Opacity' Value='0.78'/></Trigger>
              <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Bd' Property='Opacity' Value='0.42'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='BtnSecondary' TargetType='Button' BasedOn='{StaticResource BtnBase}'>
      <Setter Property='Background' Value='{DynamicResource BgCardAlt}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource BorderInput}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
      <Setter Property='FontWeight' Value='Medium'/>
    </Style>

    <Style x:Key='BtnSuccess' TargetType='Button' BasedOn='{StaticResource BtnBase}'>
      <Setter Property='Background' Value='#16A34A'/>
    </Style>

    <Style x:Key='BtnAmber' TargetType='Button' BasedOn='{StaticResource BtnBase}'>
      <Setter Property='Background' Value='#D97706'/>
    </Style>

    <Style x:Key='BtnDanger' TargetType='Button' BasedOn='{StaticResource BtnBase}'>
      <Setter Property='Background' Value='#DC2626'/>
    </Style>

    <Style x:Key='AppTile' TargetType='Button'>
      <Setter Property='Background' Value='{DynamicResource BgCard}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Height' Value='82'/>
      <Setter Property='Margin' Value='0,0,10,10'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource BorderSubtle}'
                    BorderThickness='1' CornerRadius='12' Padding='14,10' Effect='{StaticResource CardShadow}'>
              <ContentPresenter HorizontalAlignment='Left' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Accent}'/>
                <Setter TargetName='Bd' Property='Background' Value='{DynamicResource BgNavActive}'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='ModernInput' TargetType='TextBox'>
      <Setter Property='Background' Value='{DynamicResource BgInput}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource BorderInput}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Padding' Value='10,6'/>
      <Setter Property='CaretBrush' Value='{DynamicResource TextPrimary}'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='TextBox'>
            <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                    BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7' Padding='{TemplateBinding Padding}'>
              <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType='ComboBox'>
      <Setter Property='Background' Value='{DynamicResource BgInput}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource BorderInput}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Padding' Value='10,5'/>
      <Setter Property='Height' Value='34'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ComboBox'>
            <Grid>
              <ToggleButton Focusable='False' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'
                            ClickMode='Press' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'>
                <ToggleButton.Template>
                  <ControlTemplate TargetType='ToggleButton'>
                    <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                            BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7'>
                      <Path Data='M0,0 L4,4 L8,0' Stroke='{DynamicResource TextMuted}' StrokeThickness='1.5'
                            HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0'/>
                    </Border>
                  </ControlTemplate>
                </ToggleButton.Template>
              </ToggleButton>
              <ContentPresenter IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}'
                                ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                                VerticalAlignment='Center' Margin='10,0,28,0'/>
              <Popup IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>
                <Border Margin='0,3,0,0' MinWidth='{TemplateBinding ActualWidth}' Background='{DynamicResource BgCard}'
                        BorderBrush='{DynamicResource BorderInput}' BorderThickness='1' CornerRadius='8' Padding='4'
                        Effect='{StaticResource CardShadow}'>
                  <ScrollViewer MaxHeight='220'>
                    <StackPanel IsItemsHost='True'/>
                  </ScrollViewer>
                </Border>
              </Popup>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType='ComboBoxItem'>
      <Setter Property='Padding' Value='8,6'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ComboBoxItem'>
            <Border x:Name='Bd' Background='Transparent' CornerRadius='5' Padding='{TemplateBinding Padding}'>
              <ContentPresenter/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsHighlighted' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='{DynamicResource BgNavActive}'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType='ProgressBar'>
      <Setter Property='Height' Value='6'/>
      <Setter Property='Background' Value='{DynamicResource BgNavHover}'/>
      <Setter Property='Foreground' Value='{DynamicResource Accent}'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ProgressBar'>
            <Grid>
              <Border Background='{TemplateBinding Background}' CornerRadius='3'/>
              <Border x:Name='PART_Track' CornerRadius='3'>
                <Border x:Name='PART_Indicator' Background='{TemplateBinding Foreground}' CornerRadius='3' HorizontalAlignment='Left'/>
              </Border>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType='CheckBox'>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Cursor' Value='Hand'/>
    </Style>
  </Window.Resources>

  <Grid>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='236'/>
      <ColumnDefinition Width='*'/>
    </Grid.ColumnDefinitions>

    <!-- SIDEBAR -->
    <Border Grid.Column='0' Background='{DynamicResource BgSidebar}' BorderBrush='{DynamicResource BorderSubtle}' BorderThickness='0,0,1,0'>
      <DockPanel>
        <!-- Brand Header with Real Apple Logo -->
        <StackPanel DockPanel.Dock='Top' Margin='18,22,18,18'>
          <StackPanel Orientation='Horizontal'>
            <Border Width='36' Height='36' CornerRadius='10' Background='#2563EB'>
              <Path Data='M18.71,19.5C17.88,20.74 17,21.95 15.66,21.97C14.32,22 13.89,21.18 12.37,21.18C10.84,21.18 10.37,21.95 9.1,22C7.79,22.05 6.8,20.68 5.96,19.47C4.25,17 2.94,12.45 4.7,9.39C5.57,7.87 7.13,6.91 8.82,6.88C10.1,6.86 11.32,7.75 12.11,7.75C12.89,7.75 14.37,6.68 15.92,6.84C16.57,6.87 18.39,7.1 19.56,8.82C19.47,8.88 17.39,10.1 17.41,12.63C17.44,15.65 20.06,16.66 20.09,16.67C20.06,16.74 19.67,18.11 18.71,19.5M13,3.5C13.73,2.67 14.94,2.04 15.94,2C16.07,3.17 15.6,4.35 14.9,5.19C14.21,6.04 13.07,6.7 11.95,6.61C11.8,5.46 12.36,4.26 13,3.5Z'
                    Fill='White' Width='18' Height='20' Stretch='Uniform' HorizontalAlignment='Center' VerticalAlignment='Center' Margin='0,-1,0,0'/>
            </Border>
            <StackPanel Margin='11,0,0,0' VerticalAlignment='Center'>
              <TextBlock Text='macOS 27' FontSize='15.5' FontWeight='Bold' Foreground='{DynamicResource TextPrimary}'/>
              <TextBlock Text='Control Center' FontSize='11.5' Foreground='{DynamicResource TextMuted}'/>
            </StackPanel>
          </StackPanel>
        </StackPanel>

        <!-- Sidebar Footer: Theme Switch + Host Specs -->
        <StackPanel DockPanel.Dock='Bottom' Margin='14,10,14,16'>
          <Button x:Name='BtnTheme' Style='{StaticResource BtnSecondary}' Margin='0,0,0,10' Padding='10,7' HorizontalContentAlignment='Center'>
            <StackPanel Orientation='Horizontal'>
              <Path Data='M12,3 A9,9 0 1,0 21,12 A7,7 0 0,1 12,3 Z' Fill='{DynamicResource TextSecondary}' Width='13' Height='13' Stretch='Uniform' Margin='0,0,7,0'/>
              <TextBlock x:Name='LblThemeText' Text='Dark Mode' FontSize='12'/>
            </StackPanel>
          </Button>
          <Border Background='{DynamicResource BgCard}' BorderBrush='{DynamicResource BorderSubtle}' BorderThickness='1' CornerRadius='10' Padding='12,10'>
            <StackPanel>
              <TextBlock Text='HOST HARDWARE' FontSize='9.5' FontWeight='Bold' Foreground='{DynamicResource TextMuted}'/>
              <TextBlock x:Name='LblHostBadge' Text='12 Cores · 16 GB RAM' FontSize='12.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,3,0,0'/>
              <TextBlock Text='Snapdragon X Elite · WHPX' FontSize='11' Foreground='{DynamicResource TextMuted}' Margin='0,1,0,0'/>
            </StackPanel>
          </Border>
        </StackPanel>

        <!-- Nav List -->
        <StackPanel>
          <TextBlock Text='WORKSPACE' FontSize='10' FontWeight='Bold' Foreground='{DynamicResource TextMuted}' Margin='22,4,0,6'/>
          <ToggleButton x:Name='NavOverview' Style='{StaticResource NavItem}' IsChecked='True'>
            <StackPanel Orientation='Horizontal'>
              <Path Data='M3,11 L12,3 L21,11 M5,10 V20 H19 V10' Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ToggleButton}}' StrokeThickness='1.7' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Width='15' Height='15' Stretch='Uniform' Margin='0,0,10,0'/>
              <TextBlock Text='Overview' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <ToggleButton x:Name='NavApps' Style='{StaticResource NavItem}'>
            <StackPanel Orientation='Horizontal'>
              <Path Data='M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z' Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ToggleButton}}' StrokeThickness='1.7' StrokeLineJoin='Round' Width='15' Height='15' Stretch='Uniform' Margin='0,0,10,0'/>
              <TextBlock Text='Apps &amp; Coherence' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <ToggleButton x:Name='NavSharing' Style='{StaticResource NavItem}'>
            <StackPanel Orientation='Horizontal'>
              <Path Data='M16,3 L21,8 L16,13 M21,8 H9 M8,21 L3,16 L8,11 M3,16 H15' Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ToggleButton}}' StrokeThickness='1.7' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Width='15' Height='15' Stretch='Uniform' Margin='0,0,10,0'/>
              <TextBlock Text='Sharing &amp; Tools' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>

          <TextBlock Text='CONFIGURATION' FontSize='10' FontWeight='Bold' Foreground='{DynamicResource TextMuted}' Margin='22,18,0,6'/>
          <ToggleButton x:Name='NavHardware' Style='{StaticResource NavItem}'>
            <StackPanel Orientation='Horizontal'>
              <Path Data='M7,7 H17 V17 H7 Z M9,3 V7 M15,3 V7 M9,17 V21 M15,17 V21 M3,9 H7 M3,15 H7 M17,9 H21 M17,15 H21' Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ToggleButton}}' StrokeThickness='1.7' StrokeStartLineCap='Round' StrokeLineJoin='Round' Width='15' Height='15' Stretch='Uniform' Margin='0,0,10,0'/>
              <TextBlock Text='Hardware &amp; GPU' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <ToggleButton x:Name='NavStorage' Style='{StaticResource NavItem}'>
            <StackPanel Orientation='Horizontal'>
              <Path Data='M3,8 L12,3 L21,8 V16 L12,21 L3,16 Z M3,8 L12,13 L21,8 M12,13 V21' Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ToggleButton}}' StrokeThickness='1.7' StrokeLineJoin='Round' Width='15' Height='15' Stretch='Uniform' Margin='0,0,10,0'/>
              <TextBlock Text='Storage &amp; Backups' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <ToggleButton x:Name='NavConsole' Style='{StaticResource NavItem}'>
            <StackPanel Orientation='Horizontal'>
              <Path Data='M4,17 L10,12 L4,7 M12,18 H20' Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ToggleButton}}' StrokeThickness='1.7' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Width='15' Height='15' Stretch='Uniform' Margin='0,0,10,0'/>
              <TextBlock Text='Console &amp; Logs' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
        </StackPanel>
      </DockPanel>
    </Border>

    <!-- MAIN WORKSPACE -->
    <Grid Grid.Column='1' Background='{DynamicResource BgApp}'>
      <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='*'/>
      </Grid.RowDefinitions>

      <!-- Subtle Parallels Top Header Shimmer -->
      <Border Grid.Row='0' Padding='28,22,28,18' BorderBrush='{DynamicResource BorderSubtle}' BorderThickness='0,0,0,1' Background='{DynamicResource HeaderShimmer}'>
        <DockPanel>
          <Border x:Name='BadgeStatus' DockPanel.Dock='Right' Background='#FEF2F2' BorderBrush='#FECACA' BorderThickness='1' CornerRadius='14' Padding='12,5' VerticalAlignment='Center'>
            <StackPanel Orientation='Horizontal'>
              <Ellipse x:Name='DotStatus' Width='8' Height='8' Fill='#EF4444' Margin='0,0,7,0'/>
              <TextBlock x:Name='LblStatusText' Text='Stopped' FontSize='12' FontWeight='SemiBold' Foreground='#B91C1C'/>
            </StackPanel>
          </Border>
          <StackPanel>
            <TextBlock x:Name='LblVmTitle' Text='macOS 27 (Vivobook S15)' FontSize='22' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
            <TextBlock x:Name='LblHeroSub' Text='8 vCPU · 8 GB RAM · Adreno X1-85 (dzn) · VirtIO-SND' FontSize='12.5' Foreground='{DynamicResource TextMuted}' Margin='0,3,0,0'/>
          </StackPanel>
        </DockPanel>
      </Border>

      <!-- PAGE CONTAINER -->
      <Grid Grid.Row='1' Margin='26,20,26,20'>
        <!-- OVERVIEW PAGE -->
        <Border x:Name='PageOverview' Visibility='Visible' RenderTransformOrigin='0.5,0.5'>
          <Border.RenderTransform><TranslateTransform/></Border.RenderTransform>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <!-- Action Toolbar (clean WrapPanel, zero overlap) -->
              <Border Style='{StaticResource Card}' Margin='0,0,0,14' Padding='16,14'>
                <StackPanel>
                  <WrapPanel VerticalAlignment='Center'>
                    <Button x:Name='BtnStart' Style='{StaticResource BtnSuccess}' Padding='13,8' Margin='0,0,7,0'>
                      <StackPanel Orientation='Horizontal'>
                        <Path Data='M7,4 L20,12 L7,20 Z' Fill='White' Width='10' Height='10' Stretch='Uniform' Margin='0,0,7,0'/>
                        <TextBlock Text='Start macOS'/>
                      </StackPanel>
                    </Button>
                    <Button x:Name='BtnPause' Style='{StaticResource BtnAmber}' Padding='12,8' Margin='0,0,7,0' IsEnabled='False'>
                      <StackPanel Orientation='Horizontal'>
                        <Path x:Name='IcoPause' Data='M6,5 H10 V19 H6 Z M14,5 H18 V19 H14 Z' Fill='White' Width='10' Height='10' Stretch='Uniform' Margin='0,0,7,0'/>
                        <TextBlock x:Name='LblPauseText' Text='Pause (0% CPU)'/>
                      </StackPanel>
                    </Button>
                    <Button x:Name='BtnShutdown' Style='{StaticResource BtnSecondary}' Padding='11,8' Margin='0,0,7,0' IsEnabled='False'>
                      <StackPanel Orientation='Horizontal'>
                        <Path Data='M12,3 V11 M7.05,6.05 A7,7 0 1,0 16.95,6.05' Stroke='{DynamicResource TextPrimary}' StrokeThickness='1.8' StrokeStartLineCap='Round' Width='11' Height='11' Stretch='Uniform' Margin='0,0,6,0'/>
                        <TextBlock Text='Shut Down'/>
                      </StackPanel>
                    </Button>
                    <Button x:Name='BtnStop' Style='{StaticResource BtnDanger}' Padding='11,8' Margin='0,0,7,0' IsEnabled='False'>
                      <StackPanel Orientation='Horizontal'>
                        <Path Data='M5,5 H19 V19 H5 Z' Fill='White' Width='9' Height='9' Stretch='Uniform' Margin='0,0,6,0'/>
                        <TextBlock Text='Stop'/>
                      </StackPanel>
                    </Button>
                    <Button x:Name='BtnMaxOut' Style='{StaticResource BtnBase}' Padding='12,8' Margin='0,0,7,0'>
                      <StackPanel Orientation='Horizontal'>
                        <Path Data='M13,2 L4,14 H11 L10,22 L20,10 H13 Z' Fill='White' Width='10' Height='11' Stretch='Uniform' Margin='0,0,6,0'/>
                        <TextBlock Text='Max Out'/>
                      </StackPanel>
                    </Button>
                    <Button x:Name='BtnShot' Style='{StaticResource BtnSecondary}' Padding='11,8' Margin='0,0,0,0'>
                      <StackPanel Orientation='Horizontal'>
                        <Path Data='M4,7 H8 L10,4 H14 L16,7 H20 V19 H4 Z' Stroke='{DynamicResource TextPrimary}' StrokeThickness='1.6' StrokeLineJoin='Round' Width='12' Height='11' Stretch='Uniform' Margin='0,0,6,0'/>
                        <TextBlock Text='Screenshot'/>
                      </StackPanel>
                    </Button>
                  </WrapPanel>
                  <TextBlock x:Name='LblPresetNotice' Text='' FontSize='11.5' Foreground='#16A34A' FontWeight='Medium' Margin='2,6,0,0' Visibility='Collapsed'/>
                </StackPanel>
              </Border>

              <!-- Telemetry Cards -->
              <UniformGrid Columns='4' Margin='0,0,0,14'>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='CPU ACTIVITY' FontSize='10' FontWeight='Bold' Foreground='{DynamicResource TextMuted}'/>
                    <TextBlock x:Name='LblCpuVal' Text='0%' FontSize='23' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,6,0,10'/>
                    <ProgressBar x:Name='BarCpu' Maximum='100' Value='0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='MEMORY USED' FontSize='10' FontWeight='Bold' Foreground='{DynamicResource TextMuted}'/>
                    <TextBlock x:Name='LblRamVal' Text='0 MB' FontSize='23' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,6,0,10'/>
                    <ProgressBar x:Name='BarRam' Maximum='8192' Value='0' Foreground='#16A34A'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='vGPU WORKERS' FontSize='10' FontWeight='Bold' Foreground='{DynamicResource TextMuted}'/>
                    <TextBlock x:Name='LblVgpuVal' Text='Idle' FontSize='23' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,6,0,4'/>
                    <TextBlock Text='Adreno X1-85 (dzn)' FontSize='11.5' Foreground='{DynamicResource TextMuted}'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}'>
                  <StackPanel>
                    <TextBlock Text='INTEGRATION' FontSize='10' FontWeight='Bold' Foreground='{DynamicResource TextMuted}'/>
                    <TextBlock x:Name='LblIntVal' Text='Share On' FontSize='23' FontWeight='SemiBold' Foreground='{DynamicResource Accent}' Margin='0,6,0,4'/>
                    <TextBlock Text='Tray · Share · SSH' FontSize='11.5' Foreground='{DynamicResource TextMuted}'/>
                  </StackPanel>
                </Border>
              </UniformGrid>

              <!-- Feature Summary Cards -->
              <UniformGrid Columns='2' Margin='0,0,0,14'>
                <Border Style='{StaticResource Card}' Margin='0,0,10,10'>
                  <StackPanel>
                    <TextBlock Text='Adreno X1-85 vGPU' FontSize='14' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                    <TextBlock x:Name='LblCardVgpu' Text='Auto (D3D12 / dzn) · 0 crashes' FontSize='12.5' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,0,10'>
                  <StackPanel>
                    <TextBlock Text='Audio &amp; Networking' FontSize='14' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                    <TextBlock x:Name='LblCardAudio' Text='VirtIO-SND (dsound) · SLIRP Ethernet (en0)' FontSize='12.5' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}' Margin='0,0,10,0'>
                  <StackPanel>
                    <TextBlock Text='Shared Clipboard' FontSize='14' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                    <TextBlock x:Name='LblCardClip' Text='Bidirectional SSH (pbcopy / pbpaste)' FontSize='12.5' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
                <Border Style='{StaticResource Card}'>
                  <StackPanel>
                    <TextBlock Text='Shared Folder Bridge' FontSize='14' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                    <TextBlock x:Name='LblCardShare' Text='http://10.0.2.2:8787 (upload &amp; download)' FontSize='12.5' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,0'/>
                  </StackPanel>
                </Border>
              </UniformGrid>

              <!-- Drag & Drop Zone -->
              <Border Background='{DynamicResource BgCardAlt}' BorderBrush='{DynamicResource BorderInput}' BorderThickness='1.5' CornerRadius='12' Padding='22' AllowDrop='True'>
                <StackPanel HorizontalAlignment='Center'>
                  <Path Data='M12,16 V6 M8,10 L12,6 L16,10 M4,18 H20' Stroke='{DynamicResource Accent}' StrokeThickness='1.8' StrokeStartLineCap='Round' StrokeEndLineCap='Round' Width='20' Height='18' Stretch='Uniform' Margin='0,0,0,8'/>
                  <TextBlock Text='Drag &amp; Drop Files Here to Send to macOS' FontSize='13.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' HorizontalAlignment='Center'/>
                  <TextBlock Text='Files appear instantly in Safari at http://10.0.2.2:8787' FontSize='12' Foreground='{DynamicResource TextMuted}' HorizontalAlignment='Center' Margin='0,3,0,0'/>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- APPS & COHERENCE PAGE -->
        <Border x:Name='PageApps' Visibility='Collapsed' RenderTransformOrigin='0.5,0.5'>
          <Border.RenderTransform><TranslateTransform/></Border.RenderTransform>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='macOS App Launcher (Coherence-lite)' FontSize='15.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                  <TextBlock Text='Launch macOS apps directly from Windows or pin them to your Desktop. Requires Guest Tools (SSH Remote Login + key auth).' FontSize='12.5' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,14' TextWrapping='Wrap'/>
                  <UniformGrid Columns='4'>
                    <Button Style='{StaticResource AppTile}' Tag='Finder' x:Name='BtnAppFinder'><StackPanel><TextBlock Text='Finder' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='File manager' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Safari' x:Name='BtnAppSafari'><StackPanel><TextBlock Text='Safari' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Web browser' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Terminal' x:Name='BtnAppTerminal'><StackPanel><TextBlock Text='Terminal' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Shell console' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='System Settings' x:Name='BtnAppSettings'><StackPanel><TextBlock Text='Settings' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Preferences' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Activity Monitor' x:Name='BtnAppActivity'><StackPanel><TextBlock Text='Activity' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Task monitor' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='TextEdit' x:Name='BtnAppTextEdit'><StackPanel><TextBlock Text='TextEdit' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Text editor' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Notes' x:Name='BtnAppNotes'><StackPanel><TextBlock Text='Notes' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='Apple Notes' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                    <Button Style='{StaticResource AppTile}' Tag='Preview' x:Name='BtnAppPreview'><StackPanel><TextBlock Text='Preview' FontSize='14' FontWeight='SemiBold'/><TextBlock Text='PDF &amp; images' FontSize='11' Foreground='{DynamicResource TextMuted}'/></StackPanel></Button>
                  </UniformGrid>
                  <TextBlock x:Name='LblAppStatus' Text='Ready. Run Guest Tools inside macOS to enable one-click SSH app launching.' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,0'/>
                </StackPanel>
              </Border>
              <Border Style='{StaticResource Card}'>
                <StackPanel>
                  <TextBlock Text='Shortcuts &amp; Quick Actions' FontSize='15' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,0,0,10'/>
                  <WrapPanel>
                    <Button x:Name='BtnKeySpotlight' Style='{StaticResource BtnSecondary}' Content='Spotlight (Cmd+Space)' Margin='0,0,8,8'/>
                    <Button x:Name='BtnKeyCmdTab' Style='{StaticResource BtnSecondary}' Content='App Switcher (Cmd+Tab)' Margin='0,0,8,8'/>
                    <Button x:Name='BtnKeyCmdQ' Style='{StaticResource BtnSecondary}' Content='Quit App (Cmd+Q)' Margin='0,0,8,8'/>
                    <Button x:Name='BtnKeyFullscreen' Style='{StaticResource BtnSecondary}' Content='Toggle Fullscreen' Margin='0,0,8,8'/>
                    <Button x:Name='BtnOpenSsh' Style='{StaticResource BtnBase}' Content='Open SSH Shell' Margin='0,0,8,8'/>
                    <Button x:Name='BtnPinShortcuts' Style='{StaticResource BtnSecondary}' Content='Pin Apps to Desktop' Margin='0,0,8,8'/>
                  </WrapPanel>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- SHARING & TOOLS PAGE -->
        <Border x:Name='PageSharing' Visibility='Collapsed' RenderTransformOrigin='0.5,0.5'>
          <Border.RenderTransform><TranslateTransform/></Border.RenderTransform>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <!-- Parallels Guest Tools Card -->
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <DockPanel>
                  <Button x:Name='BtnGuestTools' DockPanel.Dock='Right' Style='{StaticResource BtnBase}' Content='Generate Guest Tools' VerticalAlignment='Center' Margin='14,0,0,0'/>
                  <StackPanel>
                    <TextBlock Text='macOS Guest Tools (Parallels Tools Equivalent)' FontSize='15.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                    <TextBlock Text='Generates install-guest-tools.command in your Shared Folder (http://10.0.2.2:8787). Double-click it in macOS to install your SSH key, enable Remote Login, add a Shared Folder Desktop shortcut, and enable full macOS visual effects.' FontSize='12.5' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,0' TextWrapping='Wrap'/>
                  </StackPanel>
                </DockPanel>
              </Border>

              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Shared Folder (Zero-Setup HTTP Bridge)' FontSize='15.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                  <CheckBox x:Name='ChkSharedFolder' Content='Enable Shared Folder Bridge automatically' IsChecked='True' Margin='0,8,0,12'/>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtSharedFolder' Style='{StaticResource ModernInput}' Grid.Column='0' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseShare' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1' Margin='0,0,8,0'/>
                    <Button x:Name='BtnOpenShare' Style='{StaticResource BtnBase}' Content='Open Folder' Grid.Column='2'/>
                  </Grid>
                  <StackPanel Orientation='Horizontal'>
                    <TextBlock Text='Port:' VerticalAlignment='Center' Foreground='{DynamicResource TextMuted}' Margin='0,0,8,0'/>
                    <TextBox x:Name='TxtSharePort' Style='{StaticResource ModernInput}' Width='80' Text='8787'/>
                    <Button x:Name='BtnCopyShareUrl' Style='{StaticResource BtnSecondary}' Content='Copy macOS URL' Margin='12,0,0,0'/>
                    <TextBlock x:Name='LblShareStatus' Text='' Foreground='#16A34A' VerticalAlignment='Center' Margin='12,0,0,0' FontSize='12' FontWeight='Medium'/>
                  </StackPanel>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Shared Clipboard (Windows to macOS)' FontSize='15.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                  <CheckBox x:Name='ChkSharedClipboard' Content='Enable automatic background clipboard sync (SSH pbcopy / pbpaste)' IsChecked='True' Margin='0,8,0,12'/>
                  <WrapPanel>
                    <Button x:Name='BtnClipPush' Style='{StaticResource BtnBase}' Content='Push to macOS' Margin='0,0,8,0'/>
                    <Button x:Name='BtnClipPull' Style='{StaticResource BtnSecondary}' Content='Pull from macOS' Margin='0,0,12,0'/>
                    <TextBlock x:Name='LblClipStatus' Text='Waiting for SSH' Foreground='{DynamicResource TextMuted}' VerticalAlignment='Center' FontSize='12.5'/>
                  </WrapPanel>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}'>
                <StackPanel>
                  <TextBlock Text='Guest SSH Connection' FontSize='15' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,0,0,10'/>
                  <WrapPanel>
                    <TextBlock Text='Port:' VerticalAlignment='Center' Foreground='{DynamicResource TextMuted}' Margin='0,0,8,0'/>
                    <TextBox x:Name='TxtSshPort' Style='{StaticResource ModernInput}' Width='80' Text='2222' Margin='0,0,16,0'/>
                    <TextBlock Text='User:' VerticalAlignment='Center' Foreground='{DynamicResource TextMuted}' Margin='0,0,8,0'/>
                    <TextBox x:Name='TxtSshUser' Style='{StaticResource ModernInput}' Width='120' Text='macos' Margin='0,0,16,0'/>
                    <Button x:Name='BtnTestSsh' Style='{StaticResource BtnSecondary}' Content='Test Connection'/>
                  </WrapPanel>
                  <TextBlock Text='Default VM login: macos / macos' FontSize='11.5' Foreground='{DynamicResource TextMuted}' Margin='0,8,0,0'/>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- HARDWARE & GPU PAGE -->
        <Border x:Name='PageHardware' Visibility='Collapsed' RenderTransformOrigin='0.5,0.5'>
          <Border.RenderTransform><TranslateTransform/></Border.RenderTransform>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <!-- Smart Presets Bar -->
              <Border Style='{StaticResource Card}' Margin='0,0,0,14' Padding='16,14'>
                <DockPanel>
                  <WrapPanel DockPanel.Dock='Right'>
                    <Button x:Name='BtnMaxOutHw' Style='{StaticResource BtnBase}' Content='Max Out for This Device' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBalancedHw' Style='{StaticResource BtnSecondary}' Content='Balanced' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBatteryHw' Style='{StaticResource BtnSecondary}' Content='Battery Saver'/>
                  </WrapPanel>
                  <StackPanel VerticalAlignment='Center'>
                    <TextBlock Text='Performance Presets' FontSize='14.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}'/>
                    <TextBlock Text='Auto-tuned safely from detected host cores and RAM' FontSize='12' Foreground='{DynamicResource TextMuted}'/>
                  </StackPanel>
                </DockPanel>
              </Border>

              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Compute &amp; Memory' FontSize='15.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,0,0,12'/>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
                    <TextBlock Text='VM Name' VerticalAlignment='Center' Foreground='{DynamicResource TextSecondary}'/>
                    <TextBox x:Name='TxtVmName' Style='{StaticResource ModernInput}' Grid.Column='1'/>
                  </Grid>
                  <Grid Margin='0,0,0,10'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/><ColumnDefinition Width='95'/></Grid.ColumnDefinitions>
                    <TextBlock Text='Memory (RAM)' VerticalAlignment='Center' Foreground='{DynamicResource TextSecondary}'/>
                    <Slider x:Name='SldRam' Grid.Column='1' Minimum='2048' Maximum='8192' TickFrequency='512' IsSnapToTickEnabled='True' VerticalAlignment='Center' Margin='0,0,14,0'/>
                    <TextBlock x:Name='LblRamCfg' Grid.Column='2' Text='8192 MB' FontWeight='SemiBold' VerticalAlignment='Center' HorizontalAlignment='Right'/>
                  </Grid>
                  <TextBlock x:Name='LblRamHint' Text='' FontSize='11.5' Foreground='#16A34A' Margin='170,-4,0,12'/>
                  <Grid>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/><ColumnDefinition Width='95'/></Grid.ColumnDefinitions>
                    <TextBlock Text='Processor Cores' VerticalAlignment='Center' Foreground='{DynamicResource TextSecondary}'/>
                    <Slider x:Name='SldCpu' Grid.Column='1' Minimum='1' Maximum='8' TickFrequency='1' IsSnapToTickEnabled='True' VerticalAlignment='Center' Margin='0,0,14,0'/>
                    <TextBlock x:Name='LblCpuCfg' Grid.Column='2' Text='8 vCPUs' FontWeight='SemiBold' VerticalAlignment='Center' HorizontalAlignment='Right'/>
                  </Grid>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Graphics, vGPU &amp; Audio' FontSize='15.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,0,0,12'/>
                  <CheckBox x:Name='ChkVgpu' Content='Enable Adreno X1-85 Hardware vGPU Acceleration (xm2v-server)' IsChecked='True' Margin='0,0,0,12'/>
                  <UniformGrid Columns='2'>
                    <StackPanel Margin='0,0,12,10'>
                      <TextBlock Text='vGPU Backend' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbVgpuDriver'/>
                    </StackPanel>
                    <StackPanel Margin='0,0,0,10'>
                      <TextBlock Text='Hypervisor Accelerator' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbAccel'/>
                    </StackPanel>
                    <StackPanel Margin='0,0,12,10'>
                      <TextBlock Text='Display Controller' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbDisplay'/>
                    </StackPanel>
                    <StackPanel Margin='0,0,0,10'>
                      <TextBlock Text='Resolution (virtio-gpu)' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbRes'/>
                    </StackPanel>
                    <StackPanel Margin='0,0,12,0'>
                      <TextBlock Text='Audio Backend (VirtIO-SND)' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                      <ComboBox x:Name='CmbAudio'/>
                    </StackPanel>
                  </UniformGrid>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}'>
                <StackPanel>
                  <TextBlock Text='Advanced' FontSize='15' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,0,0,10'/>
                  <Grid Margin='0,0,0,10'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='140'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBlock Text='QEMU Executable' VerticalAlignment='Center' Foreground='{DynamicResource TextSecondary}'/>
                    <TextBox x:Name='TxtQemuPath' Style='{StaticResource ModernInput}' Grid.Column='1' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseQemu' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='2'/>
                  </Grid>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='140'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
                    <TextBlock Text='Extra Flags' VerticalAlignment='Center' Foreground='{DynamicResource TextSecondary}'/>
                    <TextBox x:Name='TxtExtraArgs' Style='{StaticResource ModernInput}' Grid.Column='1'/>
                  </Grid>
                  <Button x:Name='BtnSaveHw' Style='{StaticResource BtnBase}' Content='Save Settings' HorizontalAlignment='Right' MinWidth='140'/>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- STORAGE & BACKUPS PAGE -->
        <Border x:Name='PageStorage' Visibility='Collapsed' RenderTransformOrigin='0.5,0.5'>
          <Border.RenderTransform><TranslateTransform/></Border.RenderTransform>
          <ScrollViewer VerticalScrollBarVisibility='Auto'>
            <StackPanel>
              <Border Style='{StaticResource Card}' Margin='0,0,0,14'>
                <StackPanel>
                  <TextBlock Text='Virtual Disks' FontSize='15.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,0,0,14'/>
                  <TextBlock Text='Boot ESP Image (virtio-blk-pci)' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                  <Grid Margin='0,0,0,12'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtBootDisk' Style='{StaticResource ModernInput}' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseBoot' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1'/>
                  </Grid>
                  <TextBlock Text='macOS Root Container (os-full.raw)' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                  <Grid Margin='0,0,0,8'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtRootDisk' Style='{StaticResource ModernInput}' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseRoot' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1'/>
                  </Grid>
                  <CheckBox x:Name='ChkRootRo' Content='Mount root container read-only' Margin='0,0,0,14'/>
                  <TextBlock Text='User Data Virtual Disk (slot 27)' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,0,0,4'/>
                  <Grid Margin='0,0,0,8'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                    <TextBox x:Name='TxtDataDisk' Style='{StaticResource ModernInput}' Margin='0,0,8,0'/>
                    <Button x:Name='BtnBrowseData' Style='{StaticResource BtnSecondary}' Content='Browse...' Grid.Column='1'/>
                  </Grid>
                  <CheckBox x:Name='ChkAttachData' Content='Attach user data virtual disk on boot'/>
                </StackPanel>
              </Border>

              <Border Style='{StaticResource Card}'>
                <StackPanel>
                  <TextBlock Text='Backups, Setup Reset &amp; Disk Tools' FontSize='15' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimary}' Margin='0,0,0,12'/>
                  <Grid Margin='0,0,0,14'>
                    <Grid.ColumnDefinitions><ColumnDefinition Width='170'/><ColumnDefinition Width='*'/><ColumnDefinition Width='80'/></Grid.ColumnDefinitions>
                    <TextBlock Text='New Virtual Disk Size' VerticalAlignment='Center' Foreground='{DynamicResource TextSecondary}'/>
                    <Slider x:Name='SldDiskGB' Grid.Column='1' Minimum='1' Maximum='256' Value='15' IsSnapToTickEnabled='True' TickFrequency='1' VerticalAlignment='Center' Margin='0,0,14,0'/>
                    <TextBlock x:Name='LblDiskGB' Grid.Column='2' Text='15 GB' FontWeight='SemiBold' VerticalAlignment='Center' HorizontalAlignment='Right'/>
                  </Grid>
                  <WrapPanel>
                    <Button x:Name='BtnCreateDisk' Style='{StaticResource BtnBase}' Content='Create Data Disk' Margin='0,0,8,8'/>
                    <Button x:Name='BtnSaveStorage' Style='{StaticResource BtnSecondary}' Content='Save Settings' Margin='0,0,8,8'/>
                    <Button x:Name='BtnCreateBackup' Style='{StaticResource BtnSecondary}' Content='Create Clean Backup' Margin='0,0,8,8'/>
                    <Button x:Name='BtnResetNvram' Style='{StaticResource BtnSecondary}' Content='Reset NVRAM' Margin='0,0,8,8'/>
                    <Button x:Name='BtnWipeSetup' Style='{StaticResource BtnDanger}' Content='Wipe &amp; Run Setup' Margin='0,0,8,8'/>
                    <Button x:Name='BtnOpenFolder' Style='{StaticResource BtnSecondary}' Content='Open VM Folder' Margin='0,0,0,8'/>
                  </WrapPanel>
                  <TextBlock x:Name='LblBackupStatus' Text='' FontSize='12' Foreground='{DynamicResource TextMuted}' Margin='0,4,0,0'/>
                </StackPanel>
              </Border>
            </StackPanel>
          </ScrollViewer>
        </Border>

        <!-- CONSOLE & LOGS PAGE -->
        <Border x:Name='PageConsole' Visibility='Collapsed' Style='{StaticResource Card}' Padding='14' RenderTransformOrigin='0.5,0.5'>
          <Border.RenderTransform><TranslateTransform/></Border.RenderTransform>
          <DockPanel>
            <DockPanel DockPanel.Dock='Top' Margin='0,0,0,10'>
              <WrapPanel DockPanel.Dock='Left'>
                <Button x:Name='BtnFiltAll' Style='{StaticResource BtnBase}' Content='All' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnFiltQemu' Style='{StaticResource BtnSecondary}' Content='QEMU' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnFiltVgpu' Style='{StaticResource BtnSecondary}' Content='vGPU' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnFiltShare' Style='{StaticResource BtnSecondary}' Content='Sharing' Padding='12,5' Margin='0,0,6,0'/>
              </WrapPanel>
              <WrapPanel HorizontalAlignment='Right'>
                <Button x:Name='BtnCopyLog' Style='{StaticResource BtnSecondary}' Content='Copy Log' Padding='12,5' Margin='0,0,6,0'/>
                <Button x:Name='BtnClearLog' Style='{StaticResource BtnSecondary}' Content='Clear' Padding='12,5'/>
              </WrapPanel>
            </DockPanel>
            <TextBox x:Name='TxtLog' Background='{DynamicResource ConsoleBg}' Foreground='{DynamicResource ConsoleFg}'
                     BorderBrush='{DynamicResource BorderSubtle}' BorderThickness='1'
                     FontFamily='Cascadia Mono, Consolas' FontSize='11.5' IsReadOnly='True' TextWrapping='NoWrap'
                     VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Auto' Padding='12'/>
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
            _configPath = IOPath.Combine(_baseDir, "vm-launcher-config.json");
            _hostCores = Math.Max(1, Environment.ProcessorCount);
            _hostRamMB = NativeHost.GetHostTotalRamMB();

            _win = (Window)XamlReader.Parse(MainXaml);
            _appIcon = NativeHost.CreateAppleBadgeIcon(true);
            try
            {
                _win.Icon = Imaging.CreateBitmapSourceFromHIcon(
                    _appIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            catch { }

            BindControls();
            WireEvents();
            BuildTray();
            LoadConfig();
            _win.SourceInitialized += (s, e) => NativeHost.ApplyDwmChrome(_win, _isDark);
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
                if (_appIcon != null) _appIcon.Dispose();
            };
        }

        public Window Window { get { return _win; } }

        private static string ResolveBaseDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(IOPath.Combine(exeDir, "qemu", "qemu-system-aarch64.exe"))) return exeDir;
            string link = IOPath.Combine(exeDir, "vm-base.txt");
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
            _dotStatus = F<Ellipse>("DotStatus");
            _lblStatusText = F<TextBlock>("LblStatusText");
            _lblCpuVal = F<TextBlock>("LblCpuVal");
            _lblRamVal = F<TextBlock>("LblRamVal");
            _lblVgpuVal = F<TextBlock>("LblVgpuVal");
            _lblIntVal = F<TextBlock>("LblIntVal");
            _lblPauseText = F<TextBlock>("LblPauseText");
            _lblThemeText = F<TextBlock>("LblThemeText");
            _lblHostBadge = F<TextBlock>("LblHostBadge");
            _lblPresetNotice = F<TextBlock>("LblPresetNotice");
            _icoPause = F<System.Windows.Shapes.Path>("IcoPause");
            _barCpu = F<ProgressBar>("BarCpu");
            _barRam = F<ProgressBar>("BarRam");
            _btnStart = F<Button>("BtnStart");
            _btnPause = F<Button>("BtnPause");
            _btnShutdown = F<Button>("BtnShutdown");
            _btnStop = F<Button>("BtnStop");
            _btnMaxOut = F<Button>("BtnMaxOut");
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
            _cmbRes = F<ComboBox>("CmbRes");
            _cmbAudio = F<ComboBox>("CmbAudio");
            _txtQemuPath = F<TextBox>("TxtQemuPath");
            _txtExtraArgs = F<TextBox>("TxtExtraArgs");

            _cmbVgpuDriver.ItemsSource = new[] { "auto (recommended)", "dzn (Adreno via D3D12)", "qcvk (Adreno Vulkan)" };
            _cmbAccel.ItemsSource = new[] { "whpx", "tcg" };
            _cmbDisplay.ItemsSource = new[] { "ramfb (sdl)", "ramfb (gtk)", "virtio-gpu-pci (sdl)" };
            _cmbRes.ItemsSource = new[] { "800x600", "1280x800", "1440x900", "1920x1080" };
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
            _lblBackupStatus = F<TextBlock>("LblBackupStatus");

            _txtLog = F<TextBox>("TxtLog");
            _lblCardVgpu = F<TextBlock>("LblCardVgpu");
            _lblCardAudio = F<TextBlock>("LblCardAudio");
            _lblCardClip = F<TextBlock>("LblCardClip");
            _lblCardShare = F<TextBlock>("LblCardShare");

            _lblHostBadge.Text = _hostCores + " Cores · " + Math.Round(_hostRamMB / 1024.0) + " GB RAM";
            _sldRam.Maximum = VerifiedMaxAdtRamMB;
        }

        private void WireEvents()
        {
            _navOverview.Click += (s, e) => SelectPage(_navOverview, _pageOverview);
            _navApps.Click += (s, e) => SelectPage(_navApps, _pageApps);
            _navSharing.Click += (s, e) => SelectPage(_navSharing, _pageSharing);
            _navHardware.Click += (s, e) => SelectPage(_navHardware, _pageHardware);
            _navStorage.Click += (s, e) => SelectPage(_navStorage, _pageStorage);
            _navConsole.Click += (s, e) => SelectPage(_navConsole, _pageConsole);

            F<Button>("BtnTheme").Click += (s, e) => { ApplyTheme(!_isDark); SaveConfig(); };
            _btnStart.Click += (s, e) => StartVm();
            _btnPause.Click += (s, e) => TogglePause();
            _btnShutdown.Click += (s, e) => GracefulShutdown();
            _btnStop.Click += (s, e) => StopVm();
            _btnMaxOut.Click += (s, e) => ApplyMaxOutPreset();
            F<Button>("BtnMaxOutHw").Click += (s, e) => ApplyMaxOutPreset();
            F<Button>("BtnBalancedHw").Click += (s, e) => ApplyPreset(Math.Min(6, Math.Max(2, _hostCores / 2)), 4096, "Balanced");
            F<Button>("BtnBatteryHw").Click += (s, e) => ApplyPreset(Math.Min(4, _hostCores), 4096, "Battery Saver");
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
            F<Button>("BtnGuestTools").Click += (s, e) => GenerateGuestTools();

            F<Button>("BtnBrowseShare").Click += (s, e) => BrowseFolder(_txtSharedFolder);
            F<Button>("BtnOpenShare").Click += (s, e) => { Directory.CreateDirectory(_txtSharedFolder.Text); Process.Start("explorer.exe", _txtSharedFolder.Text); };
            F<Button>("BtnCopyShareUrl").Click += (s, e) => { Clipboard.SetText("http://10.0.2.2:" + ParsePort(_txtSharePort.Text, 8787)); _lblShareStatus.Text = "Copied URL!"; };
            _chkSharedFolder.Click += (s, e) => { SaveConfig(); StartSharedFolderIfEnabled(); };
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

            F<Button>("BtnSaveHw").Click += (s, e) => { SaveConfig(); AddLog("sys", "Hardware settings saved."); };
            F<Button>("BtnSaveStorage").Click += (s, e) => { SaveConfig(); AddLog("sys", "Storage settings saved."); };
            F<Button>("BtnCreateDisk").Click += (s, e) => CreateDataDisk();
            F<Button>("BtnCreateBackup").Click += (s, e) => CreateCleanBackup();
            F<Button>("BtnResetNvram").Click += (s, e) => ResetNvram();
            F<Button>("BtnWipeSetup").Click += (s, e) => WipeAndRunSetup();
            F<Button>("BtnOpenFolder").Click += (s, e) => Process.Start("explorer.exe", _baseDir);

            F<Button>("BtnFiltAll").Click += (s, e) => { _logFilter = "all"; RenderLogs(); };
            F<Button>("BtnFiltQemu").Click += (s, e) => { _logFilter = "qemu"; RenderLogs(); };
            F<Button>("BtnFiltVgpu").Click += (s, e) => { _logFilter = "xm2v"; RenderLogs(); };
            F<Button>("BtnFiltShare").Click += (s, e) => { _logFilter = "share"; RenderLogs(); };
            F<Button>("BtnCopyLog").Click += (s, e) => Clipboard.SetText(_txtLog.Text);
            F<Button>("BtnClearLog").Click += (s, e) => { lock (_logLock) _logs.Clear(); RenderLogs(); };
        }

        private void ApplyTheme(bool dark)
        {
            _isDark = dark;
            var r = _win.Resources;
            if (!dark)
            {
                SetBrush(r, "BgApp", "#FFFFFF");
                SetBrush(r, "BgSidebar", "#F5F7FA");
                SetBrush(r, "BgCard", "#FFFFFF");
                SetBrush(r, "BgCardAlt", "#F8FAFC");
                SetBrush(r, "BgInput", "#F8FAFC");
                SetBrush(r, "BgNavHover", "#EAEFF6");
                SetBrush(r, "BgNavActive", "#EBF2FE");
                SetBrush(r, "FgNav", "#475569");
                SetBrush(r, "FgNavActive", "#1D4ED8");
                SetBrush(r, "BorderSubtle", "#E4E8F0");
                SetBrush(r, "BorderInput", "#CBD5E1");
                SetBrush(r, "TextPrimary", "#0F172A");
                SetBrush(r, "TextSecondary", "#475569");
                SetBrush(r, "TextMuted", "#64748B");
                SetBrush(r, "ConsoleBg", "#0F172A");
                SetBrush(r, "ConsoleFg", "#E2E8F0");
                r["HeaderShimmer"] = new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#EFF4FC"),
                    (Color)ColorConverter.ConvertFromString("#FFFFFF"),
                    new Point(0, 0), new Point(1, 1));
                _lblThemeText.Text = "Dark Mode";
            }
            else
            {
                SetBrush(r, "BgApp", "#0E1117");
                SetBrush(r, "BgSidebar", "#131822");
                SetBrush(r, "BgCard", "#171D28");
                SetBrush(r, "BgCardAlt", "#121822");
                SetBrush(r, "BgInput", "#0F141C");
                SetBrush(r, "BgNavHover", "#1E2636");
                SetBrush(r, "BgNavActive", "#1E2F4D");
                SetBrush(r, "FgNav", "#94A3B8");
                SetBrush(r, "FgNavActive", "#93C5FD");
                SetBrush(r, "BorderSubtle", "#242D3E");
                SetBrush(r, "BorderInput", "#334155");
                SetBrush(r, "TextPrimary", "#F1F5F9");
                SetBrush(r, "TextSecondary", "#CBD5E1");
                SetBrush(r, "TextMuted", "#94A3B8");
                SetBrush(r, "ConsoleBg", "#0A0D12");
                SetBrush(r, "ConsoleFg", "#CBD5E1");
                r["HeaderShimmer"] = new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#151C28"),
                    (Color)ColorConverter.ConvertFromString("#0E1117"),
                    new Point(0, 0), new Point(1, 1));
                _lblThemeText.Text = "Light Mode";
            }
            NativeHost.ApplyDwmChrome(_win, dark);
        }

        private static void SetBrush(ResourceDictionary r, string key, string hex)
        {
            r[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        private void SelectPage(ToggleButton active, Border page)
        {
            foreach (var tb in new[] { _navOverview, _navApps, _navSharing, _navHardware, _navStorage, _navConsole })
                tb.IsChecked = (tb == active);
            foreach (var p in new[] { _pageOverview, _pageApps, _pageSharing, _pageHardware, _pageStorage, _pageConsole })
                p.Visibility = (p == page) ? Visibility.Visible : Visibility.Collapsed;

            // Smooth 160ms Parallels-style fade + slight lift transition
            page.Opacity = 0.0;
            var tt = page.RenderTransform as TranslateTransform;
            if (tt == null) { tt = new TranslateTransform(); page.RenderTransform = tt; }
            tt.Y = 6;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            page.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        }

        private void ApplyMaxOutPreset()
        {
            int maxCpu = Math.Min(8, Math.Max(1, _hostCores - 2));
            int maxRam = Math.Min(VerifiedMaxAdtRamMB, Math.Max(4096, ((_hostRamMB / 2) / 512) * 512));
            _cmbAccel.SelectedItem = "whpx";
            _chkVgpu.IsChecked = true;
            _cmbVgpuDriver.SelectedIndex = 0; // auto (dzn)
            _cmbAudio.SelectedItem = "dsound";
            _cmbDisplay.SelectedItem = "ramfb (sdl)";
            _chkSharedFolder.IsChecked = true;
            _chkSharedClipboard.IsChecked = true;
            ApplyPreset(maxCpu, maxRam, "Maxed for this device");
        }

        private void ApplyPreset(int cpu, int ram, string label)
        {
            _sldCpu.Value = Math.Max(_sldCpu.Minimum, Math.Min(_sldCpu.Maximum, cpu));
            _sldRam.Value = Math.Max(_sldRam.Minimum, Math.Min(_sldRam.Maximum, ram));
            UpdateSliderLabels();
            SaveConfig();
            string msg = label + ": " + (int)_sldCpu.Value + " vCPUs · " + ((int)_sldRam.Value / 1024.0).ToString("0.#") + " GB RAM · Adreno dzn · VirtIO-SND";
            _lblPresetNotice.Text = msg;
            _lblPresetNotice.Visibility = Visibility.Visible;
            AddLog("sys", msg);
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
            openShare.Click += (s, e) => { Directory.CreateDirectory(_txtSharedFolder.Text); Process.Start("explorer.exe", _txtSharedFolder.Text); };
            var pushClip = new Forms.ToolStripMenuItem("Push Clipboard to macOS");
            pushClip.Click += (s, e) => PushClipboardAsync(true);
            var pullClip = new Forms.ToolStripMenuItem("Pull Clipboard from macOS");
            pullClip.Click += (s, e) => PullClipboardAsync(true);
            shareMenu.DropDownItems.AddRange(new Forms.ToolStripItem[] { openShare, pushClip, pullClip });

            var shotItem = new Forms.ToolStripMenuItem("Take Screenshot");
            shotItem.Click += (s, e) => TakeScreenshot();
            var stopItem = new Forms.ToolStripMenuItem("Force Stop VM");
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
                Icon = _appIcon,
                Text = "macOS 27 Control Center",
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
            string defaultShare = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-Shared");
            return new VmConfig
            {
                VmName = "macOS 27 (Vivobook S15)",
                RamMB = 4096,
                CpuCores = Math.Min(8, Math.Max(4, _hostCores - 4)),
                Accelerator = "whpx",
                DisplayMode = "ramfb (sdl)",
                EnableVgpu = true,
                VgpuDriver = "auto",
                AudioBackend = "dsound",
                QemuPath = IOPath.Combine(_baseDir, "qemu", "qemu-system-aarch64.exe"),
                FirmwareCodePath = IOPath.Combine(_baseDir, "qemu", "share", "edk2-aarch64-code.fd"),
                FirmwareVarsPath = IOPath.Combine(_baseDir, "edk2-aarch64-vars-dual.fd"),
                BootDiskPath = IOPath.Combine(_baseDir, "disk", "boot-esp.img"),
                RootDiskPath = IOPath.Combine(_baseDir, "apfs-work", "os-full.raw"),
                DataDiskPath = IOPath.Combine(_baseDir, "disk", "macos-15g.img"),
                RootReadOnly = false,
                AttachDataDisk = false,
                DataDiskSizeGB = 15,
                ExtraArgs = "",
                SharedFolderEnabled = true,
                SharedFolderPath = defaultShare,
                SharedFolderPort = 8787,
                SharedClipboardEnabled = true,
                SshPort = 2222,
                SshUser = "macos",
                Theme = "light",
                Resolution = "800x600"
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
            string defShare = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-Shared");

            _txtVmName.Text = cfg.VmName ?? "macOS 27 (Vivobook S15)";
            _sldRam.Value = Math.Max(_sldRam.Minimum, Math.Min(_sldRam.Maximum, cfg.RamMB > 0 ? cfg.RamMB : 4096));
            _sldCpu.Value = Math.Max(_sldCpu.Minimum, Math.Min(_sldCpu.Maximum, cfg.CpuCores > 0 ? cfg.CpuCores : 6));
            _cmbAccel.SelectedItem = cfg.Accelerator == "tcg" ? "tcg" : "whpx";
            _cmbDisplay.SelectedItem = _cmbDisplay.Items.Contains(cfg.DisplayMode) ? cfg.DisplayMode : "ramfb (sdl)";
            _cmbRes.SelectedItem = (!string.IsNullOrEmpty(cfg.Resolution) && _cmbRes.Items.Contains(cfg.Resolution)) ? cfg.Resolution : "800x600";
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

            ApplyTheme(string.Equals(cfg.Theme, "dark", StringComparison.OrdinalIgnoreCase));
            UpdateSliderLabels();
            RefreshHeader();
            AddLog("sys", "Control Center ready (" + _hostCores + " host cores, " + _hostRamMB + " MB RAM). Base dir: " + _baseDir);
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
                FirmwareCodePath = IOPath.Combine(_baseDir, "qemu", "share", "edk2-aarch64-code.fd"),
                FirmwareVarsPath = IOPath.Combine(_baseDir, "edk2-aarch64-vars-dual.fd"),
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
                SshUser = string.IsNullOrWhiteSpace(_txtSshUser.Text) ? "macos" : _txtSshUser.Text.Trim(),
                Theme = _isDark ? "dark" : "light",
                Resolution = (_cmbRes.SelectedItem ?? "800x600").ToString()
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
                _lblRamHint.Text = "Optimal headroom for Windows and Adreno D3D12 shader workers.";
                _lblRamHint.Foreground = BrushFromHex("#16A34A");
            }
            else if (ram <= 8192)
            {
                _lblRamHint.Text = "Maximum verified macOS ADT ceiling (8 GiB). Close heavy host apps for best speed.";
                _lblRamHint.Foreground = BrushFromHex("#2563EB");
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
            _lblCardClip.Text = (cfg.SharedClipboardEnabled ?? true) ? "Enabled (SSH pbcopy / pbpaste)" : "Disabled";
            _lblCardShare.Text = (cfg.SharedFolderEnabled ?? true) ? "http://10.0.2.2:" + (cfg.SharedFolderPort ?? 8787) : "Disabled";
        }

        private void StartSharedFolderIfEnabled()
        {
            if (_shareServer != null) { _shareServer.Dispose(); _shareServer = null; }
            if (!(_chkSharedFolder.IsChecked ?? true))
            {
                _lblShareStatus.Text = "Stopped";
                _lblShareStatus.Foreground = BrushFromHex("#64748B");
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
                _lblShareStatus.Foreground = BrushFromHex("#16A34A");
            }
            catch (Exception ex)
            {
                _lblShareStatus.Text = "Port busy: " + ex.Message;
                _lblShareStatus.Foreground = BrushFromHex("#DC2626");
                AddLog("share", "Shared Folder start failed: " + ex.Message);
            }
        }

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
                        File.Copy(f, IOPath.Combine(dstDir, IOPath.GetFileName(f)), true);
                        copied++;
                        AddLog("share", "Shared file ready for macOS: " + IOPath.GetFileName(f));
                    }
                }
                catch (Exception ex) { AddLog("share", "Drop copy failed (" + f + "): " + ex.Message); }
            }
            if (copied > 0)
            {
                _lblShareStatus.Text = copied + " file(s) shared!";
                _lblShareStatus.Foreground = BrushFromHex("#16A34A");
            }
        }

        private void GenerateGuestTools()
        {
            try
            {
                string sshDir = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
                Directory.CreateDirectory(sshDir);
                string privKey = IOPath.Combine(sshDir, "id_ed25519");
                string pubKey = privKey + ".pub";
                if (!File.Exists(pubKey))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "ssh-keygen.exe",
                        Arguments = "-t ed25519 -N \"\" -f \"" + privKey + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi)) p.WaitForExit(5000);
                }
                string keyText = File.Exists(pubKey) ? File.ReadAllText(pubKey).Trim() : "";
                int port = ParsePort(_txtSharePort.Text, 8787);
                string shareDir = _txtSharedFolder.Text.Trim();
                Directory.CreateDirectory(shareDir);
                string scriptPath = IOPath.Combine(shareDir, "install-guest-tools.command");
                var sb = new StringBuilder();
                sb.Append("#!/bin/bash\n");
                sb.Append("# Parallels-style Guest Tools for Snapdragon macOS 27 VM\n");
                sb.Append("set -e\n");
                sb.Append("echo 'Installing Windows Host integration...'\n");
                sb.Append("mkdir -p ~/.ssh && chmod 700 ~/.ssh\n");
                if (!string.IsNullOrEmpty(keyText))
                {
                    sb.Append("grep -qxF '").Append(keyText).Append("' ~/.ssh/authorized_keys 2>/dev/null || echo '")
                      .Append(keyText).Append("' >> ~/.ssh/authorized_keys\n");
                    sb.Append("chmod 600 ~/.ssh/authorized_keys\n");
                }
                sb.Append("sudo systemsetup -setremotelogin on || true\n");
                sb.Append("defaults write com.apple.universalaccess reduceTransparency -bool false || true\n");
                sb.Append("printf '[InternetShortcut]\\nURL=http://10.0.2.2:").Append(port).Append("\\n' > ~/Desktop/Windows-Shared-Folder.url\n");
                sb.Append("echo 'Done! Shared Clipboard, App Launching, and Shared Folder are ready.'\n");
                File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(false));
                _lblShareStatus.Text = "Guest Tools ready!";
                _lblShareStatus.Foreground = BrushFromHex("#16A34A");
                AddLog("share", "Generated install-guest-tools.command in " + shareDir + " (open http://10.0.2.2:" + port + " in macOS Safari)");
            }
            catch (Exception ex)
            {
                _lblShareStatus.Text = "Error: " + ex.Message;
                _lblShareStatus.Foreground = BrushFromHex("#DC2626");
                AddLog("share", "Guest Tools error: " + ex.Message);
            }
        }

        private bool StartVgpuServer(string vgpuDriver)
        {
            string srvExe = IOPath.Combine(_baseDir, "xm2v-server.exe");
            if (!File.Exists(srvExe)) { AddLog("xm2v", "WARNING: xm2v-server.exe not found — continuing without vGPU."); return false; }
            StopVgpuServer();
            foreach (var old in Process.GetProcessesByName("xm2v-server"))
                try { old.Kill(); old.WaitForExit(1000); } catch { }
            string icdToken = (vgpuDriver == "dzn" || vgpuDriver == "qcvk") ? vgpuDriver : "auto";
            string loaderPath = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vulkan-1.dll");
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
            catch (Exception ex) { AddLog("xm2v", "Launch failed: " + ex.Message); return false; }
        }

        private void StopVgpuServer()
        {
            if (_vgpuProc != null) { try { if (!_vgpuProc.HasExited) _vgpuProc.Kill(); } catch { } _vgpuProc = null; }
            foreach (var old in Process.GetProcessesByName("xm2v-server")) try { old.Kill(); } catch { }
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
                foreach (var p in existingQemu) try { p.Kill(); p.WaitForExit(3000); } catch { }
                StopVgpuServer();
                Thread.Sleep(250);
            }

            var cfg = ReadConfig();
            SaveConfig();
            if (!File.Exists(cfg.QemuPath)) { AddLog("qemu", "ERROR: QEMU not found: " + cfg.QemuPath); return; }
            if (!File.Exists(cfg.FirmwareCodePath)) { AddLog("qemu", "ERROR: Firmware code not found: " + cfg.FirmwareCodePath); return; }
            if (!File.Exists(cfg.BootDiskPath)) { AddLog("qemu", "ERROR: Boot ESP disk not found: " + cfg.BootDiskPath); return; }
            if (!File.Exists(cfg.RootDiskPath)) { AddLog("qemu", "ERROR: Root disk not found: " + cfg.RootDiskPath); return; }

            string srcVars = IOPath.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            if (!File.Exists(cfg.FirmwareVarsPath) && File.Exists(srcVars)) File.Copy(srcVars, cfg.FirmwareVarsPath, false);

            bool vgpuActive = (cfg.EnableVgpu ?? true) && StartVgpuServer(cfg.VgpuDriver ?? "auto");
            string audioBackend = string.IsNullOrEmpty(cfg.AudioBackend) ? "dsound" : cfg.AudioBackend;
            string displayUi = cfg.DisplayMode.Contains("gtk") ? "gtk" : "sdl";
            string displayDev = "ramfb";
            if (cfg.DisplayMode.StartsWith("virtio-gpu"))
            {
                string[] wh = (cfg.Resolution ?? "1280x800").Split('x');
                displayDev = (wh.Length == 2) ? string.Format("virtio-gpu-pci,xres={0},yres={1}", wh[0], wh[1]) : "virtio-gpu-pci";
            }
            int sshPort = cfg.SshPort ?? 2222;
            string cpuModel = (cfg.Accelerator == "whpx" && UseCpuHost) ? "host" : "max";

            var args = new List<string>
            {
                "-accel", cfg.Accelerator,
                "-M", "virt,gic-version=3,highmem-ecam=off",
                "-cpu", cpuModel,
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
                && !string.Equals(IOPath.GetFullPath(cfg.DataDiskPath), IOPath.GetFullPath(cfg.RootDiskPath), StringComparison.OrdinalIgnoreCase))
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
                AddLog("qemu", "Started VM (PID " + _qemuProc.Id + ", cpu=" + cpuModel + ", vGPU=" + vgpuActive + ", driver=" + cfg.VgpuDriver + ", " + cfg.RamMB + "MB, " + cfg.CpuCores + " vCPU)");
            }
            catch (Exception ex) { StopVgpuServer(); AddLog("qemu", "Launch error: " + ex.Message); SetState(false, false); }
        }

        private void GracefulShutdown()
        {
            if (_qemuProc == null || _qemuProc.HasExited) return;
            string reply;
            if (SendQmpJson("{\"execute\":\"system_powerdown\"}", out reply))
                AddLog("qemu", "Sent graceful ACPI powerdown signal to macOS.");
            else
                AddLog("qemu", "Graceful powerdown failed (" + reply + "). Use Force Stop if needed.");
        }

        private void StopVm()
        {
            if (_qemuProc != null && !_qemuProc.HasExited) { try { _qemuProc.Kill(); } catch { } AddLog("qemu", "Force stopped VM."); }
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
                    _trayIcon.ShowBalloonTip(1800, "macOS 27 Paused", "CPU paused at ~0%. Double-click tray icon to resume instantly.", Forms.ToolTipIcon.Info);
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
            string dir = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-VM-Shots");
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string ppm = IOPath.Combine(dir, "macOS-" + stamp + ".ppm");
            string png = IOPath.Combine(dir, "macOS-" + stamp + ".png");
            string reply;
            if (!SendQmpJson("{\"execute\":\"screendump\",\"arguments\":{\"filename\":\"" + ppm.Replace("\\", "\\\\") + "\"}}", out reply))
            {
                AddLog("qemu", "Screenshot failed (is VM running?): " + reply);
                return;
            }
            try
            {
                byte[] data = File.ReadAllBytes(ppm);
                int idx = Array.IndexOf(data, (byte)'\n') + 1;
                while (idx < data.Length && data[idx] == '#') idx = Array.IndexOf(data, (byte)'\n', idx) + 1;
                int idx2 = Array.IndexOf(data, (byte)'\n', idx);
                string[] wh = Encoding.ASCII.GetString(data, idx, idx2 - idx).Trim().Split(' ');
                int w = int.Parse(wh[0]), h = int.Parse(wh[1]);
                int pixOff = Array.IndexOf(data, (byte)'\n', idx2 + 1) + 1;
                byte[] rgb = new byte[w * h * 3];
                Buffer.BlockCopy(data, pixOff, rgb, 0, Math.Min(rgb.Length, data.Length - pixOff));
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, rgb, w * 3);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var fs = new FileStream(png, FileMode.Create, FileAccess.Write)) enc.Save(fs);
                File.Delete(ppm);
                AddLog("qemu", "PNG screenshot saved: " + png);
                Process.Start("explorer.exe", "/select,\"" + png + "\"");
            }
            catch (Exception ex) { AddLog("qemu", "PNG encode error: " + ex.Message); }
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
                if (stdinData != null) { p.StandardInput.Write(stdinData); p.StandardInput.Close(); }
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
                    _lblAppStatus.Text = res != null
                        ? ("Launched " + appName + " inside macOS.")
                        : ("Could not reach macOS SSH for " + appName + " (run Guest Tools first).");
                    _lblAppStatus.Foreground = BrushFromHex(res != null ? "#16A34A" : "#D97706");
                    AddLog("share", res != null ? ("Launched macOS app: " + appName) : ("SSH unavailable for " + appName));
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
            string dir = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "macOS Apps");
            Directory.CreateDirectory(dir);
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                foreach (string app in new[] { "Safari", "Terminal", "Finder", "System Settings" })
                {
                    dynamic sc = shell.CreateShortcut(IOPath.Combine(dir, app + " (macOS).lnk"));
                    sc.TargetPath = exePath;
                    sc.Arguments = "--launch-app \"" + app + "\"";
                    sc.WorkingDirectory = IOPath.GetDirectoryName(exePath);
                    sc.Description = "Launch " + app + " inside Snapdragon macOS 27 VM";
                    sc.Save();
                }
                _lblAppStatus.Text = "Created 4 macOS app shortcuts in Desktop\\macOS Apps.";
                _lblAppStatus.Foreground = BrushFromHex("#16A34A");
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
                    if (_qemuProc == null || _qemuProc.HasExited || _isPaused) { _sshReachable = false; continue; }
                    bool enabled = false;
                    int port = 2222;
                    try { _win.Dispatcher.Invoke(() => { enabled = _chkSharedClipboard.IsChecked ?? false; port = ParsePort(_txtSshPort.Text, 2222); }); }
                    catch { continue; }
                    if (!enabled) continue;
                    _sshReachable = IsSshPortOpen(port);
                    if (!_sshReachable) continue;
                    try
                    {
                        string winText = "";
                        _win.Dispatcher.Invoke(() => { if (Clipboard.ContainsText()) winText = Clipboard.GetText(); });
                        string hash = winText.Length + ":" + winText.GetHashCode();
                        if (!string.IsNullOrEmpty(winText) && hash != _lastClipboardHash && RunSsh("pbcopy", winText, 3000) != null)
                        {
                            _lastClipboardHash = hash;
                            UpdateClipStatus("Synced to macOS", "#16A34A");
                        }
                    }
                    catch { }
                }
            }) { IsBackground = true };
            _clipThread.Start();
        }

        private void PushClipboardAsync(bool verbose)
        {
            string txt = Clipboard.ContainsText() ? Clipboard.GetText() : "";
            if (string.IsNullOrEmpty(txt)) { UpdateClipStatus("Windows clipboard is empty", "#64748B"); return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = RunSsh("pbcopy", txt, 4000) != null;
                if (ok) { _lastClipboardHash = txt.Length + ":" + txt.GetHashCode(); UpdateClipStatus("Pushed to macOS", "#16A34A"); }
                else if (verbose) UpdateClipStatus("SSH unavailable (run Guest Tools)", "#D97706");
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
                        UpdateClipStatus("Pulled " + res.Length + " chars from macOS", "#16A34A");
                    }));
                }
                else if (verbose) UpdateClipStatus("SSH unavailable (run Guest Tools)", "#D97706");
            });
        }

        private void TestSshAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string res = RunSsh("sw_vers -productVersion", null, 4000);
                UpdateClipStatus(res != null ? ("SSH Connected (macOS " + res.Trim() + ")") : "SSH unreachable (start VM & run Guest Tools)",
                                 res != null ? "#16A34A" : "#D97706");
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
            string qemuImg = IOPath.Combine(IOPath.GetDirectoryName(cfg.QemuPath) ?? "", "qemu-img.exe");
            if (!File.Exists(qemuImg)) { AddLog("sys", "ERROR: qemu-img.exe not found."); return; }
            string target = cfg.DataDiskPath;
            if (string.IsNullOrEmpty(target))
            {
                target = IOPath.Combine(_baseDir, "disk", string.Format("macos-{0}g.img", cfg.DataDiskSizeGB));
                _txtDataDisk.Text = target;
            }
            Directory.CreateDirectory(IOPath.GetDirectoryName(target));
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
                _lblBackupStatus.Text = p.ExitCode == 0 ? ("Created disk: " + target) : ("Error: " + se.Trim());
                AddLog("sys", p.ExitCode == 0 ? ("Created virtual disk: " + target + " " + so.Trim()) : ("qemu-img error: " + se.Trim()));
            }
            SaveConfig();
        }

        private void CreateCleanBackup()
        {
            if (_qemuProc != null && !_qemuProc.HasExited)
            {
                _lblBackupStatus.Text = "Stop the VM first before creating a clean backup.";
                return;
            }
            var cfg = ReadConfig();
            if (!File.Exists(cfg.RootDiskPath)) { _lblBackupStatus.Text = "Root disk not found."; return; }
            string dst = IOPath.Combine(_baseDir, "apfs-work", "os-full.clean.raw");
            _lblBackupStatus.Text = "Creating backup (this may take a minute)...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    File.Copy(cfg.RootDiskPath, dst, true);
                    _win.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lblBackupStatus.Text = "Clean backup saved: os-full.clean.raw";
                        AddLog("sys", "Clean backup saved to " + dst);
                    }));
                }
                catch (Exception ex)
                {
                    _win.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lblBackupStatus.Text = "Backup error: " + ex.Message;
                        AddLog("sys", "Backup error: " + ex.Message);
                    }));
                }
            });
        }

        private void ResetNvram()
        {
            if (MessageBox.Show("Reset UEFI NVRAM from clean template?", "Reset NVRAM", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            string src = IOPath.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            string dst = IOPath.Combine(_baseDir, "edk2-aarch64-vars-dual.fd");
            try { File.Copy(src, dst, true); _lblBackupStatus.Text = "NVRAM reset cleanly."; AddLog("sys", "NVRAM reset cleanly."); }
            catch (Exception ex) { AddLog("sys", "NVRAM reset error: " + ex.Message); }
        }

        private void WipeAndRunSetup()
        {
            var ans = MessageBox.Show(
                "Reset macOS VM back to the GUI Setup Assistant?\n\n" +
                "1. Resets UEFI NVRAM\n" +
                "2. Removes /var/db/.AppleSetupDone via SSH (when running), OR restores os-full.clean.raw if a clean backup exists\n\nContinue?",
                "Wipe & Run Setup Assistant", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes) return;
            if (_qemuProc != null && !_qemuProc.HasExited)
            {
                if (RunSsh("rm -f /var/db/.AppleSetupDone && sudo reboot", null, 5000) != null)
                {
                    _lblBackupStatus.Text = "Setup Assistant triggered — macOS is rebooting.";
                    AddLog("sys", "Removed /var/db/.AppleSetupDone and rebooted into Setup Assistant.");
                    return;
                }
                StopVm();
            }
            string srcVars = IOPath.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            string dstVars = IOPath.Combine(_baseDir, "edk2-aarch64-vars-dual.fd");
            try { if (File.Exists(srcVars)) File.Copy(srcVars, dstVars, true); } catch { }
            var cfg = ReadConfig();
            string cleanBackup = IOPath.Combine(_baseDir, "apfs-work", "os-full.clean.raw");
            if (File.Exists(cleanBackup) && File.Exists(cfg.RootDiskPath))
            {
                try { File.Copy(cleanBackup, cfg.RootDiskPath, true); _lblBackupStatus.Text = "Restored clean backup — ready for Setup Assistant."; }
                catch (Exception ex) { _lblBackupStatus.Text = "Restore error: " + ex.Message; }
            }
            else
            {
                _lblBackupStatus.Text = "NVRAM reset. To rerun Setup Assistant, create a clean backup or boot macOS with Guest Tools SSH enabled.";
            }
        }

        private void SetState(bool running, bool paused)
        {
            _btnStart.IsEnabled = !running;
            _btnStop.IsEnabled = running;
            _btnShutdown.IsEnabled = running && !paused;
            _btnPause.IsEnabled = running;
            _trayPauseItem.Enabled = running;
            if (!running)
            {
                _lblPauseText.Text = "Pause (0% CPU)";
                _icoPause.Data = Geometry.Parse(PausePathData);
                _lblStatusText.Text = "Stopped";
                _lblStatusText.Foreground = BrushFromHex("#B91C1C");
                _dotStatus.Fill = BrushFromHex("#EF4444");
                _badgeStatus.Background = BrushFromHex("#FEF2F2");
                _badgeStatus.BorderBrush = BrushFromHex("#FECACA");
                _trayIcon.Text = "macOS 27 Control Center (Stopped)";
            }
            else if (paused)
            {
                _lblPauseText.Text = "Resume (<1s)";
                _icoPause.Data = Geometry.Parse(PlayPathData);
                _lblStatusText.Text = "Paused (0% CPU)";
                _lblStatusText.Foreground = BrushFromHex("#B45309");
                _dotStatus.Fill = BrushFromHex("#F59E0B");
                _badgeStatus.Background = BrushFromHex("#FFFBEB");
                _badgeStatus.BorderBrush = BrushFromHex("#FDE68A");
                _trayIcon.Text = "macOS 27 Control Center (Paused)";
            }
            else
            {
                _lblPauseText.Text = "Pause (0% CPU)";
                _icoPause.Data = Geometry.Parse(PausePathData);
                _lblStatusText.Text = "Running";
                _lblStatusText.Foreground = BrushFromHex("#15803D");
                _dotStatus.Fill = BrushFromHex("#22C55E");
                _badgeStatus.Background = BrushFromHex("#F0FDF4");
                _badgeStatus.BorderBrush = BrushFromHex("#BBF7D0");
                _trayIcon.Text = "macOS 27 Control Center (Running)";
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

        private void AddLogSafe(string tag, string text) { _win.Dispatcher.BeginInvoke(new Action(() => AddLog(tag, text))); }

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
                if (dlg.ShowDialog() == Forms.DialogResult.OK) tb.Text = dlg.FileName;
        }

        private static void BrowseFolder(TextBox tb)
        {
            using (var dlg = new Forms.FolderBrowserDialog { SelectedPath = tb.Text })
                if (dlg.ShowDialog() == Forms.DialogResult.OK) tb.Text = dlg.SelectedPath;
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

        public void RenderSnapshot(string outPath, string pageName)
        {
            if (pageName == "hardware") SelectPage(_navHardware, _pageHardware);
            else if (pageName == "sharing") SelectPage(_navSharing, _pageSharing);
            else if (pageName == "apps") SelectPage(_navApps, _pageApps);
            else if (pageName == "storage") SelectPage(_navStorage, _pageStorage);
            else if (pageName == "console") SelectPage(_navConsole, _pageConsole);
            else SelectPage(_navOverview, _pageOverview);

            // Force layout & settle animations synchronously for crisp verification snapshot
            foreach (var p in new[] { _pageOverview, _pageApps, _pageSharing, _pageHardware, _pageStorage, _pageConsole })
            {
                p.BeginAnimation(UIElement.OpacityProperty, null);
                p.Opacity = 1.0;
                var tt = p.RenderTransform as TranslateTransform;
                if (tt != null) { tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0; }
            }
            _win.Width = 1080;
            _win.Height = 720;
            _win.UpdateLayout();
            var content = (FrameworkElement)_win.Content;
            content.Measure(new Size(1080, 720));
            content.Arrange(new Rect(0, 0, 1080, 720));
            content.UpdateLayout();
            var rtb = new RenderTargetBitmap(1080, 720, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(content);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write)) enc.Save(fs);
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--snapshot")
            {
                string outPng = args[1];
                string page = args.Length >= 3 ? args[2] : "overview";
                using (var ev = new EventWaitHandle(false, EventResetMode.AutoReset))
                {
                    var ctl = new MainController(ev);
                    if (args.Length >= 4 && args[3] == "guest-tools") ctl.GenerateGuestTools();
                    ctl.RenderSnapshot(outPng, page);
                    if (ctl._shareServer != null) ctl._shareServer.Dispose();
                    if (ctl._trayIcon != null) { ctl._trayIcon.Visible = false; ctl._trayIcon.Dispose(); }
                }
                return;
            }
            if (args.Length >= 2 && args[0] == "--launch-app")
            {
                string app = args[1];
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "ssh.exe",
                        Arguments = "-o BatchMode=yes -o ConnectTimeout=2 -o StrictHostKeyChecking=no -p 2222 macos@127.0.0.1 \"open -a '" + app.Replace("'", "'\\''") + "'\"",
                        UseShellExecute = false, CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi)) p.WaitForExit(5000);
                }
                catch { }
                return;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\SnapdragonMacOSVMManager_Single", out createdNew))
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SnapdragonMacOSVMManager_Show"))
            {
                if (!createdNew) { showEvent.Set(); return; }
                string crashLog = IOPath.Combine(ResolveBaseDir(), "manager-crash.log");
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
                        MessageBox.Show("Unexpected error (logged to manager-crash.log):\n\n" + e.Exception.Message, "macOS 27 Control Center", MessageBoxButton.OK, MessageBoxImage.Error);
                        e.Handled = true;
                    };
                    var ctl = new MainController(showEvent);
                    app.Run(ctl.Window);
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(crashLog, "[" + DateTime.Now.ToString("s") + "] FATAL: " + ex + Environment.NewLine); } catch { }
                    MessageBox.Show("Failed to start macOS 27 Control Center:\n\n" + ex.Message, "macOS 27 Control Center", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }
}
