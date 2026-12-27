// SPDX-License-Identifier: MIT
// Native ARM64 backend for macOS 27 Studio (QEMU WHPX + Adreno X1-85 vGPU + RFC 4918 WebDAV + Guest Agent).

using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MacOSVMManager;

public sealed class VmConfig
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
    public bool? StandbyOnClose { get; set; }
    public bool? SyncAppearance { get; set; }
    public int? SshPort { get; set; }
    public string SshUser { get; set; }
    public string Theme { get; set; }
    public string Resolution { get; set; }
}

public sealed class LogEntry
{
    [JsonPropertyName("time")] public string Time { get; set; } = "";
    [JsonPropertyName("tag")] public string Tag { get; set; } = "";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
}

public sealed class AgentState
{
    public DateTime LastSeenUtc = DateTime.MinValue;
    public string MacVersion = "";
    public string MacBuild = "";
    public string Resolution = "";
    public string FrontApp = "";
    public bool DarkMode;
    public List<string> Apps = new();
    public bool IsOnline => (DateTime.UtcNow - LastSeenUtc).TotalSeconds < 12;
}

public sealed class ClipPacket
{
    public int seq { get; set; }
    public string kind { get; set; } = "text";
    public string data { get; set; } = "";
}

public sealed class AgentCommand
{
    public string type { get; set; } = "";
    public string arg { get; set; } = "";
}

internal static class NativeHost
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public sealed class MEMORYSTATUSEX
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

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    public const int SW_HIDE = 0;
    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;

    public static int GetHostTotalRamMB()
    {
        var mem = new MEMORYSTATUSEX();
        if (GlobalMemoryStatusEx(mem) && mem.ullTotalPhys > 0)
            return (int)(mem.ullTotalPhys / (1024UL * 1024UL));
        return 16384;
    }

    public static void SetProcessWindowsVisible(int pid, bool show)
    {
        if (pid <= 0) return;
        var targets = new List<IntPtr>();
        EnumWindows((hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out uint wpid);
            if (wpid == (uint)pid)
            {
                var sb = new StringBuilder(128);
                GetWindowText(hWnd, sb, sb.Capacity);
                if (sb.Length > 0) targets.Add(hWnd);
            }
            return true;
        }, IntPtr.Zero);
        foreach (var h in targets)
        {
            try
            {
                if (show) { ShowWindow(h, SW_RESTORE); ShowWindow(h, SW_SHOW); SetForegroundWindow(h); }
                else { ShowWindow(h, SW_HIDE); }
            }
            catch { }
        }
    }

    public static void ApplyDwmChrome(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int corner = 2;
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            int isDark = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref isDark, sizeof(int));
        }
        catch { }
    }

    public static Icon CreateAppleBadgeIcon()
    {
        const int sz = 64;
        using var bmp = new Bitmap(sz, sz);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using (var bg = new GraphicsPath())
            {
                int r = 15;
                bg.AddArc(2, 2, r * 2, r * 2, 180, 90);
                bg.AddArc(sz - 2 - r * 2, 2, r * 2, r * 2, 270, 90);
                bg.AddArc(sz - 2 - r * 2, sz - 2 - r * 2, r * 2, r * 2, 0, 90);
                bg.AddArc(2, sz - 2 - r * 2, r * 2, r * 2, 90, 90);
                bg.CloseFigure();
                using var brush = new LinearGradientBrush(new Rectangle(0, 0, sz, sz),
                    Color.FromArgb(29, 99, 237), Color.FromArgb(18, 70, 196), 90f);
                g.FillPath(brush, bg);
            }
            // Crisp minimal Apple silhouette via GDI+ curves (clean-room vector)
            using var white = new SolidBrush(Color.White);
            g.FillEllipse(white, 17, 23, 18, 22);
            g.FillEllipse(white, 29, 23, 18, 22);
            g.FillRectangle(white, 25, 25, 14, 18);
            // Notch/bite
            using var bite = new SolidBrush(Color.FromArgb(24, 85, 217));
            g.FillEllipse(bite, 41, 26, 12, 13);
            // Bottom indent
            g.FillEllipse(bite, 28, 41, 8, 7);
            // Leaf
            g.TranslateTransform(35, 16);
            g.RotateTransform(-30);
            g.FillEllipse(white, -5, -3, 10, 5);
            g.ResetTransform();
        }
        IntPtr hIcon = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);
        return icon;
    }
}

public sealed class HttpBridgeServer : IDisposable
{
    private readonly string _rootDir;
    private int _port;
    private readonly Action<string, string> _log;
    private readonly Action<AgentState> _onAgentUpdate;
    private readonly Action<ClipPacket> _onGuestClip;
    private readonly Func<string, string, string, byte[], (string status, string contentType, byte[] body)> _apiHandler;
    private readonly byte[] _uiHtml;
    private readonly object _stateLock = new();
    private TcpListener _listener;
    private volatile bool _running;
    private int _clipSeq;
    private ClipPacket _hostClip;
    private readonly Queue<AgentCommand> _cmdQueue = new();

    public readonly AgentState Agent = new();
    public int Port => _port;

    public HttpBridgeServer(
        string rootDir,
        int preferredPort,
        Action<string, string> log,
        Action<AgentState> onAgentUpdate,
        Action<ClipPacket> onGuestClip,
        Func<string, string, string, byte[], (string, string, byte[])> apiHandler)
    {
        _rootDir = Path.GetFullPath(rootDir);
        _port = preferredPort > 0 && preferredPort < 65536 ? preferredPort : 8787;
        _log = log;
        _onAgentUpdate = onAgentUpdate;
        _onGuestClip = onGuestClip;
        _apiHandler = apiHandler;
        _uiHtml = LoadEmbeddedUi();
    }

