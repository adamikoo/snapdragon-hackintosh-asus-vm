// SPDX-License-Identifier: MIT
// WinForms + Chromium WebView2 shell for macOS 27 Studio.

using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MacOSVMManager;

internal static class Program
{
    private const string MutexName = @"Local\SnapdragonMacOSVMStudio_Single";
    private const string WakeEventName = @"Local\SnapdragonMacOSVMStudio_Show";

    [STAThread]
    static void Main(string[] args)
    {
        string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapdragonMacOSVMStudio");
        Directory.CreateDirectory(appData);
        string crashLog = Path.Combine(appData, "crash.log");

        if (args.Length >= 2 && args[0] == "--launch-app")
        {
            try { EventWaitHandle.OpenExisting(WakeEventName).Set(); } catch { }
            try
            {
                string app = args[1].Replace("'", "'\\''");
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "ssh.exe",
                    Arguments = $"-o BatchMode=yes -o ConnectTimeout=2 -o StrictHostKeyChecking=no -p 2222 macos@127.0.0.1 \"open -a '{app}'\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                p?.WaitForExit(4000);
            }
            catch { }
            return;
        }

        if (args.Length >= 2 && args[0] == "--snapshot")
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string outPath = args[1];
            string view = args.Length >= 3 ? args[2] : "dashboard";
            bool genTools = args.Length >= 4 && args[3] == "guest-tools";
            using var ctrl = new VmController(VmController.ResolveBaseDir());
            if (genTools) ctrl.GenerateGuestTools();
            using var form = new StudioForm(ctrl, null, appData, view, outPath);
            Application.Run(form);
            return;
        }

        bool createdNew;
        using var mutex = new Mutex(true, MutexName, out createdNew);
        using var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        if (!createdNew)
        {
            wakeEvent.Set();
            return;
        }

        Application.ThreadException += (_, e) =>
        {
            try { File.AppendAllText(crashLog, $"[{DateTime.Now:s}] THREAD: {e.Exception}\n"); } catch { }
            MessageBox.Show("Unexpected error:\n\n" + e.Exception.Message, "macOS 27 Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { File.AppendAllText(crashLog, $"[{DateTime.Now:s}] UNHANDLED: {e.ExceptionObject}\n"); } catch { }
        };

        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var ctrl = new VmController(VmController.ResolveBaseDir());
            using var form = new StudioForm(ctrl, wakeEvent, appData, null, null);
            Application.Run(form);
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(crashLog, $"[{DateTime.Now:s}] FATAL: {ex}\n"); } catch { }
            MessageBox.Show("Failed to launch macOS 27 Studio:\n\n" + ex.Message, "macOS 27 Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed class StudioForm : Form
{
    private readonly VmController _ctrl;
    private readonly EventWaitHandle _wakeEvent;
    private readonly string _userDataDir;
    private readonly string _snapshotView;
    private readonly string _snapshotOut;
    private readonly WebView2 _web;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _trayPause;
    private readonly Icon _icon;
    private bool _allowExit;
    private volatile bool _stopWake;

    public StudioForm(VmController ctrl, EventWaitHandle wakeEvent, string appDataDir, string snapshotView, string snapshotOut)
    {
        _ctrl = ctrl;
        _wakeEvent = wakeEvent;
        _userDataDir = Path.Combine(appDataDir, "WebView2");
        _snapshotView = snapshotView;
        _snapshotOut = snapshotOut;
        _icon = NativeHost.CreateAppleBadgeIcon();

        Text = "macOS 27 Studio";
        Icon = _icon;
        Size = new Size(1220, 740);
        MinimumSize = new Size(980, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = _ctrl.IsDark ? Color.FromArgb(11, 17, 32) : Color.FromArgb(244, 246, 250);
        AllowDrop = true;

        _web = new WebView2 { Dock = DockStyle.Fill, AllowExternalDrop = true };
        Controls.Add(_web);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show Studio / Resume macOS", null, (_, _) => RestoreAndResume());
        _trayPause = new ToolStripMenuItem("Suspend / Resume (<1s)", null, (_, _) =>
        {
            if (_ctrl.IsPaused) _ctrl.ResumeFromStandby();
            else _ctrl.SuspendToStandby();
        }) { Enabled = false };
        menu.Items.Add(_trayPause);
        menu.Items.Add(new ToolStripSeparator());
        var appsMenu = new ToolStripMenuItem("macOS Apps");
        foreach (var app in new[] { "Finder", "Safari", "Terminal", "System Settings", "Activity Monitor" })
        {
            string cap = app;
            appsMenu.DropDownItems.Add(app, null, (_, _) => _ctrl.LaunchMacApp(cap));
        }
        menu.Items.Add(appsMenu);
        menu.Items.Add("Take Screenshot", null, (_, _) => _ctrl.TakeScreenshot());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit & Power Off VM", null, (_, _) => { _allowExit = true; Close(); });

        _tray = new NotifyIcon { Icon = _icon, Text = "macOS 27 Studio", ContextMenuStrip = menu, Visible = _snapshotOut == null };
        _tray.DoubleClick += (_, _) => RestoreAndResume();

        _ctrl.StateChanged += _ => SafeInvoke(SyncTrayState);
        _ctrl.RequestShowHostWindow += () => SafeInvoke(() => { Show(); WindowState = FormWindowState.Normal; Activate(); });
        _ctrl.RequestHideHostWindow += () => SafeInvoke(() =>
        {
            Hide();
            _tray.ShowBalloonTip(1600, "macOS 27 in Instant Standby", "0% CPU. Reopen shortcut or double-click tray icon to resume in <1s.", ToolTipIcon.Info);
        });

        DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
                foreach (var f in files) HandleDroppedFile(f);
        };

        HandleCreated += (_, _) => NativeHost.ApplyDwmChrome(Handle, _ctrl.IsDark);
        Load += async (_, _) => await InitWebViewAsync();

        if (_wakeEvent != null)
        {
            var t = new Thread(() =>
            {
                while (!_stopWake)
                {
                    try { _wakeEvent.WaitOne(); if (_stopWake) break; SafeInvoke(RestoreAndResume); }
                    catch { break; }
                }
            }) { IsBackground = true };
            t.Start();
        }
    }

    private void SafeInvoke(Action a)
    {
        if (IsHandleCreated && !IsDisposed)
        {
            try { BeginInvoke(a); } catch { }
        }
    }

    private void HandleDroppedFile(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            Directory.CreateDirectory(_ctrl.Config.SharedFolderPath);
            File.Copy(path, Path.Combine(_ctrl.Config.SharedFolderPath, Path.GetFileName(path)), true);
            _ctrl.AddLog("share", "Dropped to Shared Folder: " + Path.GetFileName(path));
        }
        catch { }
    }

    private void SyncTrayState()
    {
        _trayPause.Enabled = _ctrl.IsRunning;
        _tray.Text = !_ctrl.IsRunning ? "macOS 27 Studio (Stopped)"
            : _ctrl.IsPaused ? "macOS 27 Studio (Standby · 0% CPU)"
            : _ctrl.IsRevealed ? "macOS 27 Studio (Running)"
            : "macOS 27 Studio (Starting...)";
        NativeHost.ApplyDwmChrome(Handle, _ctrl.IsDark);
    }

    private void RestoreAndResume()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (_ctrl.IsPaused && _ctrl.IsRunning) _ctrl.ResumeFromStandby();
        else if (_ctrl.IsRunning && _ctrl.IsRevealed && _ctrl.QemuPid > 0) NativeHost.SetProcessWindowsVisible(_ctrl.QemuPid, true);
    }

