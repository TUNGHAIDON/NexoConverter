// Nexo Converter installer (Setup.exe). The self-contained app (NexoConverter.exe, .NET runtime included),
// Uninstall.exe and the logo are embedded as resources, so the target PC needs nothing else.
// Per-user install (no admin / UAC prompt): %LOCALAPPDATA%\Programs\Nexo Converter, Start-menu and desktop
// shortcuts, an entry in Settings > Apps (HKCU ...\Uninstall\NexoConverter).
// Command line: /S (silent)  /D=<folder>  /NOSHORTCUT (no desktop shortcut)  /NOLAUNCH
//   /UPDATE  used by the app's self-updater together with /S: installs silently (implies /S), keeps the desktop
//            shortcut choice of the existing install, then starts the installed NexoConverter.exe again
//            (unless /NOLAUNCH). Exit codes: 0 ok, 1 install error, 2 not 64-bit, 3 app could not be closed.
// Files the installer writes into the install folder are recorded in files.lst; on the next install, files from
// that list (and known leftovers of older installers) that the new version no longer ships are deleted. Nothing
// else in the folder, and never %APPDATA%\NexoConverter (settings/history), is touched.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NexoConverterInstaller
{
    internal static class SetupProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool silent = false, noDesktop = false, noLaunch = false, update = false;
            string dir = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i], u = a.ToUpperInvariant();
                if (u == "/S" || u == "/SILENT" || u == "/VERYSILENT") silent = true;
                else if (u == "/UPDATE") { update = true; silent = true; }
                else if (u == "/NOSHORTCUT") noDesktop = true;
                else if (u == "/NOLAUNCH") noLaunch = true;
                else if (u.StartsWith("/D="))
                {
                    // like NSIS: /D= is the last option and its path may contain unquoted spaces
                    dir = string.Join(" ", args, i, args.Length - i).Substring(3).Trim().Trim('"');
                    break;
                }
            }
            if (!Environment.Is64BitOperatingSystem)
            {
                if (!silent) MessageBox.Show(L.T("Nexo Converter cần Windows 64-bit.", "Nexo Converter needs 64-bit Windows."),
                    Product.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 2;
            }
            if (dir == null) dir = Sys.InstalledDir() ?? Product.DefaultDir;

            if (silent)
            {
                try
                {
                    dir = Path.GetFullPath(dir);
                    // an update keeps the user's earlier choice about the desktop shortcut
                    bool desktop = !noDesktop;
                    if (update && Sys.InstalledDir() != null && !File.Exists(Product.DesktopLink)) desktop = false;
                    if (!Sys.CloseRunningApp(dir)) { Sys.Log("the running app could not be closed"); return 3; }
                    Installer.Install(dir, true, desktop, null);
                    Sys.Log("installed " + Installer.PayloadVersion);
                    if (update && !noLaunch) Installer.Launch(dir);
                    return 0;
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine(e.Message);
                    Sys.Log("install failed: " + e);
                    // the old version is still there: open it again instead of leaving the user with nothing
                    if (update && !noLaunch) Installer.Launch(dir);
                    return 1;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(dir, !noLaunch));
            return 0;
        }
    }

    internal static class Installer
    {
        public static Stream Resource(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        }

        public static string PayloadVersion
        {
            get
            {
                object[] a = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                return a.Length > 0 ? ((AssemblyInformationalVersionAttribute)a[0]).InformationalVersion : "1.0.0";
            }
        }

        /// <summary>Copies the payload, creates shortcuts and the Apps entry. progress(0..100) may be null.</summary>
        public static void Install(string dir, bool startMenu, bool desktop, Action<int, string> progress)
        {
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, Product.ExeName);
            string tmp = exe + ".new";
            Report(progress, 2, L.T("Đang chép chương trình…", "Copying program files…"));
            using (Stream src = Resource("payload.NexoConverter.exe"))
            using (FileStream dst = File.Create(tmp))
            {
                byte[] buf = new byte[1 << 20];
                long total = src.Length, done = 0;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    dst.Write(buf, 0, n);
                    done += n;
                    Report(progress, 2 + (int)(85 * done / Math.Max(1, total)), null);
                }
            }
            ReplaceFile(tmp, exe);

            Report(progress, 88, L.T("Đang tạo trình gỡ cài đặt…", "Creating uninstaller…"));
            string un = Path.Combine(dir, Product.UninstallExe);
            using (Stream src = Resource("payload.Uninstall.exe"))
            using (FileStream dst = File.Create(un))
                src.CopyTo(dst);

            RemoveLeftovers(dir);
            WriteManifest(dir);

            Report(progress, 92, L.T("Đang tạo lối tắt…", "Creating shortcuts…"));
            string desc = L.T("Chuyển ItemsAdder / Oraxen / resource pack sang Nexo", "Convert ItemsAdder / Oraxen / resource packs to Nexo");
            if (startMenu) Sys.CreateShortcut(Product.StartMenuLink, exe, dir, desc); else Sys.TryDelete(Product.StartMenuLink);
            if (desktop) Sys.CreateShortcut(Product.DesktopLink, exe, dir, desc); else Sys.TryDelete(Product.DesktopLink);

            Report(progress, 96, L.T("Đang đăng ký với Windows…", "Registering with Windows…"));
            long kb = 0;
            foreach (string f in Directory.GetFiles(dir)) kb += new FileInfo(f).Length / 1024;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Product.RegKey))
            {
                k.SetValue("DisplayName", Product.Name);
                k.SetValue("DisplayVersion", PayloadVersion);
                k.SetValue("Publisher", Product.Publisher);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + un + "\"");
                k.SetValue("QuietUninstallString", "\"" + un + "\" /S");
                k.SetValue("URLInfoAbout", Product.Url);
                k.SetValue("HelpLink", Product.Url);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            Report(progress, 100, L.T("Hoàn tất", "Done"));
        }

        /// <summary>Moves the new exe over the old one. Windows (or an antivirus) can hold the exe for some seconds after the
        /// app has exited, so it is tried for 30 seconds.</summary>
        private static void ReplaceFile(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(from, to);
                    return;
                }
                catch (Exception e)
                {
                    if (!(e is IOException || e is UnauthorizedAccessException) || i >= 60) throw;
                    if (i == 0) Sys.Log("waiting for the old exe: " + e.Message);
                    Thread.Sleep(500);
                }
            }
        }

        /// <summary>Files (names relative to the install folder) that this version of the installer writes there.</summary>
        public static readonly string[] OwnedFiles = { Product.ExeName, Product.UninstallExe, Product.FileList };

        /// <summary>Files older installers wrote (or left behind when interrupted) that no files.lst records.</summary>
        private static readonly string[] LegacyFiles = { Product.ExeName + ".new" };

        /// <summary>Deletes files recorded by the previous install (files.lst) or known legacy leftovers that this
        /// version no longer ships. Only plain relative names inside <paramref name="dir"/> are accepted.</summary>
        private static void RemoveLeftovers(string dir)
        {
            System.Collections.Generic.List<string> old = new System.Collections.Generic.List<string>(LegacyFiles);
            string list = Path.Combine(dir, Product.FileList);
            try { if (File.Exists(list)) old.AddRange(File.ReadAllLines(list)); } catch { }
            string root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            foreach (string raw in old)
            {
                string name = raw.Trim();
                if (name.Length == 0) continue;
                string full;
                try
                {
                    if (Path.IsPathRooted(name)) continue;
                    full = Path.GetFullPath(Path.Combine(root, name));
                }
                catch { continue; }
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                bool owned = false;
                foreach (string o in OwnedFiles)
                    if (string.Equals(full, Path.Combine(root, o), StringComparison.OrdinalIgnoreCase)) owned = true;
                if (!owned) Sys.TryDelete(full);
            }
        }

        private static void WriteManifest(string dir)
        {
            try { File.WriteAllLines(Path.Combine(dir, Product.FileList), OwnedFiles); } catch { }
        }

        /// <summary>Starts the installed app (used after a silent /UPDATE). The setup runs as the same, non-elevated
        /// user that started it from the app, and the install is per-user, so a plain start is enough.</summary>
        public static void Launch(string dir)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(dir, Product.ExeName))
                { UseShellExecute = true, WorkingDirectory = dir });
            }
            catch (Exception e) { Sys.Log("could not start the app: " + e.Message); }
        }

        private static void Report(Action<int, string> p, int pct, string text)
        {
            if (p != null) p(pct, text);
        }
    }

    // ------------------------------------------------------------------------------------------------ UI

    internal sealed class SetupForm : Form
    {
        private static readonly Color Purple = Color.FromArgb(0x6A, 0x55, 0xEE);
        private static readonly Color PurpleDark = Color.FromArgb(0x58, 0x42, 0xE0);
        private static readonly Color PurpleLight = Color.FromArgb(0x93, 0x86, 0xFE);

        private readonly Panel _pageOptions = new Panel(), _pageProgress = new Panel(), _pageDone = new Panel();
        private readonly TextBox _dir = new TextBox();
        private readonly CheckBox _startMenu = new CheckBox(), _desktop = new CheckBox(), _launch = new CheckBox();
        private readonly ProgressBar _bar = new ProgressBar();
        private readonly Label _status = new Label(), _doneText = new Label();
        private readonly Button _next = new Button(), _cancel = new Button();
        private readonly Image _logo;
        private int _page;
        private bool _busy;

        public SetupForm(string dir, bool launch)
        {
            Text = L.T("Cài đặt ", "Setup - ") + Product.Name + " " + Installer.PayloadVersion;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(600, 420);
            Font = new Font("Segoe UI", 9.75F);
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }
            using (Stream s = Installer.Resource("payload.logo.png")) _logo = s == null ? null : Image.FromStream(s);

            // header
            Panel header = new Panel { Dock = DockStyle.Top, Height = 110 };
            header.Paint += PaintHeader;
            Controls.Add(header);

            // footer
            Panel footer = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.FromArgb(0xF6, 0xF5, 0xFC) };
            footer.Paint += (s, e) => e.Graphics.DrawLine(new Pen(Color.FromArgb(0xE4, 0xE2, 0xF2)), 0, 0, footer.Width, 0);
            Controls.Add(footer);
            StyleButton(_next, true);
            StyleButton(_cancel, false);
            _next.Text = L.T("Cài đặt", "Install");
            _cancel.Text = L.T("Huỷ", "Cancel");
            _next.SetBounds(600 - 24 - 130, 12, 130, 34);
            _cancel.SetBounds(600 - 24 - 130 - 10 - 100, 12, 100, 34);
            _next.Anchor = _cancel.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            _next.Click += OnNext;
            _cancel.Click += (s, e) => Close();
            footer.Controls.Add(_next);
            footer.Controls.Add(_cancel);
            LinkLabel yt = new LinkLabel { Text = L.T("Ủng hộ tác giả: Tùng Hài Dón", "Support the author: Tùng Hài Dón"), AutoSize = true, Location = new Point(24, 20), LinkColor = Purple, ActiveLinkColor = PurpleDark };
            yt.LinkClicked += (s, e) => Sys.OpenUrl(Product.Url);
            footer.Controls.Add(yt);

            // pages
            foreach (Panel p in new[] { _pageOptions, _pageProgress, _pageDone })
            {
                p.SetBounds(0, 110, 600, 420 - 110 - 58);
                p.Padding = new Padding(28, 20, 28, 10);
                Controls.Add(p);
                p.BringToFront();
            }
            BuildOptions(dir, launch);
            BuildProgress();
            BuildDone();
            ShowPage(0);
            AcceptButton = _next;
            CancelButton = _cancel;
        }

        private void PaintHeader(object sender, PaintEventArgs e)
        {
            Panel p = (Panel)sender;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (LinearGradientBrush b = new LinearGradientBrush(p.ClientRectangle, PurpleLight, PurpleDark, 20f))
                g.FillRectangle(b, p.ClientRectangle);
            float sc = DeviceDpi / 96f;
            if (_logo != null) g.DrawImage(_logo, 24 * sc, 19 * sc, 72 * sc, 72 * sc);
            using (Font f1 = new Font("Segoe UI Semibold", 17F))
            using (Font f2 = new Font("Segoe UI", 10F))
            {
                g.DrawString(Product.Name, f1, Brushes.White, 110 * sc, 24 * sc);
                string sub = L.T("Phiên bản ", "Version ") + Installer.PayloadVersion + "  ·  " + L.T("Tác giả: ", "Author: ") + Product.Publisher;
                using (SolidBrush w = new SolidBrush(Color.FromArgb(225, 255, 255, 255)))
                    g.DrawString(sub, f2, w, 112 * sc, 62 * sc);
            }
        }

        private static void StyleButton(Button b, bool primary)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(0xD0, 0xCC, 0xEC);
            b.BackColor = primary ? Purple : Color.White;
            b.ForeColor = primary ? Color.White : Color.FromArgb(0x30, 0x2C, 0x48);
            b.Font = new Font("Segoe UI Semibold", 9.75F);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
        }

        private Label AddLabel(Panel p, string text, int x, int y, int w, int h, bool bold)
        {
            Label l = new Label { Text = text, AutoSize = false, Location = new Point(x, y), Size = new Size(w, h) };
            if (bold) l.Font = new Font("Segoe UI Semibold", 11F);
            l.ForeColor = Color.FromArgb(0x26, 0x23, 0x3A);
            p.Controls.Add(l);
            return l;
        }

        private void BuildOptions(string dir, bool launch)
        {
            Panel p = _pageOptions;
            string old = Sys.InstalledVersion();
            string intro = old == null
                ? L.T("Chương trình sẽ được cài cho tài khoản Windows hiện tại, không cần quyền quản trị và không cần cài thêm .NET hay phần mềm nào khác.",
                      "The program is installed for the current Windows account. No administrator rights, .NET or other software required.")
                : L.T("Đã có phiên bản " + old + " trên máy. Bộ cài sẽ cập nhật lên " + Installer.PayloadVersion + ", cài đặt và lịch sử của bạn được giữ nguyên.",
                      "Version " + old + " is installed. Setup will update it to " + Installer.PayloadVersion + "; your settings and history are kept.");
            AddLabel(p, L.T("Sẵn sàng cài đặt", "Ready to install"), 28, 16, 540, 26, true);
            AddLabel(p, intro, 28, 44, 540, 40, false).ForeColor = Color.FromArgb(0x5C, 0x58, 0x74);

            AddLabel(p, L.T("Thư mục cài đặt", "Install folder"), 28, 92, 300, 20, false);
            _dir.Text = dir;
            _dir.SetBounds(28, 114, 440, 26);
            p.Controls.Add(_dir);
            Button browse = new Button { Text = L.T("Duyệt…", "Browse…") };
            StyleButton(browse, false);
            browse.SetBounds(476, 112, 92, 29);
            browse.Click += (s, e) =>
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = L.T("Chọn thư mục cài đặt", "Choose the install folder");
                    if (Directory.Exists(_dir.Text)) d.SelectedPath = _dir.Text;
                    if (d.ShowDialog(this) == DialogResult.OK)
                        _dir.Text = d.SelectedPath.TrimEnd('\\').EndsWith(Product.Name, StringComparison.OrdinalIgnoreCase)
                            ? d.SelectedPath : Path.Combine(d.SelectedPath, Product.Name);
                }
            };
            p.Controls.Add(browse);

            int y = 154;
            foreach (CheckBox c in new[] { _startMenu, _desktop, _launch })
            {
                c.AutoSize = true;
                c.Location = new Point(28, y);
                c.Checked = true;
                p.Controls.Add(c);
                y += 28;
            }
            _startMenu.Text = L.T("Tạo lối tắt trong menu Start", "Create a Start menu shortcut");
            _desktop.Text = L.T("Tạo lối tắt ngoài Desktop", "Create a desktop shortcut");
            _launch.Text = L.T("Mở Nexo Converter sau khi cài xong", "Launch Nexo Converter when finished");
            _launch.Checked = launch;
        }

        private void BuildProgress()
        {
            Panel p = _pageProgress;
            AddLabel(p, L.T("Đang cài đặt…", "Installing…"), 28, 16, 540, 26, true);
            _status.SetBounds(28, 56, 540, 22);
            _status.ForeColor = Color.FromArgb(0x5C, 0x58, 0x74);
            p.Controls.Add(_status);
            _bar.SetBounds(28, 86, 540, 18);
            _bar.Style = ProgressBarStyle.Continuous;
            p.Controls.Add(_bar);
        }

        private void BuildDone()
        {
            Panel p = _pageDone;
            AddLabel(p, L.T("Cài đặt hoàn tất", "Installation complete"), 28, 16, 540, 26, true);
            _doneText.SetBounds(28, 50, 540, 120);
            _doneText.ForeColor = Color.FromArgb(0x5C, 0x58, 0x74);
            p.Controls.Add(_doneText);
        }

        private void ShowPage(int i)
        {
            _page = i;
            _pageOptions.Visible = i == 0;
            _pageProgress.Visible = i == 1;
            _pageDone.Visible = i == 2;
            _next.Text = i == 2 ? L.T("Hoàn tất", "Finish") : L.T("Cài đặt", "Install");
            _next.Enabled = i != 1;
            _cancel.Visible = i == 0;
        }

        private void OnNext(object sender, EventArgs e)
        {
            if (_page == 2)
            {
                if (_launch.Checked)
                {
                    string exe = Path.Combine(_dir.Text.Trim(), Product.ExeName);
                    try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = _dir.Text.Trim() }); } catch { }
                }
                Close();
                return;
            }
            string dir = _dir.Text.Trim();
            try { dir = Path.GetFullPath(dir); }
            catch
            {
                MessageBox.Show(this, L.T("Thư mục cài đặt không hợp lệ.", "The install folder is not valid."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _dir.Text = dir;
            if (Sys.IsAppRunning(dir))
            {
                DialogResult r = MessageBox.Show(this,
                    L.T("Nexo Converter đang mở. Đóng chương trình để tiếp tục cài đặt?", "Nexo Converter is running. Close it and continue?"),
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (r != DialogResult.OK) return;
                if (!Sys.CloseRunningApp(dir))
                {
                    MessageBox.Show(this, L.T("Không đóng được Nexo Converter. Hãy tự đóng rồi thử lại.", "Could not close Nexo Converter. Close it and try again."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            ShowPage(1);
            _busy = true;
            bool sm = _startMenu.Checked, dt = _desktop.Checked;
            BackgroundWorker w = new BackgroundWorker { WorkerReportsProgress = true };
            w.DoWork += (s, a) => Installer.Install(dir, sm, dt, (pct, text) => w.ReportProgress(pct, text));
            w.ProgressChanged += (s, a) =>
            {
                _bar.Value = Math.Max(0, Math.Min(100, a.ProgressPercentage));
                if (a.UserState is string) _status.Text = (string)a.UserState;
            };
            w.RunWorkerCompleted += (s, a) =>
            {
                _busy = false;
                if (a.Error != null)
                {
                    MessageBox.Show(this, L.T("Cài đặt thất bại: ", "Setup failed: ") + a.Error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    ShowPage(0);
                    return;
                }
                _doneText.Text = L.T(
                    "Nexo Converter " + Installer.PayloadVersion + " đã được cài vào:\n" + dir + "\n\nMở chương trình từ menu Start" + (dt ? " hoặc lối tắt ngoài Desktop" : "") +
                    ".\nGỡ cài đặt: Cài đặt Windows › Ứng dụng › Nexo Converter.",
                    "Nexo Converter " + Installer.PayloadVersion + " was installed to:\n" + dir + "\n\nStart it from the Start menu" + (dt ? " or the desktop shortcut" : "") +
                    ".\nTo uninstall: Windows Settings › Apps › Nexo Converter.");
                ShowPage(2);
            };
            w.RunWorkerAsync();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }
    }
}