    private static byte[] LoadEmbeddedUi()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream("MacOSVMManager.ui.index.html");
        if (s == null) return Encoding.UTF8.GetBytes("<html><body><h1>UI resource missing</h1></body></html>");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public int Start()
    {
        if (_running) return _port;
        Directory.CreateDirectory(_rootDir);
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
        }
        catch (SocketException)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _log("share", $"Preferred port busy; bound bridge to 127.0.0.1:{_port}");
        }
        _running = true;
        var t = new Thread(AcceptLoop) { IsBackground = true, Name = "HttpBridgeAccept" };
        t.Start();
        return _port;
    }

    public void Dispose()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
    }

    public int SetHostClipboard(string kind, string data)
    {
        lock (_stateLock)
        {
            _clipSeq++;
            _hostClip = new ClipPacket { seq = _clipSeq, kind = kind, data = data };
            return _clipSeq;
        }
    }

    public void EnqueueCommand(string type, string arg)
    {
        lock (_stateLock) { _cmdQueue.Enqueue(new AgentCommand { type = type, arg = arg ?? "" }); }
    }

    private void AcceptLoop()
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

    private string MapSafePath(string rel)
    {
        string clean = (rel ?? "").Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(Path.Combine(_rootDir, clean));
        if (!full.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase)) return null;
        return full;
    }

    private void HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                var ns = client.GetStream();
                if (!ReadRequest(ns, out string method, out string rawPath, out string query,
                        out Dictionary<string, string> headers, out byte[] body)) return;

                if (rawPath == "/ui" || rawPath == "/ui/")
                {
                    SendRaw(ns, "200 OK", "text/html; charset=utf-8", _uiHtml);
                    return;
                }
                if (rawPath.StartsWith("/api/", StringComparison.Ordinal))
                {
                    var (status, ct, payload) = _apiHandler(method, rawPath, query, body);
                    SendRaw(ns, status, ct, payload);
                    return;
                }
                if (rawPath.StartsWith("/agent/", StringComparison.Ordinal))
                {
                    HandleAgent(ns, method, rawPath, query, body);
                    return;
                }
                if (rawPath == "/dav" || rawPath.StartsWith("/dav/", StringComparison.Ordinal))
                {
                    HandleWebDav(ns, method, rawPath, headers, body);
                    return;
                }
                if (method == "POST" && rawPath.StartsWith("/upload/", StringComparison.Ordinal))
                {
                    string fname = Path.GetFileName(rawPath.Substring(8));
                    if (string.IsNullOrWhiteSpace(fname)) { SendText(ns, "400 Bad Request", "Missing filename"); return; }
                    string dst = MapSafePath(fname);
                    if (dst == null) { SendText(ns, "403 Forbidden", "Forbidden"); return; }
                    File.WriteAllBytes(dst, body);
                    _log("share", "Uploaded from macOS: " + fname);
                    SendText(ns, "200 OK", "OK");
                    return;
                }
                if (method == "GET" && (rawPath == "/" || rawPath == "/index.html"))
                {
                    SendListing(ns);
                    return;
                }
                if (method == "GET" || method == "HEAD")
                {
                    string fpath = MapSafePath(rawPath);
                    if (fpath == null || !File.Exists(fpath)) { SendText(ns, "404 Not Found", "Not found"); return; }
                    SendFile(ns, fpath, method == "HEAD", true);
                    return;
                }
                SendText(ns, "405 Method Not Allowed", "Method not allowed");
            }
            catch { }
        }
    }

    private void HandleAgent(NetworkStream ns, string method, string path, string query, byte[] body)
    {
        if (method == "POST" && path == "/agent/hello")
        {
            using var doc = JsonDocument.Parse(body.Length > 0 ? Encoding.UTF8.GetString(body) : "{}");
            var root = doc.RootElement;
            AgentState snap;
            lock (_stateLock)
            {
                Agent.LastSeenUtc = DateTime.UtcNow;
                if (root.TryGetProperty("ver", out var v)) Agent.MacVersion = v.ToString();
                if (root.TryGetProperty("build", out var b)) Agent.MacBuild = b.ToString();
                if (root.TryGetProperty("res", out var r)) Agent.Resolution = r.ToString();
                if (root.TryGetProperty("frontApp", out var f)) Agent.FrontApp = f.ToString();
                if (root.TryGetProperty("dark", out var dk)) Agent.DarkMode = dk.ValueKind == JsonValueKind.True;
                if (root.TryGetProperty("apps", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var list = new List<string>();
                    foreach (var item in arr.EnumerateArray()) list.Add(item.ToString());
                    Agent.Apps = list;
                }
                snap = new AgentState
                {
                    LastSeenUtc = Agent.LastSeenUtc,
                    MacVersion = Agent.MacVersion,
                    MacBuild = Agent.MacBuild,
                    Resolution = Agent.Resolution,
                    FrontApp = Agent.FrontApp,
                    DarkMode = Agent.DarkMode,
                    Apps = new List<string>(Agent.Apps)
                };
            }
            _onAgentUpdate?.Invoke(snap);
            SendJson(ns, "{\"ok\":true}");
            return;
        }
        if (method == "GET" && path == "/agent/poll")
        {
            var q = ParseQuery(query);
            int clipSince = q.TryGetValue("clipSince", out var cs) && int.TryParse(cs, out int csi) ? csi : 0;
            ClipPacket clipToSend = null;
            var cmds = new List<AgentCommand>();
            lock (_stateLock)
            {
                Agent.LastSeenUtc = DateTime.UtcNow;
                if (q.TryGetValue("front", out var fr)) Agent.FrontApp = fr;
                if (q.TryGetValue("res", out var rs) && !string.IsNullOrEmpty(rs)) Agent.Resolution = rs;
                if (q.TryGetValue("dark", out var dk)) Agent.DarkMode = dk == "1";
                if (_hostClip != null && _hostClip.seq > clipSince) clipToSend = _hostClip;
                while (_cmdQueue.Count > 0) cmds.Add(_cmdQueue.Dequeue());
            }
            SendJson(ns, JsonSerializer.Serialize(new { clip = clipToSend, cmds }));
            return;
        }
        if (method == "POST" && path == "/agent/clip")
        {
            var p = JsonSerializer.Deserialize<ClipPacket>(Encoding.UTF8.GetString(body));
            int seq;
            lock (_stateLock)
            {
                Agent.LastSeenUtc = DateTime.UtcNow;
                _clipSeq++;
                seq = _clipSeq;
                if (p != null) { p.seq = seq; _hostClip = p; }
            }
            if (p != null) _onGuestClip?.Invoke(p);
            SendJson(ns, "{\"seq\":" + seq + "}");
            return;
        }
        if (method == "POST" && path == "/agent/open-url")
        {
            using var doc = JsonDocument.Parse(body.Length > 0 ? Encoding.UTF8.GetString(body) : "{}");
            if (doc.RootElement.TryGetProperty("url", out var uEl))
            {
                string u = uEl.ToString();
                if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); _log("agent", "Opened URL from macOS: " + u); } catch { }
                }
            }
            SendJson(ns, "{\"ok\":true}");
            return;
        }
        SendText(ns, "404 Not Found", "Unknown agent endpoint");
    }

    private void HandleWebDav(NetworkStream ns, string method, string rawPath, Dictionary<string, string> headers, byte[] body)
    {
        string rel = rawPath.Length <= 4 ? "" : rawPath.Substring(4);
        string local = MapSafePath(rel);
        if (local == null) { SendText(ns, "403 Forbidden", "Forbidden"); return; }

        if (method == "OPTIONS")
        {
            string hdr = "HTTP/1.1 200 OK\r\nDAV: 1,2\r\nMS-Author-Via: DAV\r\nAllow: OPTIONS, GET, HEAD, PUT, DELETE, MKCOL, MOVE, COPY, PROPFIND, PROPPATCH, LOCK, UNLOCK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hb, 0, hb.Length);
            return;
        }
        if (method == "PROPFIND")
        {
            bool existsDir = Directory.Exists(local);
            bool existsFile = File.Exists(local);
            if (!existsDir && !existsFile) { SendText(ns, "404 Not Found", "Not found"); return; }
            string depth = headers.TryGetValue("depth", out var dp) ? dp.Trim() : "1";
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\">");
            AppendDavProp(sb, local, rawPath.StartsWith("/dav") ? rawPath : "/dav");
            if (existsDir && depth != "0")
            {
                string baseHref = rawPath.EndsWith("/") ? rawPath : (rawPath + "/");
                try
                {
                    foreach (var subDir in Directory.GetDirectories(local))
                    {
                        string nm = Path.GetFileName(subDir);
                        if (nm.StartsWith("._") || nm == ".DS_Store") continue;
                        AppendDavProp(sb, subDir, baseHref + Uri.EscapeDataString(nm) + "/");
                    }
                    foreach (var subFile in Directory.GetFiles(local))
                    {
                        string nm = Path.GetFileName(subFile);
                        AppendDavProp(sb, subFile, baseHref + Uri.EscapeDataString(nm));
                    }
                }
                catch { }
            }
            sb.Append("</D:multistatus>");
            byte[] xml = Encoding.UTF8.GetBytes(sb.ToString());
            string hdr = "HTTP/1.1 207 Multi-Status\r\nContent-Type: application/xml; charset=utf-8\r\nDAV: 1,2\r\nContent-Length: " + xml.Length + "\r\nConnection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hb, 0, hb.Length);
            ns.Write(xml, 0, xml.Length);
            return;
        }
        if (method == "GET" || method == "HEAD")
        {
            if (Directory.Exists(local)) { SendText(ns, "200 OK", "WebDAV folder"); return; }
            if (!File.Exists(local)) { SendText(ns, "404 Not Found", "Not found"); return; }
            SendFile(ns, local, method == "HEAD", false);
            return;
        }
        if (method == "PUT")
        {
            string parent = Path.GetDirectoryName(local);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            bool existed = File.Exists(local);
            File.WriteAllBytes(local, body);
            SendRaw(ns, existed ? "204 No Content" : "201 Created", "", null);
            return;
        }
        if (method == "MKCOL")
        {
            if (Directory.Exists(local) || File.Exists(local)) { SendRaw(ns, "405 Method Not Allowed", "", null); return; }
            Directory.CreateDirectory(local);
            SendRaw(ns, "201 Created", "", null);
            return;
        }
        if (method == "DELETE")
        {
            if (Directory.Exists(local)) { Directory.Delete(local, true); SendRaw(ns, "204 No Content", "", null); return; }
            if (File.Exists(local)) { File.Delete(local); SendRaw(ns, "204 No Content", "", null); return; }
            SendText(ns, "404 Not Found", "Not found");
            return;
        }
        if (method == "MOVE" || method == "COPY")
        {
            if (!headers.TryGetValue("destination", out var destHdr) || string.IsNullOrEmpty(destHdr)) { SendRaw(ns, "400 Bad Request", "", null); return; }
            string destPath;
            try { destPath = Uri.UnescapeDataString(new Uri(destHdr).AbsolutePath); }
            catch { destPath = Uri.UnescapeDataString(destHdr); }
            if (!destPath.StartsWith("/dav", StringComparison.Ordinal)) { SendRaw(ns, "403 Forbidden", "", null); return; }
            string dstLocal = MapSafePath(destPath.Length <= 4 ? "" : destPath.Substring(4));
            if (dstLocal == null) { SendRaw(ns, "403 Forbidden", "", null); return; }
            bool existed = File.Exists(dstLocal) || Directory.Exists(dstLocal);
            if (existed) { if (Directory.Exists(dstLocal)) Directory.Delete(dstLocal, true); else File.Delete(dstLocal); }
            if (Directory.Exists(local)) { if (method == "MOVE") Directory.Move(local, dstLocal); else CopyDir(local, dstLocal); }
            else if (File.Exists(local)) { if (method == "MOVE") File.Move(local, dstLocal); else File.Copy(local, dstLocal, true); }
            else { SendRaw(ns, "404 Not Found", "", null); return; }
            SendRaw(ns, existed ? "204 No Content" : "201 Created", "", null);
            return;
        }
        if (method == "LOCK")
        {
            string token = "opaquelocktoken:" + Guid.NewGuid().ToString("D");
            string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:prop xmlns:D=\"DAV:\"><D:lockdiscovery><D:activelock><D:locktype><D:write/></D:locktype><D:lockscope><D:exclusive/></D:lockscope><D:depth>0</D:depth><D:timeout>Second-3600</D:timeout><D:locktoken><D:href>" + token + "</D:href></D:locktoken></D:activelock></D:lockdiscovery></D:prop>";
            byte[] xb = Encoding.UTF8.GetBytes(xml);
            string hdr = "HTTP/1.1 200 OK\r\nContent-Type: application/xml; charset=utf-8\r\nLock-Token: <" + token + ">\r\nContent-Length: " + xb.Length + "\r\nConnection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hb, 0, hb.Length); ns.Write(xb, 0, xb.Length);
            return;
        }
        if (method == "UNLOCK") { SendRaw(ns, "204 No Content", "", null); return; }
        if (method == "PROPPATCH")
        {
            string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\"><D:response><D:href>" + WebUtility.HtmlEncode(rawPath) + "</D:href><D:propstat><D:prop/><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response></D:multistatus>";
            byte[] xb = Encoding.UTF8.GetBytes(xml);
            string hdr = "HTTP/1.1 207 Multi-Status\r\nContent-Type: application/xml; charset=utf-8\r\nContent-Length: " + xb.Length + "\r\nConnection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hb, 0, hb.Length); ns.Write(xb, 0, xb.Length);
            return;
        }
        SendRaw(ns, "405 Method Not Allowed", "", null);
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    private static void AppendDavProp(StringBuilder sb, string local, string href)
    {
        bool isDir = Directory.Exists(local);
        long len = isDir ? 0 : new FileInfo(local).Length;
        DateTime mtime = isDir ? Directory.GetLastWriteTimeUtc(local) : File.GetLastWriteTimeUtc(local);
        string display = Path.GetFileName(local.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrEmpty(display)) display = "Windows Shared";
        string safeHref = (isDir && !href.EndsWith("/")) ? (href + "/") : href;
        string etag = "\"" + len.ToString("x", CultureInfo.InvariantCulture) + "-" + mtime.Ticks.ToString("x", CultureInfo.InvariantCulture) + "\"";
        sb.Append("<D:response><D:href>").Append(WebUtility.HtmlEncode(safeHref)).Append("</D:href><D:propstat><D:prop>")
          .Append("<D:displayname>").Append(WebUtility.HtmlEncode(display)).Append("</D:displayname>")
          .Append("<D:getlastmodified>").Append(mtime.ToString("R", CultureInfo.InvariantCulture)).Append("</D:getlastmodified>")
          .Append("<D:creationdate>").Append(mtime.ToString("o", CultureInfo.InvariantCulture)).Append("</D:creationdate>")
          .Append("<D:getetag>").Append(etag).Append("</D:getetag>");
        if (isDir)
        {
            long avail = 50L * 1024 * 1024 * 1024, used = 0;
            try
            {
                var di = new DriveInfo(Path.GetPathRoot(local));
                if (di.IsReady) { avail = di.AvailableFreeSpace; used = Math.Max(0, di.TotalSize - di.AvailableFreeSpace); }
            }
            catch { }
            sb.Append("<D:resourcetype><D:collection/></D:resourcetype>")
              .Append("<D:quota-available-bytes>").Append(avail).Append("</D:quota-available-bytes>")
              .Append("<D:quota-used-bytes>").Append(used).Append("</D:quota-used-bytes>");
        }
        else sb.Append("<D:resourcetype/><D:getcontentlength>").Append(len).Append("</D:getcontentlength><D:getcontenttype>application/octet-stream</D:getcontenttype>");
        sb.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    private static bool ReadRequest(NetworkStream ns, out string method, out string rawPath,
        out string query, out Dictionary<string, string> headers, out byte[] body)
    {
        method = rawPath = query = "";
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        body = Array.Empty<byte>();
        byte[] hdrRaw = null;
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int split = -1;
        while (ms.Length < 65536)
        {
            int r = ns.Read(buf, 0, buf.Length);
            if (r <= 0) break;
            ms.Write(buf, 0, r);
            byte[] arr = ms.ToArray();
            split = FindHeaderEnd(arr);
            if (split >= 0) { hdrRaw = arr; break; }
        }
        if (split < 0 || hdrRaw == null) return false;
        string headStr = Encoding.ASCII.GetString(hdrRaw, 0, split);
        var lines = headStr.Split(new[] { "\r\n" }, StringSplitOptions.None);
        if (lines.Length == 0) return false;
        var p = lines[0].Split(' ');
        if (p.Length < 2) return false;
        method = p[0].ToUpperInvariant();
        string target = p[1];
        int qi = target.IndexOf('?');
        rawPath = Uri.UnescapeDataString(qi >= 0 ? target.Substring(0, qi) : target);
        query = qi >= 0 ? target.Substring(qi + 1) : "";
        for (int i = 1; i < lines.Length; i++)
        {
            int ci = lines[i].IndexOf(':');
            if (ci > 0) headers[lines[i].Substring(0, ci).Trim()] = lines[i].Substring(ci + 1).Trim();
        }
        if (headers.TryGetValue("expect", out var exp) && exp.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            ns.Write(cont, 0, cont.Length);
            ns.Flush();
        }
        int off = split + 4;
        if (headers.TryGetValue("transfer-encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = ReadChunkedBody(ns, hdrRaw, off, 64 * 1024 * 1024);
            return body != null;
        }
        long contentLen = 0;
        if (headers.TryGetValue("Content-Length", out var clStr)) long.TryParse(clStr, out contentLen);
        if (contentLen > 64L * 1024 * 1024) return false;
        if (contentLen > 0)
        {
            body = new byte[contentLen];
            int already = Math.Min((int)contentLen, Math.Max(0, hdrRaw.Length - off));
            if (already > 0) Buffer.BlockCopy(hdrRaw, off, body, 0, already);
            int pos = already;
            while (pos < contentLen)
            {
                int r = ns.Read(body, pos, (int)contentLen - pos);
                if (r <= 0) break;
                pos += r;
            }
        }
        return true;
    }

    private static byte[] ReadChunkedBody(NetworkStream ns, byte[] hdrRaw, int off, int maxBytes)
    {
        int avail = Math.Max(0, hdrRaw.Length - off);
        byte[] pbuf = new byte[avail];
        if (avail > 0) Buffer.BlockCopy(hdrRaw, off, pbuf, 0, avail);
        int pos = 0;
        using var outMs = new MemoryStream();
        var readTmp = new byte[8192];
        while (true)
        {
            int crlf = -1;
            while (true)
            {
                for (int i = pos; i <= pbuf.Length - 2; i++)
                    if (pbuf[i] == 13 && pbuf[i + 1] == 10) { crlf = i; break; }
                if (crlf >= 0) break;
                int r = ns.Read(readTmp, 0, readTmp.Length);
                if (r <= 0) return outMs.ToArray();
                var next = new byte[pbuf.Length - pos + r];
                Buffer.BlockCopy(pbuf, pos, next, 0, pbuf.Length - pos);
                Buffer.BlockCopy(readTmp, 0, next, pbuf.Length - pos, r);
                pbuf = next; pos = 0;
            }
            string sizeLine = Encoding.ASCII.GetString(pbuf, pos, crlf - pos).Trim();
            int semi = sizeLine.IndexOf(';');
            if (semi >= 0) sizeLine = sizeLine.Substring(0, semi).Trim();
            if (!int.TryParse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize) || chunkSize < 0)
                return null;
            pos = crlf + 2;
            if (chunkSize == 0) return outMs.ToArray();
            if (outMs.Length + chunkSize > maxBytes) return null;
            int need = chunkSize + 2;
            while (pbuf.Length - pos < need)
            {
                int r = ns.Read(readTmp, 0, readTmp.Length);
                if (r <= 0) return null;
                var next = new byte[pbuf.Length - pos + r];
                Buffer.BlockCopy(pbuf, pos, next, 0, pbuf.Length - pos);
                Buffer.BlockCopy(readTmp, 0, next, pbuf.Length - pos, r);
                pbuf = next; pos = 0;
            }
            outMs.Write(pbuf, pos, chunkSize);
            pos += need;
        }
    }

    private static int FindHeaderEnd(byte[] b)
    {
        for (int i = 0; i <= b.Length - 4; i++)
            if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
        return -1;
    }

    private static Dictionary<string, string> ParseQuery(string q)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(q)) return d;
        foreach (var part in q.Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq > 0) d[Uri.UnescapeDataString(part.Substring(0, eq))] = Uri.UnescapeDataString(part.Substring(eq + 1));
        }
        return d;
    }

    private static void SendFile(NetworkStream ns, string fpath, bool headOnly, bool attachment)
    {
        var fi = new FileInfo(fpath);
        string disp = attachment ? ("Content-Disposition: attachment; filename=\"" + Path.GetFileName(fpath).Replace("\"", "") + "\"\r\n") : "";
        string hdr = "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n" + disp +
                     "Content-Length: " + fi.Length + "\r\nLast-Modified: " + fi.LastWriteTimeUtc.ToString("R", CultureInfo.InvariantCulture) +
                     "\r\nConnection: close\r\n\r\n";
        byte[] hb = Encoding.ASCII.GetBytes(hdr);
        ns.Write(hb, 0, hb.Length);
        if (!headOnly) using (var fs = new FileStream(fpath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) fs.CopyTo(ns);
    }

    private void SendListing(NetworkStream ns)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>macOS Shared Folder</title>");
        sb.Append("<style>body{font-family:-apple-system,BlinkMacSystemFont,sans-serif;background:#f4f6fa;color:#0f172a;max-width:780px;margin:38px auto;padding:0 20px}");
        sb.Append(".card{background:#fff;border-radius:14px;padding:24px;box-shadow:0 4px 16px rgba(15,23,42,.06)}h1{font-size:20px;margin:0 0 4px}p.sub{color:#64748b;font-size:13px;margin:0 0 18px}");
        sb.Append(".btn{background:#1d63ed;color:#fff;border:none;border-radius:8px;padding:7px 14px;cursor:pointer;font-size:13px;font-weight:500}");
        sb.Append("table{width:100%;border-collapse:collapse;margin-top:16px}th,td{padding:10px 8px;text-align:left;border-bottom:1px solid #f1f5f9;font-size:13px}a{color:#1d63ed;text-decoration:none}</style></head><body><div class='card'>");
        sb.Append("<h1>Windows Shared Folder</h1><p class='sub'>Finder WebDAV endpoint: <code>http://10.0.2.2:").Append(_port).Append("/dav</code></p>");
        sb.Append("<input type='file' id='f' multiple> <button class='btn' onclick='up()'>Upload to Windows</button> <span id='st' style='margin-left:10px;color:#64748b;font-size:12.5px'></span>");
        sb.Append("<table><tr><th>Name</th><th>Size</th><th>Modified</th></tr>");
        if (Directory.Exists(_rootDir))
        {
            var files = new DirectoryInfo(_rootDir).GetFiles();
            Array.Sort(files, (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var fi in files)
                sb.Append("<tr><td><a href='/").Append(Uri.EscapeDataString(fi.Name)).Append("'>").Append(WebUtility.HtmlEncode(fi.Name))
                  .Append("</a></td><td>").Append(FormatSize(fi.Length)).Append("</td><td>").Append(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")).Append("</td></tr>");
        }
        sb.Append("</table></div><script>async function up(){const fs=document.getElementById('f').files;const st=document.getElementById('st');for(const f of fs){st.textContent='Uploading '+f.name;await fetch('/upload/'+encodeURIComponent(f.name),{method:'POST',body:f});}st.textContent='Done!';setTimeout(()=>location.reload(),300);}</script></body></html>");
        SendRaw(ns, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static void SendJson(NetworkStream ns, string json) => SendRaw(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
    private static void SendText(NetworkStream ns, string status, string text) => SendRaw(ns, status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));
    private static void SendRaw(NetworkStream ns, string status, string contentType, byte[] body)
    {
        int len = body?.Length ?? 0;
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append("\r\n");
        if (!string.IsNullOrEmpty(contentType)) sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\nContent-Length: ").Append(len).Append("\r\nConnection: close\r\n\r\n");
        byte[] hb = Encoding.ASCII.GetBytes(sb.ToString());
        ns.Write(hb, 0, hb.Length);
        if (len > 0) ns.Write(body, 0, len);
    }

    private static string FormatSize(long b)
    {
        if (b < 1024) return b + " B";
        if (b < 1024 * 1024) return (b / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        if (b < 1024L * 1024 * 1024) return (b / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        return (b / (1024.0 * 1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
    }
}

public sealed class VmController : IDisposable
{
    private const int QmpPort = 4444;
    private const int VgpuMuxPort = 7001;
    private const int VerifiedMaxRamMB = 6144;
    private const int HistoryLen = 30;

    private readonly string _baseDir;
    private readonly string _configPath;
    private readonly int _hostCores;
    private readonly int _hostRamMB;
    private readonly object _logLock = new();
    private readonly object _qmpLock = new();
    private readonly object _histLock = new();
    private readonly List<LogEntry> _logs = new();
    private readonly List<double> _cpuHistory = new(Enumerable.Repeat(0.0, HistoryLen));
    private readonly List<double> _ramHistory = new(Enumerable.Repeat(0.0, HistoryLen));

    private VmConfig _cfg;
    private Process _qemuProc;
    private Process _vgpuProc;
    private HttpBridgeServer _server;
    private volatile bool _isPaused;
    private volatile bool _qemuRevealed;
    private volatile bool _forceShowQemu;
    private volatile bool _stopBackground;
    private volatile bool _previewBusy;
    private volatile int _bootStage; // 0=idle, 1=uefi/kernel, 2=vgpu, 3=ready
    private DateTime _bootStartUtc = DateTime.MinValue;
    private TimeSpan _lastQemuCpu = TimeSpan.Zero;
    private DateTime _lastCpuSample = DateTime.UtcNow;
    private double _lastCpuPct;
    private long _lastRamUsedMB;
    private int _tickCount;
    private byte[] _lastPreviewPng;
    private string _clipStatus = "Ready";
    private string _statusNotice = "";
    private string _lastHostClipSig = "";
    private List<string> _installedApps = new() { "Finder", "Safari", "Terminal", "System Settings", "Activity Monitor", "TextEdit", "Notes", "Preview", "Calculator", "Calendar", "Mail", "Photos" };
    private System.Threading.Timer _sampleTimer;
    private Thread _hideThread;
    private Thread _clipThread;

    public event Action<string> StateChanged;
    public event Action RequestShowHostWindow;
    public event Action RequestHideHostWindow;

    public int BridgePort => _server?.Port ?? 8787;
    public string BaseDir => _baseDir;
    public VmConfig Config => _cfg;
    public bool IsRunning => _qemuProc != null && !_qemuProc.HasExited;
    public int QemuPid => IsRunning ? _qemuProc.Id : 0;
    public bool IsPaused => _isPaused;
    public bool IsRevealed => _qemuRevealed || _forceShowQemu;
    public bool StandbyOnClose => _cfg.StandbyOnClose ?? true;
    public bool IsDark => string.Equals(_cfg.Theme, "dark", StringComparison.OrdinalIgnoreCase);

    public VmController(string baseDir)
    {
        _baseDir = baseDir;
        _configPath = Path.Combine(_baseDir, "vm-launcher-config.json");
        _hostCores = Math.Max(1, Environment.ProcessorCount);
        _hostRamMB = NativeHost.GetHostTotalRamMB();
        _cfg = LoadConfig();
        StartBridge();
        AddLog("sys", $"macOS 27 Studio ready ({_hostCores} host cores, {_hostRamMB} MB RAM).");
        _sampleTimer = new System.Threading.Timer(_ => SampleTick(), null, 1000, 1000);
        _clipThread = new Thread(ClipboardLoop) { IsBackground = true, Name = "ClipSync" };
        _clipThread.Start();
    }

    public static string ResolveBaseDir()
    {
        string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(exeDir, "qemu", "qemu-system-aarch64.exe"))) return exeDir;
        string link = Path.Combine(exeDir, "vm-base.txt");
        if (File.Exists(link))
        {
            string linked = File.ReadAllText(link).Trim();
            if (Directory.Exists(linked)) return linked;
        }
        return exeDir;
    }

    private VmConfig DefaultConfig()
    {
        string defShare = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-Shared");
        return new VmConfig
        {
            VmName = "macOS 27 (Vivobook S15)",
            RamMB = 6144,
            CpuCores = Math.Min(8, Math.Max(4, _hostCores - 4)),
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
            SharedFolderPath = defShare,
            SharedFolderPort = 8787,
            SharedClipboardEnabled = true,
            StandbyOnClose = true,
            SyncAppearance = false,
            SshPort = 2222,
            SshUser = "macos",
            Theme = "light",
            Resolution = "1280x800"
        };
    }

    private VmConfig LoadConfig()
    {
        var cfg = DefaultConfig();
        if (File.Exists(_configPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<VmConfig>(File.ReadAllText(_configPath));
                if (loaded != null) cfg = loaded;
            }
            catch { }
        }
        cfg.RamMB = Math.Max(2048, Math.Min(VerifiedMaxRamMB, cfg.RamMB > 0 ? cfg.RamMB : 6144));
        cfg.CpuCores = Math.Max(1, Math.Min(8, cfg.CpuCores > 0 ? cfg.CpuCores : 8));
        if (string.IsNullOrEmpty(cfg.Resolution)) cfg.Resolution = "1280x800";
        if (string.IsNullOrEmpty(cfg.SharedFolderPath))
            cfg.SharedFolderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-Shared");
        cfg.SharedFolderEnabled ??= true;
        cfg.SharedClipboardEnabled ??= true;
        cfg.StandbyOnClose ??= true;
        cfg.EnableVgpu ??= true;
        cfg.SharedFolderPort ??= 8787;
        cfg.SshPort ??= 2222;
        if (string.IsNullOrEmpty(cfg.SshUser)) cfg.SshUser = "macos";
        if (string.IsNullOrEmpty(cfg.VgpuDriver)) cfg.VgpuDriver = "auto";
        if (string.IsNullOrEmpty(cfg.AudioBackend)) cfg.AudioBackend = "dsound";
        if (string.IsNullOrEmpty(cfg.Accelerator)) cfg.Accelerator = "whpx";
        if (string.IsNullOrEmpty(cfg.DisplayMode)) cfg.DisplayMode = "ramfb (sdl)";
        if (string.IsNullOrEmpty(cfg.Theme)) cfg.Theme = "light";
        return cfg;
    }

    public void SaveConfig(VmConfig incoming = null)
    {
        if (incoming != null) _cfg = incoming;
        _cfg.RamMB = Math.Max(2048, Math.Min(VerifiedMaxRamMB, _cfg.RamMB));
        _cfg.CpuCores = Math.Max(1, Math.Min(8, _cfg.CpuCores));
        _cfg.FirmwareCodePath = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-code.fd");
        _cfg.FirmwareVarsPath = Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd");
        File.WriteAllText(_configPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true }));
        StateChanged?.Invoke("config");
    }

    private void StartBridge()
    {
        _server?.Dispose();
        string shareDir = _cfg.SharedFolderPath;
        Directory.CreateDirectory(shareDir);
        _server = new HttpBridgeServer(shareDir, _cfg.SharedFolderPort ?? 8787, AddLog, OnAgentHello, OnGuestClip, HandleApi);
        _server.Start();
    }

    private (string, string, byte[]) HandleApi(string method, string path, string query, byte[] body)
    {
        try
        {
            if (method == "GET" && path == "/api/status")
                return ("200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(BuildStatusJson()));

            if (method == "GET" && path == "/api/preview.png")
            {
                var png = _lastPreviewPng;
                if (png == null || png.Length == 0 || !IsRunning || _isPaused)
                    return ("204 No Content", "", Array.Empty<byte>());
                return ("200 OK", "image/png", png);
            }

            if (method == "GET" && path == "/api/logs")
            {
                string filter = "all";
                if (!string.IsNullOrEmpty(query) && query.StartsWith("filter=", StringComparison.OrdinalIgnoreCase))
                    filter = Uri.UnescapeDataString(query.Substring(7)).ToLowerInvariant();
                List<LogEntry> snap;
                lock (_logLock)
                {
                    snap = filter == "all"
                        ? _logs.ToList()
                        : _logs.Where(l => string.Equals(l.Tag, filter, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                return ("200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snap)));
            }

            if (method == "POST" && path == "/api/config")
            {
                var next = JsonSerializer.Deserialize<VmConfig>(Encoding.UTF8.GetString(body));
                if (next != null) SaveConfig(next);
                return ("200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"));
            }

            if (method == "POST" && path == "/api/action")
            {
                using var doc = JsonDocument.Parse(body.Length > 0 ? Encoding.UTF8.GetString(body) : "{}");
                var root = doc.RootElement;
                string action = root.TryGetProperty("action", out var a) ? a.ToString() : "";
                string arg = root.TryGetProperty("arg", out var g) ? g.ToString() : "";
                string msg = ExecuteAction(action, arg);
                return ("200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = true, message = msg })));
            }

            return ("404 Not Found", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"not found\"}"));
        }
        catch (Exception ex)
        {
            return ("500 Internal Server Error", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = false, error = ex.Message })));
        }
    }

    private string ExecuteAction(string action, string arg)
    {
        switch (action)
        {
            case "start": StartVm(); return "Starting macOS 27 (hidden until ready)...";
            case "suspend": SuspendToStandby(); return "Instant Standby active.";
            case "resume": ResumeFromStandby(); return "Resumed from Standby.";
            case "shutdown": GracefulShutdown(); return "Sent ACPI powerdown.";
            case "stop": StopVm(); return "VM stopped.";
            case "peek_display":
                _forceShowQemu = true;
                RevealQemuWindow();
                return "Showing raw QEMU display.";
            case "hide_display":
                _forceShowQemu = false;
                if (IsRunning && !_qemuRevealed) NativeHost.SetProcessWindowsVisible(_qemuProc.Id, false);
                return "Display hidden until ready.";
            case "max_out":
                _cfg.CpuCores = Math.Min(8, Math.Max(1, _hostCores - 2));
                _cfg.RamMB = Math.Min(VerifiedMaxRamMB, Math.Max(4096, ((_hostRamMB / 2) / 512) * 512));
                _cfg.EnableVgpu = true; _cfg.VgpuDriver = "auto"; _cfg.Accelerator = "whpx";
                _cfg.Resolution = "1280x800"; _cfg.StandbyOnClose = true; _cfg.SharedFolderEnabled = true; _cfg.SharedClipboardEnabled = true;
                SaveConfig();
                _statusNotice = $"Maxed out: {_cfg.CpuCores} vCPU · {_cfg.RamMB / 1024.0:0.0} GB RAM · 1280×800";
                AddLog("sys", _statusNotice);
                return _statusNotice;
            case "balanced":
                _cfg.CpuCores = Math.Min(6, Math.Max(2, _hostCores / 2));
                _cfg.RamMB = 4096; _cfg.Resolution = "1280x800";
                SaveConfig();
                _statusNotice = $"Balanced: {_cfg.CpuCores} vCPU · 4.0 GB RAM · 1280×800";
                return _statusNotice;
            case "battery":
                _cfg.CpuCores = 4; _cfg.RamMB = 4096; _cfg.Resolution = "1024x768";
                SaveConfig();
                _statusNotice = "Battery Saver: 4 vCPU · 4.0 GB RAM · 1024×768";
                return _statusNotice;
            case "screenshot": return TakeScreenshot();
            case "launch_app": LaunchMacApp(arg); return "Launching " + arg;
            case "open_url": OpenUrlInMac(arg); return "Opened URL in Safari.";
            case "key_shortcut":
                if (arg == "spotlight") SendQmpKeys(new[] { "meta_l", "spc" }, "Spotlight");
                else if (arg == "switcher") SendQmpKeys(new[] { "meta_l", "tab" }, "App Switcher");
                else if (arg == "fullscreen") SendQmpKeys(new[] { "ctrl", "meta_l", "f" }, "Fullscreen");
                return "Sent shortcut " + arg;
            case "sync_theme":
                _server?.EnqueueCommand("set_dark", IsDark ? "1" : "0");
                return "Queued appearance sync.";
            case "set_theme":
                _cfg.Theme = arg == "dark" ? "dark" : "light";
                SaveConfig();
                if (_cfg.SyncAppearance == true) _server?.EnqueueCommand("set_dark", IsDark ? "1" : "0");
                return "Theme updated.";
            case "pin_apps": return PinAppsToDesktopAndStartMenu();
            case "open_ssh": OpenSshShell(); return "Opened SSH terminal.";
            case "generate_guest_tools": return GenerateGuestTools();
            case "open_share_folder":
                Directory.CreateDirectory(_cfg.SharedFolderPath);
                Process.Start(new ProcessStartInfo("explorer.exe", _cfg.SharedFolderPath) { UseShellExecute = true });
                return "Opened Shared Folder.";
            case "remount_share":
                _server?.EnqueueCommand("remount_share", "");
                return "Queued Finder WebDAV remount.";
            case "clip_push": PushClipboardManual(); return _clipStatus;
            case "clip_pull": PullClipboardManual(); return _clipStatus;
            case "test_ssh": TestSshAsync(); return "Testing SSH...";
            case "create_disk": return CreateDataDisk();
            case "create_backup": return CreateCleanBackup();
            case "reset_nvram": return ResetNvram();
            case "wipe_setup": return WipeAndRunSetup();
            case "open_vm_folder":
                Process.Start(new ProcessStartInfo("explorer.exe", _baseDir) { UseShellExecute = true });
                return "Opened VM folder.";
            case "clear_logs":
                lock (_logLock) _logs.Clear();
                return "Logs cleared.";
            case "upload_drop":
                if (!string.IsNullOrEmpty(arg) && File.Exists(arg))
                {
                    Directory.CreateDirectory(_cfg.SharedFolderPath);
                    string fn = Path.GetFileName(arg);
                    File.Copy(arg, Path.Combine(_cfg.SharedFolderPath, fn), true);
                    _server?.EnqueueCommand("reveal_shared", fn);
                    AddLog("share", "Shared file ready in Finder ~/WindowsShared: " + fn);
                    return "Shared " + fn;
                }
                return "File not found.";
            default:
                return "Unknown action: " + action;
        }
    }

    private (int pct, string label) ComputeBootProgress()
    {
        if (!IsRunning) return (0, "Stopped");
        if (_bootStage >= 3 || _qemuRevealed) return (100, "macOS Ready");
        double el = Math.Max(0, (DateTime.UtcNow - _bootStartUtc).TotalSeconds);
        if (el < 12) return ((int)Math.Min(20, 4 + el * 1.4), "Starting UEFI firmware & HD ramfb...");
        if (_bootStage < 2) return ((int)Math.Min(48, 20 + (el - 12) * 1.4), "Booting XNU 12377 kernel...");
        if (el < 120) return ((int)Math.Min(82, 48 + (el - 30) * 0.38), "Initializing Adreno X1-85 vGPU & WindowServer...");
        return ((int)Math.Min(96, 82 + (el - 120) * 0.12), "Preparing macOS Setup Assistant & Desktop...");
    }

    private string BuildStatusJson()
    {
        bool running = IsRunning;
        bool paused = running && _isPaused;
        bool booting = running && !paused && !_qemuRevealed && !_forceShowQemu && _bootStage > 0 && _bootStage < 3;
        string vmState = !running ? "stopped" : paused ? "standby" : booting ? "booting" : "running";
        var (pct, label) = ComputeBootProgress();
        double elapsed = running ? Math.Max(0, (DateTime.UtcNow - _bootStartUtc).TotalSeconds) : 0;
        int workers = Process.GetProcessesByName("xm2v-server").Length;
        bool agentOnline = _server?.Agent.IsOnline ?? false;
        double rootDiskGB = 0;
        try { if (File.Exists(_cfg.RootDiskPath)) rootDiskGB = Math.Round(new FileInfo(_cfg.RootDiskPath).Length / (1024.0 * 1024.0 * 1024.0), 1); } catch { }

        double[] cpuHist, ramHist;
        lock (_histLock) { cpuHist = _cpuHistory.ToArray(); ramHist = _ramHistory.ToArray(); }

        var payload = new
        {
            vmState,
            bootStage = _bootStage,
            bootPercent = pct,
            bootElapsedSec = (int)elapsed,
            bootStageLabel = label,
            qemuRevealed = _qemuRevealed || _forceShowQemu,
            cpuPct = paused ? 0.0 : Math.Round(_lastCpuPct, 1),
            ramUsedMB = running ? _lastRamUsedMB : 0,
            ramAllocMB = _cfg.RamMB,
            cpuCores = _cfg.CpuCores,
            hostCores = _hostCores,
            hostRamMB = _hostRamMB,
            rootDiskGB,
            cpuHistory = cpuHist,
            ramHistory = ramHist,
            vgpuWorkers = workers,
            vgpuDriver = _cfg.VgpuDriver,
            resolution = _cfg.Resolution,
            audioBackend = _cfg.AudioBackend,
            agentOnline,
            agentVer = _server?.Agent.MacVersion ?? "",
            agentBuild = _server?.Agent.MacBuild ?? "",
            agentFrontApp = _server?.Agent.FrontApp ?? "",
            apps = _installedApps,
            sharePort = BridgePort,
            sharePath = _cfg.SharedFolderPath,
            clipStatus = _clipStatus,
            notice = _statusNotice,
            health = new[]
            {
                new { name = "WHPX Hypervisor", status = File.Exists(_cfg.QemuPath) ? "OK" : "MISSING", tone = File.Exists(_cfg.QemuPath) ? "ok" : "warn" },
                new { name = "Adreno X1-85 vGPU", status = workers > 0 ? "ACTIVE" : ((_cfg.EnableVgpu ?? true) ? "READY" : "OFF"), tone = workers > 0 ? "ok" : "info" },
                new { name = "VirtIO Audio & Net", status = running ? (paused ? "STANDBY" : "OK") : "READY", tone = paused ? "warn" : "ok" },
                new { name = "WebDAV & Agent", status = agentOnline ? "LIVE" : "OK", tone = "ok" }
            },
            config = _cfg
        };
        return JsonSerializer.Serialize(payload);
    }

    private void SampleTick()
    {
        if (_stopBackground) return;
        _tickCount++;
        bool running = IsRunning;
        double cpuPct = 0;
        long wsMb = 0;
        if (running)
        {
            try
            {
                _qemuProc.Refresh();
                var now = DateTime.UtcNow;
                double dt = Math.Max(0.25, (now - _lastCpuSample).TotalSeconds);
                double delta = (_qemuProc.TotalProcessorTime - _lastQemuCpu).TotalSeconds;
                _lastQemuCpu = _qemuProc.TotalProcessorTime;
                _lastCpuSample = now;
                cpuPct = _isPaused ? 0 : Math.Min(100.0, Math.Max(0.0, (delta / (dt * Math.Max(1, Environment.ProcessorCount))) * 100.0));
                wsMb = _qemuProc.WorkingSet64 / (1024 * 1024);
            }
            catch { }
        }
        _lastCpuPct = cpuPct;
        _lastRamUsedMB = wsMb;
        lock (_histLock)
        {
            _cpuHistory.Add(Math.Round(cpuPct, 1));
            if (_cpuHistory.Count > HistoryLen) _cpuHistory.RemoveAt(0);
            _ramHistory.Add(Math.Round(Math.Min(100.0, _cfg.RamMB > 0 ? (wsMb * 100.0 / _cfg.RamMB) : 0), 1));
            if (_ramHistory.Count > HistoryLen) _ramHistory.RemoveAt(0);
        }

        if (!running || _isPaused || _previewBusy) return;
        double elapsed = (DateTime.UtcNow - _bootStartUtc).TotalSeconds;
        bool shouldInspect = (!_qemuRevealed && !_forceShowQemu && elapsed >= 60 && _tickCount % 4 == 0)
                          || ((_qemuRevealed || _forceShowQemu) && _tickCount % 6 == 0);
        if (!shouldInspect) return;

        _previewBusy = true;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var png = CaptureQmpPng(out double nonBlackRatio, out int topMenuLit);
                if (png != null) _lastPreviewPng = png;
                if (!_qemuRevealed && !_forceShowQemu && elapsed >= 90 && (_bootStage >= 2 || elapsed >= 150))
                {
                    if (nonBlackRatio >= 0.12 || topMenuLit >= 180)
                    {
                        AddLog("sys", $"macOS display ready (lit={nonBlackRatio:P0}, menu={topMenuLit}px) at {elapsed:0}s.");
                        RevealQemuWindow();
                    }
                }
            }
            finally { _previewBusy = false; }
        });
    }

    private void StartHideWatcher(int qemuPid)
    {
        _hideThread = new Thread(() =>
        {
            while (!_stopBackground && !_qemuRevealed && !_forceShowQemu)
            {
                if (_qemuProc == null || _qemuProc.HasExited) break;
                NativeHost.SetProcessWindowsVisible(qemuPid, false);
                Thread.Sleep(50);
            }
        }) { IsBackground = true, Name = "QemuHideWatcher" };
        _hideThread.Start();
    }

    public void RevealQemuWindow()
    {
        if (_qemuRevealed && !_isPaused) { if (_qemuProc != null && !_qemuProc.HasExited) NativeHost.SetProcessWindowsVisible(_qemuProc.Id, true); return; }
        _qemuRevealed = true;
        _bootStage = 3;
        if (_qemuProc != null && !_qemuProc.HasExited)
        {
            NativeHost.SetProcessWindowsVisible(_qemuProc.Id, true);
            AddLog("qemu", "Revealed macOS 27 window.");
        }
        StateChanged?.Invoke("revealed");
    }

    private bool StartVgpuServer(string driver)
    {
        string srvExe = Path.Combine(_baseDir, "xm2v-server.exe");
        if (!File.Exists(srvExe)) { AddLog("xm2v", "WARNING: xm2v-server.exe not found."); return false; }
        StopVgpuServer();
        string icd = (driver == "dzn" || driver == "qcvk") ? driver : "auto";
        string loader = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vulkan-1.dll");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = srvExe,
                Arguments = $"--mux 127.0.0.1:{VgpuMuxPort} \"{loader}\" {icd}",
                WorkingDirectory = _baseDir,
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            _vgpuProc = Process.Start(psi);
            _vgpuProc.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                AddLog("xm2v", e.Data);
                if (e.Data.Contains("open client") && _bootStage < 2) _bootStage = 2;
            };
            _vgpuProc.BeginErrorReadLine();
            Thread.Sleep(350);
            if (_vgpuProc.HasExited) { _vgpuProc = null; return false; }
            AddLog("xm2v", $"Started xm2v-server (PID {_vgpuProc.Id}, backend={icd})");
            return true;
        }
        catch (Exception ex) { AddLog("xm2v", "Launch failed: " + ex.Message); return false; }
    }

    private void StopVgpuServer()
    {
        try { if (_vgpuProc != null && !_vgpuProc.HasExited) _vgpuProc.Kill(); } catch { }
        _vgpuProc = null;
        foreach (var old in Process.GetProcessesByName("xm2v-server")) try { old.Kill(); } catch { }
    }

    public void StartVm()
    {
        if (IsRunning)
        {
            if (_isPaused) ResumeFromStandby();
            return;
        }
        foreach (var old in Process.GetProcessesByName("qemu-system-aarch64"))
            try { old.Kill(); old.WaitForExit(2000); } catch { }
        StopVgpuServer();
        SaveConfig();

        if (!File.Exists(_cfg.QemuPath) || !File.Exists(_cfg.FirmwareCodePath) || !File.Exists(_cfg.BootDiskPath) || !File.Exists(_cfg.RootDiskPath))
        {
            _statusNotice = "Missing QEMU, firmware, boot ESP, or root disk image.";
            AddLog("qemu", "ERROR: " + _statusNotice);
            return;
        }
        string srcVars = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
        if (!File.Exists(_cfg.FirmwareVarsPath) && File.Exists(srcVars)) File.Copy(srcVars, _cfg.FirmwareVarsPath, false);

        bool vgpuActive = (_cfg.EnableVgpu ?? true) && StartVgpuServer(_cfg.VgpuDriver ?? "auto");
        string audio = string.IsNullOrEmpty(_cfg.AudioBackend) ? "dsound" : _cfg.AudioBackend;
        string displayUi = (_cfg.DisplayMode ?? "").Contains("gtk") ? "gtk" : "sdl";
        string res = string.IsNullOrEmpty(_cfg.Resolution) ? "1280x800" : _cfg.Resolution;
        string displayDev = "ramfb";
        if ((_cfg.DisplayMode ?? "").StartsWith("virtio-gpu", StringComparison.OrdinalIgnoreCase))
        {
            string[] wh = res.Split('x');
            displayDev = wh.Length == 2 ? $"virtio-gpu-pci,xres={wh[0]},yres={wh[1]}" : "virtio-gpu-pci";
        }

        var args = new List<string>
        {
            "-accel", _cfg.Accelerator,
            "-M", "virt,gic-version=3,highmem-ecam=off",
            "-cpu", "max",
            "-smp", _cfg.CpuCores.ToString(),
            "-m", _cfg.RamMB.ToString(),
            "-global", "virtio-mmio.force-legacy=false",
            "-drive", $"\"if=pflash,format=raw,readonly=on,file={_cfg.FirmwareCodePath}\"",
            "-drive", $"\"if=pflash,format=raw,file={_cfg.FirmwareVarsPath}\"",
            "-device", displayDev
        };
        if (displayDev == "ramfb") { args.Add("-fw_cfg"); args.Add("name=opt/macos.res,string=" + res); }
        args.AddRange(new[]
        {
            "-drive", $"\"file={_cfg.BootDiskPath},format=raw,if=none,id=esp0,cache=writeback,aio=threads\"",
            "-device", "virtio-blk-pci,drive=esp0",
            "-drive", $"\"file={_cfg.RootDiskPath},format=raw,if=none,id=os0,cache=writeback,aio=threads{(_cfg.RootReadOnly ? ",readonly=on" : "")}\"",
            "-device", "virtio-blk-device,drive=os0",
            "-netdev", $"user,id=net0,hostfwd=tcp:127.0.0.1:{_cfg.SshPort ?? 2222}-:22",
            "-device", "virtio-net-device,netdev=net0",
            "-audiodev", audio + ",id=aud0",
            "-device", "virtio-sound-device,audiodev=aud0,streams=2"
        });
        if (vgpuActive)
        {
            args.Add("-chardev"); args.Add($"socket,id=m2v,host=127.0.0.1,port={VgpuMuxPort},reconnect-ms=500");
            args.Add("-device"); args.Add("virtio-serial-device,max_ports=1");
            args.Add("-device"); args.Add("virtconsole,chardev=m2v");
        }
        if (_cfg.AttachDataDisk && !string.IsNullOrEmpty(_cfg.DataDiskPath) && File.Exists(_cfg.DataDiskPath)
            && !string.Equals(Path.GetFullPath(_cfg.DataDiskPath), Path.GetFullPath(_cfg.RootDiskPath), StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-drive"); args.Add($"\"file={_cfg.DataDiskPath},format=raw,if=none,id=data0,cache=writeback,aio=threads\"");
            args.Add("-device"); args.Add("virtio-blk-device,drive=data0");
        }
        args.AddRange(new[]
        {
            "-device", "virtio-keyboard-pci",
            "-device", "virtio-tablet-pci",
            "-rtc", "base=localtime",
            "-qmp", $"tcp:127.0.0.1:{QmpPort},server,nowait",
            "-display", displayUi,
            "-name", "\"" + (_cfg.VmName ?? "macOS 27").Replace("\"", "") + "\""
        });
        if (!string.IsNullOrEmpty(_cfg.ExtraArgs)) args.Add(_cfg.ExtraArgs);

        _qemuRevealed = false;
        _forceShowQemu = false;
        _isPaused = false;
        _bootStage = 1;
        _bootStartUtc = DateTime.UtcNow;
        _lastPreviewPng = null;
        _lastQemuCpu = TimeSpan.Zero;
        _lastCpuSample = DateTime.UtcNow;

        var psi = new ProcessStartInfo
        {
            FileName = _cfg.QemuPath,
            Arguments = string.Join(" ", args),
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
            _qemuProc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AddLog("qemu", e.Data); };
            _qemuProc.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AddLog("qemu", e.Data); };
            _qemuProc.BeginErrorReadLine();
            _qemuProc.BeginOutputReadLine();
            _qemuProc.Exited += (_, _) =>
            {
                int code = -1; try { code = _qemuProc.ExitCode; } catch { }
                AddLog("qemu", $"VM exited (code {code}).");
                StopVgpuServer();
                _isPaused = false; _bootStage = 0; _qemuRevealed = false; _lastPreviewPng = null;
                StateChanged?.Invoke("exited");
                RequestShowHostWindow?.Invoke();
            };
            StartHideWatcher(_qemuProc.Id);
            Thread.Sleep(400);
            if (_qemuProc.HasExited)
            {
                AddLog("qemu", $"ERROR: QEMU exited immediately (code {_qemuProc.ExitCode}).");
                StopVgpuServer(); _bootStage = 0; return;
            }
            AddLog("qemu", $"Cold boot started (PID {_qemuProc.Id}, {_cfg.RamMB} MB, {_cfg.CpuCores} vCPU, {res}, hidden until ready)");
            StateChanged?.Invoke("booting");
        }
        catch (Exception ex) { StopVgpuServer(); _bootStage = 0; AddLog("qemu", "Launch error: " + ex.Message); }
    }

    public void SuspendToStandby()
    {
        if (!IsRunning || _isPaused) return;
        var sw = Stopwatch.StartNew();
        if (SendQmpJson("{\"execute\":\"stop\"}", out string reply))
        {
            sw.Stop();
            _isPaused = true;
            NativeHost.SetProcessWindowsVisible(_qemuProc.Id, false);
            AddLog("qemu", $"Instant Standby active ({sw.ElapsedMilliseconds} ms, ~0% CPU).");
            StateChanged?.Invoke("standby");
            RequestHideHostWindow?.Invoke();
        }
        else AddLog("qemu", "Suspend failed: " + reply);
    }

    public void ResumeFromStandby()
    {
        if (!IsRunning || !_isPaused) return;
        var sw = Stopwatch.StartNew();
        if (SendQmpJson("{\"execute\":\"cont\"}", out string reply))
        {
            sw.Stop();
            _isPaused = false;
            if (_qemuRevealed || _forceShowQemu) NativeHost.SetProcessWindowsVisible(_qemuProc.Id, true);
            AddLog("qemu", $"Resumed from Instant Standby in {sw.ElapsedMilliseconds} ms.");
            StateChanged?.Invoke("running");
        }
        else AddLog("qemu", "Resume failed: " + reply);
    }

    public void GracefulShutdown()
    {
        if (!IsRunning) return;
        if (SendQmpJson("{\"execute\":\"system_powerdown\"}", out _)) AddLog("qemu", "Sent ACPI powerdown.");
    }

    public void StopVm()
    {
        try { if (_qemuProc != null && !_qemuProc.HasExited) _qemuProc.Kill(); } catch { }
        StopVgpuServer();
        _isPaused = false; _bootStage = 0; _qemuRevealed = false; _lastPreviewPng = null;
        StateChanged?.Invoke("stopped");
    }

    private bool SendQmpJson(string cmdJson, out string reply)
    {
        reply = "";
        lock (_qmpLock)
        {
            try
            {
                using var client = new TcpClient();
                var ar = client.BeginConnect("127.0.0.1", QmpPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(1200)) return false;
                client.EndConnect(ar);
                client.ReceiveTimeout = 2500; client.SendTimeout = 2500;
                using var ns = client.GetStream();
                using var reader = new StreamReader(ns, Encoding.UTF8);
                using var writer = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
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
                        try { client.Client.Shutdown(SocketShutdown.Both); } catch { }
                        return line.Contains("\"return\"");
                    }
                }
                try { client.Client.Shutdown(SocketShutdown.Both); } catch { }
            }
            catch (Exception ex) { reply = ex.Message; }
            return false;
        }
    }

    private void SendQmpKeys(string[] qcodes, string label)
    {
        var sb = new StringBuilder("{\"execute\":\"send-key\",\"arguments\":{\"keys\":[");
        for (int i = 0; i < qcodes.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"type\":\"qcode\",\"data\":\"").Append(qcodes[i]).Append("\"}");
        }
        sb.Append("]}}");
        if (SendQmpJson(sb.ToString(), out _)) AddLog("qemu", "Sent shortcut: " + label);
    }

    private byte[] CaptureQmpPng(out double nonBlackRatio, out int topMenuLit)
    {
        nonBlackRatio = 0; topMenuLit = 0;
        string ppm = Path.Combine(Path.GetTempPath(), $"macos-studio-{Environment.ProcessId}.ppm");
        if (!SendQmpJson("{\"execute\":\"screendump\",\"arguments\":{\"filename\":\"" + ppm.Replace("\\", "\\\\") + "\"}}", out _))
            return null;
        try
        {
            if (!File.Exists(ppm)) return null;
            byte[] data = File.ReadAllBytes(ppm);
            File.Delete(ppm);
            int idx = Array.IndexOf(data, (byte)'\n') + 1;
            while (idx < data.Length && data[idx] == '#') idx = Array.IndexOf(data, (byte)'\n', idx) + 1;
            int idx2 = Array.IndexOf(data, (byte)'\n', idx);
            string[] wh = Encoding.ASCII.GetString(data, idx, idx2 - idx).Trim().Split(' ');
            int w = int.Parse(wh[0]), h = int.Parse(wh[1]);
            int pixOff = Array.IndexOf(data, (byte)'\n', idx2 + 1) + 1;
            int rgbLen = w * h * 3;
            if (pixOff + rgbLen > data.Length) return null;

            long total = 0, lit = 0;
            for (int y = 0; y < h; y += 4)
            {
                int row = pixOff + y * w * 3;
                for (int x = 0; x < w; x += 4)
                {
                    int p = row + x * 3;
                    total++;
                    if (data[p] + data[p + 1] + data[p + 2] > 45) lit++;
                }
            }
            nonBlackRatio = total > 0 ? (double)lit / total : 0;

            int topMax = Math.Min(28, h);
            for (int y = 4; y < topMax; y++)
            {
                int row = pixOff + y * w * 3;
                for (int x = 0; x < w; x++)
                {
                    int p = row + x * 3;
                    if (data[p] + data[p + 1] + data[p + 2] > 300) topMenuLit++;
                }
            }

            using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
            var bgr = new byte[bd.Stride * h];
            for (int y = 0; y < h; y++)
            {
                int srcRow = pixOff + y * w * 3;
                int dstRow = y * bd.Stride;
                for (int x = 0; x < w; x++)
                {
                    bgr[dstRow + x * 3] = data[srcRow + x * 3 + 2];
                    bgr[dstRow + x * 3 + 1] = data[srcRow + x * 3 + 1];
                    bgr[dstRow + x * 3 + 2] = data[srcRow + x * 3];
                }
            }
            Marshal.Copy(bgr, 0, bd.Scan0, bgr.Length);
            bmp.UnlockBits(bd);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }
        catch { try { File.Delete(ppm); } catch { } return null; }
    }

    public string TakeScreenshot()
    {
        var png = CaptureQmpPng(out _, out _);
        if (png == null) return "Screenshot failed (is VM running?).";
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "macOS-VM-Shots");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "macOS-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
        File.WriteAllBytes(path, png);
        AddLog("qemu", "PNG screenshot saved: " + path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        return "Saved " + Path.GetFileName(path);
    }

    private void OnAgentHello(AgentState snap)
    {
        if (snap.Apps != null && snap.Apps.Count > 0) _installedApps = snap.Apps;
        AddLog("agent", $"Guest Agent connected: macOS {snap.MacVersion} ({snap.MacBuild}) · {snap.Apps?.Count ?? 0} apps");
        if (!_qemuRevealed) RevealQemuWindow();
        StateChanged?.Invoke("agent");
    }

    private void OnGuestClip(ClipPacket p)
    {
        if (p == null || string.IsNullOrEmpty(p.data) || !(_cfg.SharedClipboardEnabled ?? true)) return;
        StaRun(() =>
        {
            try
            {
                if (p.kind == "png")
                {
                    byte[] raw = Convert.FromBase64String(p.data);
                    using var ms = new MemoryStream(raw);
                    using var img = Image.FromStream(ms);
                    Clipboard.SetImage((Image)img.Clone());
                    _lastHostClipSig = "png:" + raw.Length;
                    _clipStatus = $"Synced image from macOS ({raw.Length / 1024} KB)";
                }
                else
                {
                    Clipboard.SetText(p.data);
                    _lastHostClipSig = ComputeHash(p.data);
                    _clipStatus = $"Synced {p.data.Length} chars from macOS";
                }
            }
            catch { }
        });
    }

    private void ClipboardLoop()
    {
        while (!_stopBackground)
        {
            Thread.Sleep(1100);
            if (!IsRunning || _isPaused || !(_cfg.SharedClipboardEnabled ?? true)) continue;
            string kind = null, data = null, sig = null;
            StaRun(() =>
            {
                try
                {
                    if (Clipboard.ContainsImage())
                    {
                        using var img = Clipboard.GetImage();
                        if (img != null)
                        {
                            using var ms = new MemoryStream();
                            img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            if (ms.Length > 0 && ms.Length <= 4 * 1024 * 1024)
                            {
                                sig = "png:" + ms.Length;
                                if (sig != _lastHostClipSig) { kind = "png"; data = Convert.ToBase64String(ms.ToArray()); }
                            }
                        }
                    }
                    else if (Clipboard.ContainsText())
                    {
                        string t = Clipboard.GetText();
                        if (!string.IsNullOrEmpty(t) && t.Length <= 512 * 1024)
                        {
                            sig = ComputeHash(t);
                            if (sig != _lastHostClipSig) { kind = "text"; data = t; }
                        }
                    }
                }
                catch { }
            });
            if (kind != null && data != null)
            {
                _lastHostClipSig = sig;
                if (_server != null && _server.Agent.IsOnline)
                {
                    _server.SetHostClipboard(kind, data);
                    _clipStatus = "Synced " + (kind == "png" ? "image" : "text") + " to macOS";
                }
                else if (kind == "text" && RunSsh("pbcopy", data, 3000) != null)
                    _clipStatus = "Synced text to macOS (SSH)";
            }
        }
    }

    private void PushClipboardManual()
    {
        StaRun(() =>
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    using var img = Clipboard.GetImage();
                    using var ms = new MemoryStream();
                    img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    _server?.SetHostClipboard("png", Convert.ToBase64String(ms.ToArray()));
                    _lastHostClipSig = "png:" + ms.Length;
                    _clipStatus = "Queued image for macOS";
                }
                else if (Clipboard.ContainsText())
                {
                    string t = Clipboard.GetText();
                    _lastHostClipSig = ComputeHash(t);
                    _server?.SetHostClipboard("text", t);
                    _clipStatus = "Pushed text to macOS";
                }
                else _clipStatus = "Windows clipboard empty";
            }
            catch { }
        });
    }

    private void PullClipboardManual()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string res = RunSsh("pbpaste", null, 4000);
            if (res != null)
            {
                _lastHostClipSig = ComputeHash(res);
                StaRun(() => Clipboard.SetText(res));
                _clipStatus = $"Pulled {res.Length} chars from macOS";
            }
            else _clipStatus = "SSH unavailable (Guest Agent syncs automatically)";
        });
    }

    private void TestSshAsync()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string res = RunSsh("sw_vers -productVersion", null, 4000);
            _clipStatus = res != null ? $"SSH OK (macOS {res.Trim()})" : "SSH unreachable";
            AddLog("agent", _clipStatus);
        });
    }

    public void LaunchMacApp(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        if (IsRunning && _isPaused) ResumeFromStandby();
        else if (IsRunning && IsRevealed) NativeHost.SetProcessWindowsVisible(_qemuProc.Id, true);
        if (_server != null && _server.Agent.IsOnline)
        {
            _server.EnqueueCommand("open_app", appName);
            AddLog("agent", "Queued open_app: " + appName);
            return;
        }
        ThreadPool.QueueUserWorkItem(_ => RunSsh("open -a '" + appName.Replace("'", "'\\''") + "'", null, 5000));
    }

    private void OpenUrlInMac(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;
        if (_server != null && _server.Agent.IsOnline) _server.EnqueueCommand("open_url", url);
        else ThreadPool.QueueUserWorkItem(_ => RunSsh("open '" + url.Replace("'", "") + "'", null, 4000));
    }

    private void OpenSshShell()
    {
        Process.Start(new ProcessStartInfo("cmd.exe", $"/k ssh -o StrictHostKeyChecking=no -p {_cfg.SshPort ?? 2222} {_cfg.SshUser}@127.0.0.1") { UseShellExecute = true });
    }

    private string PinAppsToDesktopAndStartMenu()
    {
        string exe = Process.GetCurrentProcess().MainModule.FileName;
        string deskDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "macOS Apps");
        string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs\macOS Apps");
        Directory.CreateDirectory(deskDir);
        Directory.CreateDirectory(startDir);
        try
        {
            var shType = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shType);
            foreach (var app in new[] { "Safari", "Terminal", "Finder", "System Settings", "Notes", "Activity Monitor" })
            {
                foreach (var dir in new[] { deskDir, startDir })
                {
                    dynamic sc = shell.CreateShortcut(Path.Combine(dir, app + " (macOS).lnk"));
                    sc.TargetPath = exe;
                    sc.Arguments = "--launch-app \"" + app + "\"";
                    sc.WorkingDirectory = Path.GetDirectoryName(exe);
                    sc.Description = "Launch " + app + " in macOS 27 VM";
                    sc.Save();
                }
            }
            Process.Start(new ProcessStartInfo("explorer.exe", deskDir) { UseShellExecute = true });
            return "Pinned 6 macOS apps to Desktop & Start Menu.";
        }
        catch (Exception ex) { return "Pin error: " + ex.Message; }
    }

    public string GenerateGuestTools()
    {
        string shareDir = _cfg.SharedFolderPath;
        Directory.CreateDirectory(shareDir);
        int port = BridgePort;
        string agentSrc = FindRepoFile("tools", "vm", "guest", "macos-guest-agent.js");
        string plistSrc = FindRepoFile("tools", "vm", "guest", "com.snapdragon.guestagent.plist");
        if (agentSrc != null) File.Copy(agentSrc, Path.Combine(shareDir, "macos-guest-agent.js"), true);
        if (plistSrc != null)
        {
            string pt = File.ReadAllText(plistSrc).Replace(">8787<", $">{port}<");
            File.WriteAllText(Path.Combine(shareDir, "com.snapdragon.guestagent.plist"), pt, new UTF8Encoding(false));
        }

        string sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        Directory.CreateDirectory(sshDir);
        string privKey = Path.Combine(sshDir, "id_ed25519");
        string pubKey = privKey + ".pub";
        if (!File.Exists(pubKey))
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo { FileName = "ssh-keygen.exe", Arguments = $"-t ed25519 -N \"\" -f \"{privKey}\"", UseShellExecute = false, CreateNoWindow = true });
                p?.WaitForExit(5000);
            }
            catch { }
        }
        string keyText = File.Exists(pubKey) ? File.ReadAllText(pubKey).Trim() : "";

        var sb = new StringBuilder();
        sb.Append("#!/bin/bash\nset -e\n");
        sb.Append("BASE='http://10.0.2.2:").Append(port).Append("'\n");
        sb.Append("echo 'Installing Snapdragon macOS 27 Guest Tools...'\n");
        sb.Append("sudo mkdir -p '/Library/Application Support/SnapdragonVM'\n");
        sb.Append("sudo curl -fsSL \"$BASE/macos-guest-agent.js\" -o '/Library/Application Support/SnapdragonVM/macos-guest-agent.js'\n");
        sb.Append("mkdir -p ~/Library/LaunchAgents\n");
        sb.Append("curl -fsSL \"$BASE/com.snapdragon.guestagent.plist\" -o ~/Library/LaunchAgents/com.snapdragon.guestagent.plist\n");
        sb.Append("launchctl bootout gui/$(id -u) ~/Library/LaunchAgents/com.snapdragon.guestagent.plist 2>/dev/null || true\n");
        sb.Append("launchctl bootstrap gui/$(id -u) ~/Library/LaunchAgents/com.snapdragon.guestagent.plist\n");
        sb.Append("sudo rm -f /Library/Preferences/com.apple.windowserver.displays.plist '/Library/Managed Preferences/com.apple.universalaccess.plist' '/Library/Managed Preferences/macos/com.apple.universalaccess.plist' || true\n");
        sb.Append("defaults write com.apple.universalaccess reduceTransparency -bool false || true\n");
        sb.Append("mkdir -p ~/.ssh && chmod 700 ~/.ssh\n");
        if (!string.IsNullOrEmpty(keyText))
            sb.Append("grep -qxF '").Append(keyText).Append("' ~/.ssh/authorized_keys 2>/dev/null || echo '").Append(keyText).Append("' >> ~/.ssh/authorized_keys\nchmod 600 ~/.ssh/authorized_keys\n");
        sb.Append("sudo systemsetup -setremotelogin on 2>/dev/null || true\n");
        sb.Append("sudo launchctl enable system/com.openssh.sshd 2>/dev/null || true\n");
        sb.Append("sudo launchctl bootstrap system /System/Library/LaunchDaemons/ssh.plist 2>/dev/null || true\n");
        sb.Append("mkdir -p ~/WindowsShared && mount_webdav -S \"$BASE/dav\" ~/WindowsShared || true\n");
        sb.Append("ln -sfn ~/WindowsShared ~/Desktop/'Windows Shared'\n");
        sb.Append("echo 'Done! Guest Agent, WebDAV Finder folder, clipboard, and SSH are live.'\n");
        File.WriteAllText(Path.Combine(shareDir, "install-guest-tools.command"), sb.ToString(), new UTF8Encoding(false));
        AddLog("share", "Staged Guest Tools in " + shareDir);
        return "Guest Tools staged in Shared Folder!";
    }

    private string FindRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(_baseDir);
        for (int up = 0; up < 5 && dir != null; up++)
        {
            string cand = dir.FullName;
            foreach (var p in parts) cand = Path.Combine(cand, p);
            if (File.Exists(cand)) return cand;
            dir = dir.Parent;
        }
        return null;
    }

    private string RunSsh(string cmd, string stdinData, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ssh.exe",
                Arguments = $"-o BatchMode=yes -o ConnectTimeout=2 -o StrictHostKeyChecking=no -p {_cfg.SshPort ?? 2222} {_cfg.SshUser}@127.0.0.1 \"{cmd.Replace("\"", "\\\"")}\"",
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = stdinData != null, CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (stdinData != null) { p.StandardInput.Write(stdinData); p.StandardInput.Close(); }
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return null; }
            return p.ExitCode == 0 ? output : null;
        }
        catch { return null; }
    }

    private string CreateDataDisk()
    {
        string qemuImg = Path.Combine(Path.GetDirectoryName(_cfg.QemuPath) ?? "", "qemu-img.exe");
        if (!File.Exists(qemuImg)) return "qemu-img.exe not found.";
        string target = string.IsNullOrEmpty(_cfg.DataDiskPath) ? Path.Combine(_baseDir, "disk", $"macos-{_cfg.DataDiskSizeGB}g.img") : _cfg.DataDiskPath;
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        using var p = Process.Start(new ProcessStartInfo { FileName = qemuImg, Arguments = $"create -f raw \"{target}\" {_cfg.DataDiskSizeGB}G", UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true });
        string se = p.StandardError.ReadToEnd(); p.WaitForExit();
        _cfg.DataDiskPath = target; SaveConfig();
        return p.ExitCode == 0 ? $"Created {_cfg.DataDiskSizeGB} GB disk." : se.Trim();
    }

    private string CreateCleanBackup()
    {
        if (IsRunning) return "Shut down VM before creating a clean backup.";
        if (!File.Exists(_cfg.RootDiskPath)) return "Root disk not found.";
        string dst = Path.Combine(_baseDir, "apfs-work", "os-full.clean.raw");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { File.Copy(_cfg.RootDiskPath, dst, true); AddLog("sys", "Saved clean backup os-full.clean.raw"); }
            catch (Exception ex) { AddLog("sys", "Backup error: " + ex.Message); }
        });
        return "Backing up os-full.raw in background...";
    }

    private string ResetNvram()
    {
        try
        {
            File.Copy(Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd"), Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd"), true);
            AddLog("sys", "Reset UEFI NVRAM from template.");
            return "NVRAM reset cleanly.";
        }
        catch (Exception ex) { return ex.Message; }
    }

    private string WipeAndRunSetup()
    {
        if (IsRunning && RunSsh("rm -f /var/db/.AppleSetupDone && sudo reboot", null, 5000) != null)
            return "Rebooting into macOS Setup Assistant...";
        StopVm();
        try { File.Copy(Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd"), Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd"), true); } catch { }
        string clean = Path.Combine(_baseDir, "apfs-work", "os-full.clean.raw");
        if (File.Exists(clean) && File.Exists(_cfg.RootDiskPath))
        {
            try { File.Copy(clean, _cfg.RootDiskPath, true); return "Restored clean backup for Setup Assistant."; }
            catch (Exception ex) { return "Restore error: " + ex.Message; }
        }
        return "NVRAM reset. Next cold boot starts cleanly.";
    }

    private static string ComputeHash(string s)
    {
        using var sha = SHA256.Create();
        return s.Length + ":" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 8);
    }

    private static void StaRun(Action a)
    {
        var t = new Thread(() => { try { a(); } catch { } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(1500);
    }

    public void AddLog(string tag, string text)
    {
        lock (_logLock)
        {
            _logs.Add(new LogEntry { Time = DateTime.Now.ToString("HH:mm:ss"), Tag = tag, Text = text });
            if (_logs.Count > 1000) _logs.RemoveAt(0);
        }
    }

    public void Dispose()
    {
        _stopBackground = true;
        _sampleTimer?.Dispose();
        _server?.Dispose();
        StopVm();
    }
}