    private async Task InitWebViewAsync()
    {
        Directory.CreateDirectory(_userDataDir);
        var env = await CoreWebView2Environment.CreateAsync(null, _userDataDir);
        await _web.EnsureCoreWebView2Async(env);
        _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
        _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
        _web.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try
            {
                string msg = e.TryGetWebMessageAsString();
                if (msg == "theme:dark") NativeHost.ApplyDwmChrome(Handle, true);
                else if (msg == "theme:light") NativeHost.ApplyDwmChrome(Handle, false);
            }
            catch { }
        };

        string url = $"http://127.0.0.1:{_ctrl.BridgePort}/ui";
        if (!string.IsNullOrEmpty(_snapshotOut))
        {
            url += "?preview=" + Uri.EscapeDataString(_snapshotView ?? "dashboard");
            var tcs = new TaskCompletionSource<bool>();
            _web.CoreWebView2.NavigationCompleted += (_, _) => tcs.TrySetResult(true);
            _web.CoreWebView2.Navigate(url);
            await tcs.Task;
            await Task.Delay(900);
            Directory.CreateDirectory(Path.GetDirectoryName(_snapshotOut) ?? ".");
            using var fs = new FileStream(_snapshotOut, FileMode.Create, FileAccess.Write);
            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
            _allowExit = true;
            Close();
            return;
        }
        _web.CoreWebView2.Navigate(url);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowExit && _ctrl.IsRunning && _ctrl.StandbyOnClose && string.IsNullOrEmpty(_snapshotOut))
        {
            e.Cancel = true;
            _ctrl.SuspendToStandby();
            return;
        }
        _stopWake = true;
        try { _wakeEvent?.Set(); } catch { }
        _tray.Visible = false;
        _tray.Dispose();
        _icon.Dispose();
        base.OnFormClosing(e);
    }
}
