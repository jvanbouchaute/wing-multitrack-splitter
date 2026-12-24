using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Behringer WING Multitrack Splitter Setup")]
[assembly: AssemblyDescription("Installer for Behringer WING / WING Rack Multitrack Session Splitter")]
[assembly: AssemblyCompany("WING Audio Tools")]
[assembly: AssemblyProduct("Behringer WING Multitrack Splitter")]

namespace WingMultitrackSplitterSetup
{
    internal sealed class SetupOptions
    {
        public bool UninstallMode;
        public bool Silent;
        public string InstallDir;
        public bool RegisterExplorerMenu = true;
        public bool AddToUserPath = true;
        public bool CreateStartMenuShortcut = true;
    }

    internal static class InstallerEngine
    {
        public const string AppId = "WingMultitrackSplitter";
        public const string AppName = "Behringer WING Multitrack Splitter";
        public const string AppVersion = InstallerBuildVersion.Version;
        public const string Publisher = "WING Audio Tools";

        public const string UninstallRegKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId;

        private const string VerbPrimary = "WingMultitrackSplit";
        private const string VerbSkipSilent = "WingMultitrackSplitActive";

        private static readonly string[] ContextMenuRoots = new[]
        {
            @"Software\Classes\Directory\shell",
            @"Software\Classes\Directory\Background\shell",
            @"Software\Classes\Drive\shell",
            @"Software\Classes\SystemFileAssociations\.bin\shell",
            @"Software\Classes\SystemFileAssociations\.wav\shell"
        };

        public static string GetDefaultInstallDir()
        {
            string existing = GetExistingInstallDir();
            if (!string.IsNullOrEmpty(existing))
                return existing;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, @"Programs\WingMultitrackSplitter");
        }

