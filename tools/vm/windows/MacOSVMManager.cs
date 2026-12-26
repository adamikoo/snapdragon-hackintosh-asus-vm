using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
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
        private readonly string _baseDir;
        private readonly string _configPath;
        private Process _qemuProc;

        private TextBox _txtName;
        private NumericUpDown _numRam;
        private NumericUpDown _numCpu;
        private ComboBox _cmbAccel;
        private ComboBox _cmbDisplay;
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
        private Button _btnStop;
        private TextBox _txtLog;

        public MainForm()
        {
            _baseDir = ResolveBaseDir();
            _configPath = Path.Combine(_baseDir, "vm-launcher-config.json");

            Text = "Snapdragon macOS 27 VM Manager";
            Size = new Size(780, 650);
            MinimumSize = new Size(700, 560);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 26, 32);
            ForeColor = Color.FromArgb(230, 234, 242);
            Font = new Font("Segoe UI", 9.5f);

            BuildUi();
            LoadConfig();
            FormClosing += (s, e) => StopVm();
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
                Text = "Snapdragon X Elite  •  QEMU ARM64  •  VirtualBox-style Configuration",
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
                Height = 160,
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

            btnRow.Controls.AddRange(new Control[] { _btnStart, _btnStop, btnSave, btnCreateDisk, btnResetNvram, btnFolder });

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

            var ramHint = new Label
            {
                Text = "Tip: 6144–8192 MB RAM speeds up macOS if other Windows apps are closed.",
                ForeColor = Color.FromArgb(165, 175, 195),
                AutoSize = true,
                Padding = new Padding(0, 8, 0, 0)
            };
            grid.Controls.Add(ramHint, 0, 5);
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
            _chkAttachData = new CheckBox { Text = "Attach user data virtual disk (secondary virtio-blk)", Checked = false, AutoSize = true };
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
                Text = "Tip: Use 'Create Data Disk' to generate a sparse virtual disk (e.g. 15 GB) with qemu-img.",
                ForeColor = Color.FromArgb(165, 175, 195),
                AutoSize = true,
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
                Text = text, Height = 32, AutoSize = true, Padding = new Padding(10, 0, 10, 0),
                Margin = new Padding(0, 0, 8, 0), FlatStyle = FlatStyle.Flat,
                BackColor = bg, ForeColor = Color.White, Cursor = Cursors.Hand
            };
        }

        private VmConfig DefaultConfig()
        {
            return new VmConfig
            {
                VmName = "macOS 27 (Vivobook S15)",
                RamMB = 4096,
                CpuCores = 8,
                Accelerator = "whpx",
                DisplayMode = "ramfb (sdl)",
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
            _numRam.Value = Math.Max(_numRam.Minimum, Math.Min(_numRam.Maximum, cfg.RamMB));
            _numCpu.Value = Math.Max(_numCpu.Minimum, Math.Min(_numCpu.Maximum, cfg.CpuCores));
            _cmbAccel.SelectedItem = cfg.Accelerator == "tcg" ? "tcg" : "whpx";
            _cmbDisplay.SelectedItem = _cmbDisplay.Items.Contains(cfg.DisplayMode) ? cfg.DisplayMode : "ramfb (sdl)";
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

        private void StartVm()
        {
            if (_qemuProc != null && !_qemuProc.HasExited) return;
            var cfg = ReadConfig();
            SaveConfig();

            if (!File.Exists(cfg.QemuPath)) { Log("ERROR: QEMU not found: " + cfg.QemuPath); return; }
            if (!File.Exists(cfg.FirmwareCodePath)) { Log("ERROR: Firmware code not found: " + cfg.FirmwareCodePath); return; }
            if (!File.Exists(cfg.BootDiskPath)) { Log("ERROR: Boot ESP disk not found: " + cfg.BootDiskPath); return; }
            if (!File.Exists(cfg.RootDiskPath)) { Log("ERROR: Root disk not found: " + cfg.RootDiskPath); return; }

            string srcVars = Path.Combine(_baseDir, "qemu", "share", "edk2-aarch64-vars.fd");
            if (!File.Exists(cfg.FirmwareVarsPath) && File.Exists(srcVars)) File.Copy(srcVars, cfg.FirmwareVarsPath, false);

            string displayDev = cfg.DisplayMode.StartsWith("virtio-gpu") ? "virtio-gpu-pci" : "ramfb";
            string displayUi = cfg.DisplayMode.Contains("gtk") ? "gtk" : "sdl";

            var args = new List<string>
            {
                "-accel", cfg.Accelerator,
                "-M", "virt,gic-version=3,highmem-ecam=off",
                "-cpu", "max",
                "-smp", cfg.CpuCores.ToString(),
                "-m", cfg.RamMB.ToString(),
                "-global", "virtio-mmio.force-legacy=false",
                "-drive", string.Format("if=pflash,format=raw,readonly=on,file=\"{0}\"", cfg.FirmwareCodePath),
                "-drive", string.Format("if=pflash,format=raw,file=\"{0}\"", cfg.FirmwareVarsPath),
                "-device", displayDev,
                "-drive", string.Format("file=\"{0}\",format=raw,if=none,id=esp0,cache=writeback,aio=threads", cfg.BootDiskPath),
                "-device", "virtio-blk-pci,drive=esp0",
                "-drive", string.Format("file=\"{0}\",format=raw,if=none,id=os0,cache=writeback,aio=threads{1}", cfg.RootDiskPath, cfg.RootReadOnly ? ",readonly=on" : ""),
                "-device", "virtio-blk-device,drive=os0",
                "-netdev", "user,id=net0,hostfwd=tcp:127.0.0.1:2222-:22",
                "-device", "virtio-net-device,netdev=net0",
                "-device", "virtio-keyboard-pci",
                "-device", "virtio-tablet-pci",
                "-rtc", "base=localtime",
                "-display", displayUi,
                "-name", "\"" + cfg.VmName.Replace("\"", "") + "\""
            };
            if (cfg.AttachDataDisk && !string.IsNullOrEmpty(cfg.DataDiskPath) && File.Exists(cfg.DataDiskPath)
                && !string.Equals(Path.GetFullPath(cfg.DataDiskPath), Path.GetFullPath(cfg.RootDiskPath), StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-drive");
                args.Add(string.Format("file=\"{0}\",format=raw,if=none,id=data0,cache=writeback,aio=threads", cfg.DataDiskPath));
                args.Add("-device");
                args.Add("virtio-blk-device,drive=data0");
            }
            if (!string.IsNullOrEmpty(cfg.ExtraArgs)) args.Add(cfg.ExtraArgs);

            var psi = new ProcessStartInfo
            {
                FileName = cfg.QemuPath,
                Arguments = string.Join(" ", args.ToArray()),
                UseShellExecute = false,
                WorkingDirectory = _baseDir
            };
            try
            {
                _qemuProc = Process.Start(psi);
                _qemuProc.EnableRaisingEvents = true;
                _qemuProc.Exited += (s, e) => BeginInvoke(new Action(() => SetRunning(false)));
                SetRunning(true);
                Log("Started VM (PID " + _qemuProc.Id + ")");
            }
            catch (Exception ex)
            {
                Log("Launch error: " + ex.Message);
                SetRunning(false);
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
            SetRunning(false);
        }

        private void SetRunning(bool running)
        {
            _btnStart.Enabled = !running;
            _btnStop.Enabled = running;
            _lblStatus.Text = running ? "● Running" : "● Stopped";
            _lblStatus.ForeColor = running ? Color.FromArgb(80, 210, 120) : Color.FromArgb(220, 110, 110);
        }

        private void Log(string msg)
        {
            _txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + Environment.NewLine);
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
