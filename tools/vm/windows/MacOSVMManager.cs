using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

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
    }

    public class MainForm : Form
    {
        private const int QmpPort = 4444;
        private const int VgpuMuxPort = 7001;

        private readonly string _baseDir;
        private readonly string _configPath;
        private readonly EventWaitHandle _showEvent;
        private Process _qemuProc;
        private Process _vgpuProc;
        private bool _isPaused;
        private bool _allowExit;

        private TextBox _txtName;
        private NumericUpDown _numRam;
        private NumericUpDown _numCpu;
        private ComboBox _cmbAccel;
        private ComboBox _cmbDisplay;
        private CheckBox _chkVgpu;
        private ComboBox _cmbVgpuDriver;
        private ComboBox _cmbAudio;
        private TextBox _txtQemu;
        private TextBox _txtBootDisk;
        private TextBox _txtRootDisk;
        private TextBox _txtDataDisk;
        private NumericUpDown _numDiskGB;
        private CheckBox _chkRootRo;
        private CheckBox _chkAttachData;
        private TextBox _txtExtraArgs;
        private Label _lblStatus;
        private Button _btnStart;
        private Button _btnPause;
        private Button _btnStop;
        private TextBox _txtLog;
        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _trayPauseItem;
        private Thread _wakeThread;
        private volatile bool _stopWakeThread;

        public MainForm(EventWaitHandle showEvent)
        {
            _showEvent = showEvent;
            _baseDir = ResolveBaseDir();
            _configPath = Path.Combine(_baseDir, "vm-launcher-config.json");

            Text = "Snapdragon macOS 27 VM Manager";
            Size = new Size(800, 690);
            MinimumSize = new Size(720, 600);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 26, 32);
            ForeColor = Color.FromArgb(230, 234, 242);
            Font = new Font("Segoe UI", 9.5f);

            BuildUi();
            BuildTray();
            LoadConfig();
            StartWakeListener();

            FormClosing += (s, e) =>
            {
                if (!_allowExit && _isPaused && _qemuProc != null && !_qemuProc.HasExited)
                {
                    e.Cancel = true;
                    Hide();
                    return;
                }
                _stopWakeThread = true;
                try { _showEvent.Set(); } catch { }
                StopVm();
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
            };
        }

        private static string ResolveBaseDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string marker = Path.Combine(exeDir, "qemu", "qemu-system-aarch64.exe");
            if (File.Exists(marker)) return exeDir;

            string cfgLink = Path.Combine(exeDir, "vm-base.txt");
            if (File.Exists(cfgLink))
            {
                string linked = File.ReadAllText(cfgLink).Trim();
                if (Directory.Exists(linked)) return linked;
            }
            return exeDir;
        }

        private void BuildTray()
        {
            var menu = new ContextMenuStrip();
            var showItem = new ToolStripMenuItem("Show Manager");
            showItem.Click += (s, e) => RestoreAndResume();
            _trayPauseItem = new ToolStripMenuItem("Pause / Resume VM") { Enabled = false };
            _trayPauseItem.Click += (s, e) => TogglePause();
            var stopItem = new ToolStripMenuItem("Stop VM");
            stopItem.Click += (s, e) => { Show(); Activate(); StopVm(); };
            var exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += (s, e) => { _allowExit = true; Close(); };

            menu.Items.AddRange(new ToolStripItem[] { showItem, _trayPauseItem, stopItem, new ToolStripSeparator(), exitItem });

            _trayIcon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                Text = "Snapdragon macOS 27 VM Manager",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => RestoreAndResume();
        }

        private void StartWakeListener()
        {
            _wakeThread = new Thread(() =>
            {
                while (!_stopWakeThread)
                {
                    try
                    {
                        _showEvent.WaitOne();
                        if (_stopWakeThread) break;
                        BeginInvoke(new Action(RestoreAndResume));
                    }
                    catch { break; }
                }
            })
            {
                IsBackground = true
            };
            _wakeThread.Start();
        }

        private void RestoreAndResume()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            if (_isPaused && _qemuProc != null && !_qemuProc.HasExited)
            {
                TogglePause();
            }
        }

        private void BuildUi()
        {
            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = Color.FromArgb(18, 20, 26),
                Padding = new Padding(16, 10, 16, 10)
            };
            var title = new Label
            {
                Text = "macOS 27 ARM64 VM Manager",
                Font = new Font("Segoe UI Semibold", 15f),
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(16, 10)
            };
            var subtitle = new Label
            {
                Text = "Snapdragon X Elite  •  Adreno X1-85 vGPU (Vulkan)  •  VirtIO-SND  •  Pause/Resume",
                ForeColor = Color.FromArgb(145, 155, 175),
                AutoSize = true,
                Location = new Point(18, 38)
            };
            _lblStatus = new Label
            {
                Text = "● Stopped",
                ForeColor = Color.FromArgb(220, 110, 110),
                Font = new Font("Segoe UI Semibold", 10f),
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(660, 22)
            };
            header.Controls.AddRange(new Control[] { title, subtitle, _lblStatus });

            var tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Padding = new Point(12, 6)
            };
            tabs.TabPages.Add(BuildSystemTab());
            tabs.TabPages.Add(BuildStorageTab());
            tabs.TabPages.Add(BuildAdvancedTab());

            var footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 165,
                BackColor = Color.FromArgb(18, 20, 26),
                Padding = new Padding(12, 8, 12, 8)
            };

            var btnRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 40,
                FlowDirection = FlowDirection.LeftToRight
            };
            _btnStart = MakeButton("▶ Start VM", Color.FromArgb(46, 138, 86));
            _btnStart.Click += (s, e) => StartVm();
            _btnPause = MakeButton("⏸ Pause (0% CPU)", Color.FromArgb(165, 125, 42));
            _btnPause.Enabled = false;
            _btnPause.Click += (s, e) => TogglePause();
            _btnStop = MakeButton("■ Stop VM", Color.FromArgb(165, 62, 62));
            _btnStop.Enabled = false;
            _btnStop.Click += (s, e) => StopVm();
            var btnSave = MakeButton("Save Settings", Color.FromArgb(52, 88, 148));
            btnSave.Click += (s, e) => { SaveConfig(); Log("Configuration saved."); };
            var btnCreateDisk = MakeButton("Create Data Disk", Color.FromArgb(65, 70, 84));
            btnCreateDisk.Click += (s, e) => CreateDataDisk();
            var btnResetNvram = MakeButton("Reset NVRAM", Color.FromArgb(65, 70, 84));
            btnResetNvram.Click += (s, e) => ResetNvram();
            var btnFolder = MakeButton("Open VM Folder", Color.FromArgb(65, 70, 84));
            btnFolder.Click += (s, e) => Process.Start("explorer.exe", _baseDir);

            btnRow.Controls.AddRange(new Control[] { _btnStart, _btnPause, _btnStop, btnSave, btnCreateDisk, btnResetNvram, btnFolder });

            _txtLog = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(14, 15, 20),
                ForeColor = Color.FromArgb(180, 210, 190),
                Font = new Font("Consolas", 8.5f),
                BorderStyle = BorderStyle.FixedSingle
            };

            footer.Controls.Add(_txtLog);
            footer.Controls.Add(btnRow);

            Controls.Add(tabs);
            Controls.Add(footer);
            Controls.Add(header);
        }

        private TabPage BuildSystemTab()
        {
            var page = new TabPage("System & Display") { BackColor = Color.FromArgb(30, 33, 40), ForeColor = Color.White };
            var grid = MakeGrid();

            _txtName = AddTextRow(grid, 0, "VM Name:", "macOS 27 (Vivobook S15)");
            _numRam = AddNumberRow(grid, 1, "Base Memory (RAM, MB):", 2048, 14336, 4096, 512);
            _numCpu = AddNumberRow(grid, 2, "Processor Cores (vCPUs):", 1, 12, 8, 1);

            _cmbAccel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
            _cmbAccel.Items.AddRange(new object[] { "whpx", "tcg" });
            _cmbAccel.SelectedIndex = 0;
            AddControlRow(grid, 3, "Hypervisor Accelerator:", _cmbAccel);

            _cmbDisplay = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
            _cmbDisplay.Items.AddRange(new object[] { "ramfb (sdl)", "ramfb (gtk)", "virtio-gpu-pci (sdl)" });
            _cmbDisplay.SelectedIndex = 0;
            AddControlRow(grid, 4, "Graphics Controller:", _cmbDisplay);

            _chkVgpu = new CheckBox
            {
                Text = "Enable Adreno X1-85 vGPU acceleration (xm2v-server via virtio-serial)",
                Checked = true,
                AutoSize = true
            };
            AddControlRow(grid, 5, "Hardware vGPU:", _chkVgpu);

            _cmbVgpuDriver = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
            _cmbVgpuDriver.Items.AddRange(new object[] { "auto (recommended)", "dzn (Adreno via D3D12)", "qcvk (Adreno Vulkan)" });
            _cmbVgpuDriver.SelectedIndex = 0;
            AddControlRow(grid, 6, "vGPU Backend:", _cmbVgpuDriver);

            _cmbAudio = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
            _cmbAudio.Items.AddRange(new object[] { "dsound", "sdl", "none" });
            _cmbAudio.SelectedIndex = 0;
            AddControlRow(grid, 7, "Audio Backend:", _cmbAudio);

            var ramHint = new Label
            {
                Text = "Tip: Recommended 4096-6144 MB RAM & 6 vCPUs on 16 GB hosts. WHPX lacks GICv3 GlobalInterruptState for disk snapshots; use Pause (0% CPU) in tray.",
                ForeColor = Color.FromArgb(165, 175, 195),
                AutoSize = true,
                MaximumSize = new Size(700, 0),
                Padding = new Padding(0, 8, 0, 0)
            };
            grid.Controls.Add(ramHint, 0, 8);
            grid.SetColumnSpan(ramHint, 3);

            page.Controls.Add(grid);
            return page;
        }

        private TabPage BuildStorageTab()
        {
            var page = new TabPage("Storage") { BackColor = Color.FromArgb(30, 33, 40), ForeColor = Color.White };
            var grid = MakeGrid();

            _txtBootDisk = AddPathRow(grid, 0, "Boot ESP Image (PCI):", "Disk images (*.img)|*.img|All files (*.*)|*.*");
            _txtRootDisk = AddPathRow(grid, 1, "macOS Root Container:", "Disk images (*.img;*.raw)|*.img;*.raw|All files (*.*)|*.*");
            _chkRootRo = new CheckBox { Text = "Mount root container read-only (leave unchecked for normal macOS boot)", Checked = false, AutoSize = true };
            AddControlRow(grid, 2, "Root Access:", _chkRootRo);
            _txtDataDisk = AddPathRow(grid, 3, "User Data Virtual Disk:", "Disk images (*.img;*.raw;*.qcow2)|*.img;*.raw;*.qcow2|All files (*.*)|*.*");
            _chkAttachData = new CheckBox { Text = "Attach user data virtual disk (secondary virtio-blk, slot 27)", Checked = false, AutoSize = true };
            AddControlRow(grid, 4, "Attach Data Disk:", _chkAttachData);
            _numDiskGB = AddNumberRow(grid, 5, "New Virtual Disk Size (GB):", 1, 512, 15, 1);

            page.Controls.Add(grid);
            return page;
        }

        private TabPage BuildAdvancedTab()
        {
            var page = new TabPage("Advanced") { BackColor = Color.FromArgb(30, 33, 40), ForeColor = Color.White };
            var grid = MakeGrid();

            _txtQemu = AddPathRow(grid, 0, "QEMU Executable:", "Executables (*.exe)|*.exe|All files (*.*)|*.*");
            _txtExtraArgs = AddTextRow(grid, 1, "Extra QEMU Flags:", "");

            var hint = new Label
            {
                Text = "Tip: Use 'Create Data Disk' to generate a sparse virtual disk (e.g. 15 GB) with qemu-img. Re-launching the shortcut restores a paused VM.",
                ForeColor = Color.FromArgb(165, 175, 195),
                AutoSize = true,
                MaximumSize = new Size(700, 0),
                Padding = new Padding(0, 12, 0, 0)
            };
            grid.Controls.Add(hint, 0, 2);
            grid.SetColumnSpan(hint, 3);

            page.Controls.Add(grid);
            return page;
        }

        private TableLayoutPanel MakeGrid()
        {
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                Padding = new Padding(20),
                AutoScroll = true
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            return grid;
        }

        private void AddControlRow(TableLayoutPanel grid, int row, string label, Control ctl)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            ctl.Anchor = AnchorStyles.Left;
            grid.Controls.Add(ctl, 1, row);
        }

        private TextBox AddTextRow(TableLayoutPanel grid, int row, string label, string value)
        {
            var tb = new TextBox { Text = value, Width = 360, BackColor = Color.FromArgb(20, 22, 28), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            AddControlRow(grid, row, label, tb);
            tb.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            return tb;
        }

        private NumericUpDown AddNumberRow(TableLayoutPanel grid, int row, string label, int min, int max, int val, int inc)
        {
            var num = new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = val, Increment = inc, Width = 140,
                BackColor = Color.FromArgb(20, 22, 28), ForeColor = Color.White
            };
            AddControlRow(grid, row, label, num);
            return num;
        }

        private TextBox AddPathRow(TableLayoutPanel grid, int row, string label, string filter)
        {
            var tb = AddTextRow(grid, row, label, "");
            var btn = new Button
            {
                Text = "Browse...", Width = 78, Height = 26, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(55, 60, 72), ForeColor = Color.White, Anchor = AnchorStyles.Left
            };
            btn.Click += (s, e) =>
            {
                using (var dlg = new OpenFileDialog { Filter = filter })
                {
                    if (dlg.ShowDialog() == DialogResult.OK) tb.Text = dlg.FileName;
                }
            };
            grid.Controls.Add(btn, 2, row);
            return tb;
        }

        private Button MakeButton(string text, Color bg)
        {
            return new Button
            {
                Text = text, Height = 32, AutoSize = true, Padding = new Padding(8, 0, 8, 0),
                Margin = new Padding(0, 0, 6, 0), FlatStyle = FlatStyle.Flat,
                BackColor = bg, ForeColor = Color.White, Cursor = Cursors.Hand
            };
        }

        private VmConfig DefaultConfig()
        {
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
                ExtraArgs = ""
            };
        }

        private void LoadConfig()
        {
            VmConfig cfg = DefaultConfig();
            if (File.Exists(_configPath))
            {
                try
                {
                    var js = new JavaScriptSerializer();
                    var loaded = js.Deserialize<VmConfig>(File.ReadAllText(_configPath));
                    if (loaded != null) cfg = loaded;
                }
                catch (Exception ex) { Log("Config load warning: " + ex.Message); }
            }
            _txtName.Text = cfg.VmName ?? "macOS 27";
            _numRam.Value = Math.Max(_numRam.Minimum, Math.Min(_numRam.Maximum, cfg.RamMB > 0 ? cfg.RamMB : 4096));
            _numCpu.Value = Math.Max(_numCpu.Minimum, Math.Min(_numCpu.Maximum, cfg.CpuCores > 0 ? cfg.CpuCores : 6));
            _cmbAccel.SelectedItem = cfg.Accelerator == "tcg" ? "tcg" : "whpx";
            _cmbDisplay.SelectedItem = _cmbDisplay.Items.Contains(cfg.DisplayMode) ? cfg.DisplayMode : "ramfb (sdl)";
            _chkVgpu.Checked = cfg.EnableVgpu ?? true;
            string drv = (cfg.VgpuDriver ?? "auto").ToLowerInvariant();
            _cmbVgpuDriver.SelectedIndex = drv == "dzn" ? 1 : drv == "qcvk" ? 2 : 0;
            _cmbAudio.SelectedItem = (!string.IsNullOrEmpty(cfg.AudioBackend) && _cmbAudio.Items.Contains(cfg.AudioBackend)) ? cfg.AudioBackend : "dsound";
            _txtQemu.Text = cfg.QemuPath ?? "";
            _txtBootDisk.Text = cfg.BootDiskPath ?? "";
            _txtRootDisk.Text = cfg.RootDiskPath ?? "";
            _txtDataDisk.Text = cfg.DataDiskPath ?? "";
            _chkRootRo.Checked = cfg.RootReadOnly;
            _chkAttachData.Checked = cfg.AttachDataDisk;
            _numDiskGB.Value = Math.Max(_numDiskGB.Minimum, Math.Min(_numDiskGB.Maximum, cfg.DataDiskSizeGB > 0 ? cfg.DataDiskSizeGB : 15));
            _txtExtraArgs.Text = cfg.ExtraArgs ?? "";
            Log("Ready. Base dir: " + _baseDir);
        }

        private VmConfig ReadConfig()
        {
            return new VmConfig
            {
                VmName = _txtName.Text.Trim(),
                RamMB = (int)_numRam.Value,
                CpuCores = (int)_numCpu.Value,
                Accelerator = _cmbAccel.SelectedItem.ToString(),
                DisplayMode = _cmbDisplay.SelectedItem.ToString(),
                EnableVgpu = _chkVgpu.Checked,
                VgpuDriver = _cmbVgpuDriver.SelectedIndex == 1 ? "dzn" : _cmbVgpuDriver.SelectedIndex == 2 ? "qcvk" : "auto",
                AudioBackend = _cmbAudio.SelectedItem.ToString(),
                QemuPath = _txtQemu.Text.Trim(),
                FirmwareCodePath = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-code.fd"),
                FirmwareVarsPath = Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd"),
                BootDiskPath = _txtBootDisk.Text.Trim(),
                RootDiskPath = _txtRootDisk.Text.Trim(),
                DataDiskPath = _txtDataDisk.Text.Trim(),
                RootReadOnly = _chkRootRo.Checked,
                AttachDataDisk = _chkAttachData.Checked,
                DataDiskSizeGB = (int)_numDiskGB.Value,
                ExtraArgs = _txtExtraArgs.Text.Trim()
            };
        }

        private void SaveConfig()
        {
            var js = new JavaScriptSerializer();
            File.WriteAllText(_configPath, js.Serialize(ReadConfig()));
        }

        private void CreateDataDisk()
        {
            var cfg = ReadConfig();
            string qemuImg = Path.Combine(Path.GetDirectoryName(cfg.QemuPath) ?? "", "qemu-img.exe");
            if (!File.Exists(qemuImg))
            {
                Log("ERROR: qemu-img.exe not found next to QEMU.");
                return;
            }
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
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                Log(p.ExitCode == 0 ? ("Created disk: " + target + " " + stdout.Trim()) : ("qemu-img error: " + stderr.Trim()));
            }
            SaveConfig();
        }

        private bool StartVgpuServer(string vgpuDriver)
        {
            string srvExe = Path.Combine(_baseDir, "xm2v-server.exe");
            if (!File.Exists(srvExe))
            {
                Log("WARNING: xm2v-server.exe not found in " + _baseDir + " — continuing without vGPU.");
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
                _vgpuProc.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data)) LogSafe("[xm2v] " + e.Data);
                };
                _vgpuProc.BeginErrorReadLine();
                Thread.Sleep(350);
                if (_vgpuProc.HasExited)
                {
                    Log("WARNING: xm2v-server exited early (code " + _vgpuProc.ExitCode + ").");
                    _vgpuProc = null;
                    return false;
                }
                Log("Started xm2v-server (PID " + _vgpuProc.Id + ", backend=" + icdToken + ") on 127.0.0.1:" + VgpuMuxPort);
                return true;
            }
            catch (Exception ex)
            {
                Log("WARNING: xm2v-server launch failed: " + ex.Message);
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
                    "Another QEMU VM process is already running and locking the disk images / ports.\n\nStop the existing QEMU process and launch this VM?",
                    "VM Already Running",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (ans != DialogResult.Yes)
                {
                    Log("Launch cancelled: existing qemu-system-aarch64 process is still running.");
                    return;
                }
                foreach (var p in existingQemu)
                {
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                }
                StopVgpuServer();
                Thread.Sleep(250);
            }

            var cfg = ReadConfig();
            SaveConfig();

            if (!File.Exists(cfg.QemuPath)) { Log("ERROR: QEMU not found: " + cfg.QemuPath); return; }
            if (!File.Exists(cfg.FirmwareCodePath)) { Log("ERROR: Firmware code not found: " + cfg.FirmwareCodePath); return; }
            if (!File.Exists(cfg.BootDiskPath)) { Log("ERROR: Boot ESP disk not found: " + cfg.BootDiskPath); return; }
            if (!File.Exists(cfg.RootDiskPath)) { Log("ERROR: Root disk not found: " + cfg.RootDiskPath); return; }

            string srcVars = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            if (!File.Exists(cfg.FirmwareVarsPath) && File.Exists(srcVars)) File.Copy(srcVars, cfg.FirmwareVarsPath, false);

            bool vgpuActive = (cfg.EnableVgpu ?? true) && StartVgpuServer(cfg.VgpuDriver ?? "auto");
            string audioBackend = string.IsNullOrEmpty(cfg.AudioBackend) ? "dsound" : cfg.AudioBackend;
            string displayDev = cfg.DisplayMode.StartsWith("virtio-gpu") ? "virtio-gpu-pci" : "ramfb";
            string displayUi = cfg.DisplayMode.Contains("gtk") ? "gtk" : "sdl";

            // Strict MMIO slot ordering matching ADT (reverse assignment from slot 31 downward):
            //   slot 31 (0x0a003e00): os0  (virtio-blk-device)
            //   slot 30 (0x0a003c00): net0 (virtio-net-device)
            //   slot 29 (0x0a003a00): snd0 (virtio-sound-device, SPI 45 -> GIC INTID 77)
            //   slot 28 (0x0a003800): m2v  (virtio-serial-device)
            //   slot 27 (0x0a003600): data0 (optional secondary virtio-blk-device)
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
                "-netdev", "user,id=net0,hostfwd=tcp:127.0.0.1:2222-:22",
                "-device", "virtio-net-device,netdev=net0"
            };
            args.Add("-audiodev");
            args.Add(audioBackend + ",id=aud0");
            args.Add("-device");
            args.Add("virtio-sound-device,audiodev=aud0,streams=2");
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
                CreateNoWindow = false,
                WorkingDirectory = _baseDir
            };
            try
            {
                _qemuProc = Process.Start(psi);
                _qemuProc.EnableRaisingEvents = true;
                _qemuProc.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data)) LogSafe("[qemu] " + e.Data);
                };
                _qemuProc.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data)) LogSafe("[qemu] " + e.Data);
                };
                _qemuProc.BeginErrorReadLine();
                _qemuProc.BeginOutputReadLine();
                _qemuProc.Exited += (s, e) =>
                {
                    int code = -1;
                    try { code = ((Process)s).ExitCode; } catch { }
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try
                        {
                            BeginInvoke(new Action(() =>
                            {
                                Log("VM exited (code " + code + ").");
                                StopVgpuServer();
                                _isPaused = false;
                                SetState(false, false);
                                Show();
                            }));
                        }
                        catch { }
                    }
                    else
                    {
                        StopVgpuServer();
                    }
                };
                Thread.Sleep(500);
                if (_qemuProc.HasExited)
                {
                    Log("ERROR: QEMU exited immediately (code " + _qemuProc.ExitCode + "). See [qemu] output above.");
                    StopVgpuServer();
                    _isPaused = false;
                    SetState(false, false);
                    return;
                }
                _isPaused = false;
                SetState(true, false);
                Log("Started VM (PID " + _qemuProc.Id + ", vGPU=" + vgpuActive + ", driver=" + (cfg.VgpuDriver ?? "auto") + ", audio=" + audioBackend + ", RAM=" + cfg.RamMB + "MB, vCPU=" + cfg.CpuCores + ")");
            }
            catch (Exception ex)
            {
                StopVgpuServer();
                Log("Launch error: " + ex.Message);
                SetState(false, false);
            }
        }

        private bool SendQmpCommand(string cmdName, out string reply)
        {
            reply = "";
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect("127.0.0.1", QmpPort, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(1500)) return false;
                    client.EndConnect(ar);
                    client.ReceiveTimeout = 2000;
                    client.SendTimeout = 2000;
                    using (var ns = client.GetStream())
                    using (var reader = new StreamReader(ns, Encoding.UTF8))
                    using (var writer = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" })
                    {
                        reader.ReadLine(); // QMP greeting
                        writer.WriteLine("{\"execute\":\"qmp_capabilities\"}");
                        reader.ReadLine();
                        writer.WriteLine("{\"execute\":\"" + cmdName + "\"}");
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
            catch (Exception ex)
            {
                reply = ex.Message;
            }
            return false;
        }

        private void TogglePause()
        {
            if (_qemuProc == null || _qemuProc.HasExited) return;
            string reply;
            if (!_isPaused)
            {
                if (SendQmpCommand("stop", out reply))
                {
                    _isPaused = true;
                    SetState(true, true);
                    Log("VM paused (0% CPU) and minimized to tray. Click tray icon or shortcut to resume.");
                    _trayIcon.ShowBalloonTip(2000, "macOS 27 VM Paused", "CPU paused at ~0%. Click the tray icon to resume instantly.", ToolTipIcon.Info);
                    Hide();
                }
                else
                {
                    Log("QMP stop failed: " + reply);
                }
            }
            else
            {
                if (SendQmpCommand("cont", out reply))
                {
                    _isPaused = false;
                    SetState(true, false);
                    Log("VM resumed instantly.");
                }
                else
                {
                    Log("QMP cont failed: " + reply);
                }
            }
        }

        private void ResetNvram()
        {
            string srcVars = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            string dstVars = Path.Combine(_baseDir, "edk2-aarch64-vars-dual.fd");
            if (!File.Exists(srcVars))
            {
                Log("ERROR: template NVRAM not found: " + srcVars);
                return;
            }
            try
            {
                File.Copy(srcVars, dstVars, true);
                Log("NVRAM reset from clean template: " + dstVars);
            }
            catch (Exception ex) { Log("NVRAM reset error: " + ex.Message); }
        }

        private void StopVm()
        {
            if (_qemuProc != null && !_qemuProc.HasExited)
            {
                try { _qemuProc.Kill(); } catch { }
                Log("Stopped VM.");
            }
            StopVgpuServer();
            _isPaused = false;
            SetState(false, false);
        }

        private void SetState(bool running, bool paused)
        {
            _btnStart.Enabled = !running;
            _btnStop.Enabled = running;
            _btnPause.Enabled = running;
            _trayPauseItem.Enabled = running;
            if (!running)
            {
                _btnPause.Text = "⏸ Pause (0% CPU)";
                _lblStatus.Text = "● Stopped";
                _lblStatus.ForeColor = Color.FromArgb(220, 110, 110);
                _trayIcon.Text = "macOS 27 VM (Stopped)";
            }
            else if (paused)
            {
                _btnPause.Text = "▶ Resume (<1s)";
                _lblStatus.Text = "● Paused (0% CPU)";
                _lblStatus.ForeColor = Color.FromArgb(235, 190, 80);
                _trayIcon.Text = "macOS 27 VM (Paused)";
            }
            else
            {
                _btnPause.Text = "⏸ Pause (0% CPU)";
                _lblStatus.Text = "● Running";
                _lblStatus.ForeColor = Color.FromArgb(80, 210, 120);
                _trayIcon.Text = "macOS 27 VM (Running)";
            }
        }

        private void Log(string msg)
        {
            _txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + Environment.NewLine);
        }

        private void LogSafe(string msg)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                if (InvokeRequired) BeginInvoke(new Action(() => Log(msg)));
                else Log(msg);
            }
            catch { }
        }

        [STAThread]
        static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\SnapdragonMacOSVMManager_Single", out createdNew))
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SnapdragonMacOSVMManager_Show"))
            {
                if (!createdNew)
                {
                    showEvent.Set();
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(showEvent));
            }
        }
    }
}