        public static string GetExistingInstallDir()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallRegKeyPath, false))
                {
                    if (key != null)
                    {
                        string loc = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(loc))
                            return loc;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public static bool IsAlreadyInstalled()
        {
            string dir = GetExistingInstallDir();
            return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "wing-split.exe"));
        }

        public static string GetStartMenuShortcutPath()
        {
            string startPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            return Path.Combine(startPrograms, "WING Multitrack Splitter.lnk");
        }

        public static void PerformInstall(SetupOptions opts, Action<string> onStep)
        {
            string targetDir = Path.GetFullPath(opts.InstallDir.Trim().Trim('"'));
            if (onStep != null) onStep("Creating installation folder...");
            Directory.CreateDirectory(targetDir);

            // Clean up any old rotated binaries in targetDir
            try
            {
                foreach (string oldFile in Directory.GetFiles(targetDir, "*.old_*.exe"))
                {
                    try { File.Delete(oldFile); } catch { }
                }
            }
            catch
            {
            }

            string exeDest = Path.Combine(targetDir, "wing-split.exe");
            string readmeDest = Path.Combine(targetDir, "README.md");
            string uninstDest = Path.Combine(targetDir, "uninstall.exe");

            if (onStep != null) onStep("Extracting wing-split.exe...");
            ExtractEmbeddedResourceSafe("wing-split.exe", exeDest);

            if (onStep != null) onStep("Extracting documentation...");
            ExtractEmbeddedResourceSafe("README.md", readmeDest);

            // Copy setup executable itself as uninstall.exe unless running directly from uninstDest
            string selfPath = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(Path.GetFullPath(selfPath), Path.GetFullPath(uninstDest), StringComparison.OrdinalIgnoreCase))
            {
                if (onStep != null) onStep("Creating uninstaller...");
                RotateIfLocked(uninstDest);
                File.Copy(selfPath, uninstDest, true);
            }

            if (opts.RegisterExplorerMenu)
            {
                if (onStep != null) onStep("Registering Windows Explorer right-click menu...");
                InstallExplorerContextMenu(exeDest);
            }
            else
            {
                RemoveExplorerContextMenu();
            }

            if (opts.AddToUserPath)
            {
                if (onStep != null) onStep("Adding wing-split to User PATH...");
                AddDirectoryToUserPath(targetDir);
            }

            if (opts.CreateStartMenuShortcut)
            {
                if (onStep != null) onStep("Creating Start Menu shortcut...");
                CreateStartMenuShortcut(exeDest, targetDir);
            }

            if (onStep != null) onStep("Registering in Windows Installed Apps...");
            RegisterUninstallerInWindows(targetDir, exeDest, uninstDest);

            BroadcastEnvironmentAndShellRefresh();
            if (onStep != null) onStep("Installation complete!");
        }

        public static void PerformUninstall(string explicitDir, Action<string> onStep)
        {
            string installDir = !string.IsNullOrWhiteSpace(explicitDir)
                ? explicitDir
                : GetExistingInstallDir();

            string selfPath = Assembly.GetExecutingAssembly().Location;
            if (string.IsNullOrWhiteSpace(installDir) && !string.IsNullOrEmpty(selfPath))
            {
                string selfDir = Path.GetDirectoryName(selfPath);
                if (File.Exists(Path.Combine(selfDir, "wing-split.exe")))
                {
                    installDir = selfDir;
                }
            }

            if (onStep != null) onStep("Removing Windows Explorer right-click menu...");
            RemoveExplorerContextMenu();

            if (!string.IsNullOrWhiteSpace(installDir))
            {
                if (onStep != null) onStep("Removing directory from User PATH...");
                RemoveDirectoryFromUserPath(installDir);
            }

            if (onStep != null) onStep("Removing Start Menu shortcut...");
            try
            {
                string lnk = GetStartMenuShortcutPath();
                if (File.Exists(lnk)) File.Delete(lnk);
            }
            catch
            {
            }

            if (onStep != null) onStep("Unregistering from Windows Installed Apps...");
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKeyPath, false);
            }
            catch
            {
            }

            BroadcastEnvironmentAndShellRefresh();

            if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            {
                if (onStep != null) onStep("Removing program files...");
                DeleteInstallDirectoryWithSelfCleanup(installDir, selfPath);
            }

            if (onStep != null) onStep("Uninstalled successfully.");
        }

        private static void ExtractEmbeddedResourceSafe(string resourceName, string destPath)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream res = asm.GetManifestResourceStream(resourceName))
            {
                if (res == null)
                    throw new InvalidOperationException("Missing embedded installer payload: " + resourceName);

                RotateIfLocked(destPath);
                using (FileStream fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    res.CopyTo(fs);
                }
            }
        }

        private static void RotateIfLocked(string filePath)
        {
            if (!File.Exists(filePath))
                return;

            try
            {
                File.Delete(filePath);
            }
            catch
            {
                // Windows allows renaming a currently running .exe on NTFS so the new version can be written cleanly
                string backup = filePath + ".old_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".exe";
                try { File.Move(filePath, backup); } catch { }
            }
        }

        private static void InstallExplorerContextMenu(string exePath)
        {
            string iconSpec = string.Format("\"{0}\",0", exePath);
            foreach (string root in ContextMenuRoots)
            {
                bool isFileTarget = root.IndexOf("SystemFileAssociations", StringComparison.OrdinalIgnoreCase) >= 0;
                string argPlaceholder = isFileTarget ? "\"%1\"" : "\"%V\"";

                WriteVerbKey(
                    root + @"\" + VerbPrimary,
                    "Split WING Session to WAV Tracks...",
                    iconSpec,
                    string.Format("\"{0}\" --explorer {1}", exePath, argPlaceholder));

                WriteVerbKey(
                    root + @"\" + VerbSkipSilent,
                    "Split WING Session (Skip Silent Channels)...",
                    iconSpec,
                    string.Format("\"{0}\" --explorer --skip-silent {1}", exePath, argPlaceholder));
            }
        }

        private static void WriteVerbKey(string subKeyPath, string text, string icon, string cmd)
        {
            using (RegistryKey vk = Registry.CurrentUser.CreateSubKey(subKeyPath))
            {
                if (vk == null) return;
                vk.SetValue(null, text, RegistryValueKind.String);
                vk.SetValue("MUIVerb", text, RegistryValueKind.String);
                vk.SetValue("Icon", icon, RegistryValueKind.String);
                using (RegistryKey ck = vk.CreateSubKey("command"))
                {
                    if (ck != null) ck.SetValue(null, cmd, RegistryValueKind.String);
                }
            }
        }

        private static void RemoveExplorerContextMenu()
        {
            foreach (string root in ContextMenuRoots)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(root + @"\" + VerbPrimary, false); } catch { }
                try { Registry.CurrentUser.DeleteSubKeyTree(root + @"\" + VerbSkipSilent, false); } catch { }
            }
        }

        private static void AddDirectoryToUserPath(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            using (RegistryKey env = Registry.CurrentUser.OpenSubKey("Environment", true))
            {
                if (env == null) return;
                string current = (env.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "";
                string[] parts = current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string p in parts)
                {
                    if (string.Equals(p.Trim().TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        return;
                }
                string updated = string.IsNullOrWhiteSpace(current)
                    ? dir
                    : current.TrimEnd(';') + ";" + dir;
                env.SetValue("Path", updated, RegistryValueKind.ExpandString);
            }
        }

        private static void RemoveDirectoryFromUserPath(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            using (RegistryKey env = Registry.CurrentUser.OpenSubKey("Environment", true))
            {
                if (env == null) return;
                string current = (env.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "";
                string[] parts = current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                List<string> kept = new List<string>();
                bool changed = false;
                foreach (string p in parts)
                {
                    if (string.Equals(p.Trim().TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        changed = true;
                        continue;
                    }
                    kept.Add(p);
                }
                if (changed)
                {
                    env.SetValue("Path", string.Join(";", kept.ToArray()), RegistryValueKind.ExpandString);
                }
            }
        }

        private static void CreateStartMenuShortcut(string exePath, string installDir)
        {
            try
            {
                string lnkPath = GetStartMenuShortcutPath();
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Type scType = shortcut.GetType();

                // Open cmd prompt showing wing-split --help ready for interactive CLI use
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\cmd.exe") });
                scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { string.Format("/k \"\"{0}\" --help\"", exePath) });
                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { exePath + ",0" });
                scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "Split Behringer WING / WING Rack multitrack sessions to synchronized DAW WAV files" });
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch
            {
            }
        }

        private static void RegisterUninstallerInWindows(string installDir, string exePath, string uninstPath)
        {
            long totalBytes = 0;
            try
            {
                foreach (string f in Directory.GetFiles(installDir))
                    totalBytes += new FileInfo(f).Length;
            }
            catch
            {
            }
            int sizeKb = Math.Max(64, (int)(totalBytes / 1024));

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallRegKeyPath))
            {
                if (key == null) return;
                key.SetValue("DisplayName", AppName, RegistryValueKind.String);
                key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                key.SetValue("Publisher", Publisher, RegistryValueKind.String);
                key.SetValue("DisplayIcon", exePath + ",0", RegistryValueKind.String);
                key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
                key.SetValue("UninstallString", string.Format("\"{0}\" --uninstall", uninstPath), RegistryValueKind.String);
                key.SetValue("QuietUninstallString", string.Format("\"{0}\" --uninstall --silent", uninstPath), RegistryValueKind.String);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
            }
        }

        private static void DeleteInstallDirectoryWithSelfCleanup(string installDir, string selfPath)
        {
            // Delete non-locked files immediately
            string[] knownFiles = { "wing-split.exe", "README.md", "uninstall.exe" };
            foreach (string fn in knownFiles)
            {
                string fp = Path.Combine(installDir, fn);
                if (!string.Equals(Path.GetFullPath(fp), Path.GetFullPath(selfPath ?? ""), StringComparison.OrdinalIgnoreCase))
                {
                    try { if (File.Exists(fp)) File.Delete(fp); } catch { }
                }
            }

            try
            {
                foreach (string old in Directory.GetFiles(installDir, "*.old_*.exe"))
                {
                    try { File.Delete(old); } catch { }
                }
            }
            catch
            {
            }

            // If running from inside installDir (e.g. uninstall.exe), spawn a short background cmd to delete self & folder after exit
            bool runningInsideInstallDir = !string.IsNullOrEmpty(selfPath) &&
                Path.GetFullPath(selfPath).StartsWith(Path.GetFullPath(installDir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

            if (runningInsideInstallDir)
            {
                try
                {
                    // Pass paths via environment variables rather than command-line string interpolation to prevent shell metacharacter injection
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c ping 127.0.0.1 -n 2 >nul & del /f /q \"%WING_UNINST_EXE%\" >nul 2>&1 & rmdir \"%WING_UNINST_DIR%\" >nul 2>&1",
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    psi.EnvironmentVariables["WING_UNINST_EXE"] = Path.GetFullPath(selfPath);
                    psi.EnvironmentVariables["WING_UNINST_DIR"] = Path.GetFullPath(installDir);
                    Process.Start(psi);
                }
                catch
                {
                }
            }
            else
            {
                try
                {
                    string uninst = Path.Combine(installDir, "uninstall.exe");
                    if (File.Exists(uninst)) File.Delete(uninst);
                    if (Directory.GetFiles(installDir).Length == 0 && Directory.GetDirectories(installDir).Length == 0)
                    {
                        Directory.Delete(installDir, false);
                    }
                }
                catch
                {
                }
            }
        }

        private static void BroadcastEnvironmentAndShellRefresh()
        {
            try
            {
                SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
            }
            catch
            {
            }
            try
            {
                IntPtr result;
                SendMessageTimeout(
                    new IntPtr(0xFFFF), // HWND_BROADCAST
                    0x001A,             // WM_SETTINGCHANGE
                    IntPtr.Zero,
                    "Environment",
                    0x0002,             // SMTO_ABORTIFHUNG
                    1000,
                    out result);
            }
            catch
            {
            }
        }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);
    }

    internal sealed class SetupWizardForm : Form
    {
        private readonly TextBox _txtDir;
        private readonly Button _btnBrowse;
        private readonly CheckBox _chkExplorer;
        private readonly CheckBox _chkPath;
        private readonly CheckBox _chkShortcut;
        private readonly Label _lblStatus;
        private readonly ProgressBar _progress;
        private readonly Button _btnInstall;
        private readonly Button _btnUninstall;
        private readonly Button _btnCancel;
        private Icon _appIcon;
        private bool _completed;

        public SetupWizardForm(SetupOptions initial)
        {
            LoadEmbeddedIcon();

            Text = InstallerEngine.AppName + " Setup";
            if (_appIcon != null) Icon = _appIcon;
            ClientSize = new Size(560, 425);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(248, 250, 252);
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            bool alreadyInstalled = InstallerEngine.IsAlreadyInstalled();

            // Top Header Banner
            Panel header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 86,
                BackColor = Color.FromArgb(22, 29, 42)
            };
            header.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (LinearGradientBrush br = new LinearGradientBrush(
                    header.ClientRectangle,
                    Color.FromArgb(20, 28, 42),
                    Color.FromArgb(30, 43, 64),
                    LinearGradientMode.Horizontal))
                {
                    e.Graphics.FillRectangle(br, header.ClientRectangle);
                }
                if (_appIcon != null)
                {
                    using (Bitmap bmp = new Icon(_appIcon, new Size(48, 48)).ToBitmap())
                    {
                        e.Graphics.DrawImage(bmp, new Rectangle(22, 19, 48, 48));
                    }
                }
                using (Font fTitle = new Font("Segoe UI Semibold", 13.5f, FontStyle.Bold))
                using (Font fSub = new Font("Segoe UI", 9.0f, FontStyle.Regular))
                using (Brush bWhite = new SolidBrush(Color.White))
                using (Brush bCyan = new SolidBrush(Color.FromArgb(80, 216, 245)))
                {
                    e.Graphics.DrawString("Behringer WING Multitrack Splitter", fTitle, bWhite, new PointF(82, 18));
                    e.Graphics.DrawString("Split WING-LIVE SD sessions into synchronized DAW WAV stems  •  v" + InstallerEngine.AppVersion,
                        fSub, bCyan, new PointF(83, 47));
                }
            };
            Controls.Add(header);

            // Install Folder Section
            Label lblDir = new Label
            {
                Text = "Destination folder:",
                Location = new Point(24, 104),
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59)
            };
            Controls.Add(lblDir);

            _txtDir = new TextBox
            {
                Text = initial.InstallDir,
                Location = new Point(24, 128),
                Size = new Size(418, 26),
                Font = new Font("Segoe UI", 9.5f)
            };
            Controls.Add(_txtDir);

            _btnBrowse = new Button
            {
                Text = "Browse...",
                Location = new Point(450, 126),
                Size = new Size(86, 28),
                FlatStyle = FlatStyle.System
            };
            _btnBrowse.Click += OnBrowseClicked;
            Controls.Add(_btnBrowse);

            // Options Group
            Label lblOpts = new Label
            {
                Text = "Integration options:",
                Location = new Point(24, 172),
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59)
            };
            Controls.Add(lblOpts);

            _chkExplorer = new CheckBox
            {
                Text = "Add \"Split WING Session to WAV Tracks...\" to Windows Explorer right-click menu",
                Checked = initial.RegisterExplorerMenu,
                Location = new Point(28, 198),
                Size = new Size(510, 24),
                ForeColor = Color.FromArgb(30, 41, 59)
            };
            Controls.Add(_chkExplorer);

            _chkPath = new CheckBox
            {
                Text = "Add 'wing-split' command to User PATH (run from PowerShell / Command Prompt)",
                Checked = initial.AddToUserPath,
                Location = new Point(28, 226),
                Size = new Size(510, 24),
                ForeColor = Color.FromArgb(30, 41, 59)
            };
            Controls.Add(_chkPath);

            _chkShortcut = new CheckBox
            {
                Text = "Create Start Menu shortcut",
                Checked = initial.CreateStartMenuShortcut,
                Location = new Point(28, 254),
                Size = new Size(510, 24),
                ForeColor = Color.FromArgb(30, 41, 59)
            };
            Controls.Add(_chkShortcut);

            Label lblHint = new Label
            {
                Text = "Installs for your Windows user account without requiring Administrator rights.\nYou can uninstall anytime via Windows Settings → Apps → Installed apps.",
                Location = new Point(26, 290),
                Size = new Size(510, 38),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(100, 116, 139)
            };
            Controls.Add(lblHint);

            _progress = new ProgressBar
            {
                Location = new Point(24, 336),
                Size = new Size(512, 10),
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Visible = false
            };
            Controls.Add(_progress);

            _lblStatus = new Label
            {
                Text = alreadyInstalled ? "Existing installation detected — click Update / Reinstall or Uninstall." : "",
                Location = new Point(24, 349),
                Size = new Size(512, 22),
                Font = new Font("Segoe UI", 8.75f),
                ForeColor = Color.FromArgb(15, 118, 110)
            };
            Controls.Add(_lblStatus);

            // Bottom Divider & Action Bar
            Panel footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                BackColor = Color.FromArgb(241, 245, 249)
            };
            footer.Paint += (s, e) =>
            {
                using (Pen p = new Pen(Color.FromArgb(226, 232, 240)))
                {
                    e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
                }
            };

            _btnUninstall = new Button
            {
                Text = "Uninstall",
                Location = new Point(24, 11),
                Size = new Size(96, 31),
                Visible = alreadyInstalled,
                FlatStyle = FlatStyle.System
            };
            _btnUninstall.Click += OnUninstallClicked;
            footer.Controls.Add(_btnUninstall);

            _btnInstall = new Button
            {
                Text = alreadyInstalled ? "Update / Reinstall" : "Install",
                Location = new Point(316, 11),
                Size = new Size(124, 31),
                FlatStyle = FlatStyle.System
            };
            _btnInstall.Click += OnInstallClicked;
            footer.Controls.Add(_btnInstall);

            _btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(448, 11),
                Size = new Size(88, 31),
                FlatStyle = FlatStyle.System
            };
            _btnCancel.Click += (s, e) => Close();
            footer.Controls.Add(_btnCancel);

            Controls.Add(footer);
            AcceptButton = _btnInstall;
            CancelButton = _btnCancel;
        }

        private void LoadEmbeddedIcon()
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("wing-split.ico"))
                {
                    if (s != null) _appIcon = new Icon(s);
                }
            }
            catch
            {
            }
        }

        private void OnBrowseClicked(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Choose installation folder for Behringer WING Multitrack Splitter";
                dlg.ShowNewFolderButton = true;
                if (Directory.Exists(_txtDir.Text))
                    dlg.SelectedPath = _txtDir.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string picked = dlg.SelectedPath;
                    if (!picked.EndsWith("WingMultitrackSplitter", StringComparison.OrdinalIgnoreCase))
                        picked = Path.Combine(picked, "WingMultitrackSplitter");
                    _txtDir.Text = picked;
                }
            }
        }

        private void OnInstallClicked(object sender, EventArgs e)
        {
            if (_completed)
            {
                Close();
                return;
            }

            if (string.IsNullOrWhiteSpace(_txtDir.Text))
            {
                MessageBox.Show(this, "Please select a valid installation folder.", "Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SetInputsEnabled(false);
            _progress.Visible = true;
            _progress.Value = 15;

            SetupOptions opts = new SetupOptions
            {
                InstallDir = _txtDir.Text.Trim(),
                RegisterExplorerMenu = _chkExplorer.Checked,
                AddToUserPath = _chkPath.Checked,
                CreateStartMenuShortcut = _chkShortcut.Checked
            };

            try
            {
                int stepVal = 15;
                InstallerEngine.PerformInstall(opts, msg =>
                {
                    stepVal = Math.Min(100, stepVal + 15);
                    _progress.Value = stepVal;
                    _lblStatus.ForeColor = Color.FromArgb(15, 118, 110);
                    _lblStatus.Text = msg;
                    Application.DoEvents();
                });

                _progress.Value = 100;
                _completed = true;
                _btnInstall.Enabled = true;
                _btnInstall.Text = "Finish";
                _btnCancel.Visible = false;
                _btnInstall.Location = new Point(412, 11);

                MessageBox.Show(
                    this,
                    "Behringer WING Multitrack Splitter has been installed!\n\n" +
                    "• In File Explorer: Right-click any WING session folder (on Windows 11, hold Shift + Right-Click or click 'Show more options') and select:\n" +
                    "  \"Split WING Session to WAV Tracks...\"\n\n" +
                    "• In PowerShell / Command Prompt: Run 'wing-split --help'",
                    "Installation Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                _lblStatus.ForeColor = Color.Firebrick;
                _lblStatus.Text = "Error: " + ex.Message;
                SetInputsEnabled(true);
                MessageBox.Show(this, "Installation failed:\n\n" + ex.Message, "Setup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnUninstallClicked(object sender, EventArgs e)
        {
            DialogResult confirm = MessageBox.Show(
                this,
                "Remove Behringer WING Multitrack Splitter, its Windows Explorer right-click menu entries, and User PATH setting?",
                "Confirm Uninstall",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes)
                return;

            try
            {
                SetInputsEnabled(false);
                _progress.Visible = true;
                _progress.Value = 40;
                InstallerEngine.PerformUninstall(_txtDir.Text.Trim(), msg =>
                {
                    _lblStatus.Text = msg;
                    Application.DoEvents();
                });
                _progress.Value = 100;
                MessageBox.Show(this, "Behringer WING Multitrack Splitter was completely removed.", "Uninstalled", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            }
            catch (Exception ex)
            {
                SetInputsEnabled(true);
                MessageBox.Show(this, "Uninstall error:\n\n" + ex.Message, "Uninstall Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SetInputsEnabled(bool enabled)
        {
            _txtDir.Enabled = enabled;
            _btnBrowse.Enabled = enabled;
            _chkExplorer.Enabled = enabled;
            _chkPath.Enabled = enabled;
            _chkShortcut.Enabled = enabled;
            _btnInstall.Enabled = enabled;
            _btnUninstall.Enabled = enabled;
        }
    }

    internal static class InstallerProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            TryEnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            SetupOptions opts = ParseArgs(args);

            if (opts.UninstallMode)
            {
                if (!opts.Silent)
                {
                    DialogResult res = MessageBox.Show(
                        "Are you sure you want to uninstall " + InstallerEngine.AppName + " from your computer?",
                        "Uninstall " + InstallerEngine.AppName,
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (res != DialogResult.Yes)
                        return 0;
                }

                try
                {
                    InstallerEngine.PerformUninstall(opts.InstallDir, null);
                    if (!opts.Silent)
                    {
                        MessageBox.Show(
                            InstallerEngine.AppName + " has been uninstalled.",
                            "Uninstall Complete",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    if (!opts.Silent)
                    {
                        MessageBox.Show("Uninstall failed:\n\n" + ex.Message, "Uninstall Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    return 1;
                }
            }

            if (opts.Silent)
            {
                try
                {
                    InstallerEngine.PerformInstall(opts, null);
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            Application.Run(new SetupWizardForm(opts));
            return 0;
        }

        private static SetupOptions ParseArgs(string[] args)
        {
            SetupOptions opts = new SetupOptions
            {
                InstallDir = InstallerEngine.GetDefaultInstallDir()
            };

            // Auto-enter uninstall mode if executed as uninstall.exe
            try
            {
                string exeName = Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location) ?? "";
                if (exeName.StartsWith("uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    opts.UninstallMode = true;
                }
            }
            catch
            {
            }

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = (args[i] ?? "").Trim();
                    switch (a.ToLowerInvariant())
                    {
                        case "--uninstall":
                        case "/uninstall":
                        case "/u":
                            opts.UninstallMode = true;
                            break;

                        case "--silent":
                        case "--quiet":
                        case "/s":
                        case "/silent":
                        case "/verysilent":
                        case "/quiet":
                        case "/qn":
                            opts.Silent = true;
                            break;

                        case "--dir":
                        case "/d":
                            if (i + 1 < args.Length)
                            {
                                opts.InstallDir = args[++i];
                            }
                            break;

                        case "--no-explorer":
                            opts.RegisterExplorerMenu = false;
                            break;

                        case "--no-path":
                            opts.AddToUserPath = false;
                            break;

                        case "--no-shortcut":
                            opts.CreateStartMenuShortcut = false;
                            break;
                    }
                }
            }

            return opts;
        }

        private static void TryEnableDpiAwareness()
        {
            try { SetProcessDPIAware(); } catch { }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }
}
