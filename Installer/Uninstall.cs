// Nexo Converter uninstaller (Uninstall.exe, copied into the install folder by Setup.exe and registered as the
// UninstallString of HKCU ...\Uninstall\NexoConverter, so Windows Settings > Apps can remove the program).
// /S = silent (keeps settings/history). Deletes itself after exit through a short cmd.exe delay.
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NexoConverterInstaller
{
    internal static class UninstallProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool silent = false;
            foreach (string a in args)
            {
                string u = a.ToUpperInvariant();
                if (u == "/S" || u == "/SILENT" || u == "/VERYSILENT") silent = true;
            }
            Application.EnableVisualStyles();
            string dir = Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath));
            string title = L.T("Gỡ cài đặt ", "Uninstall ") + Product.Name;

            bool removeData = false;
            if (!silent)
            {
                if (MessageBox.Show(L.T("Gỡ Nexo Converter khỏi máy tính?", "Remove Nexo Converter from this computer?"), title,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
                if (Directory.Exists(Product.DataDir))
                    removeData = MessageBox.Show(
                        L.T("Xoá luôn cài đặt và lịch sử chuyển đổi (" + Product.DataDir + ")?\nChọn No để giữ lại nếu sau này cài lại.",
                            "Also delete settings and conversion history (" + Product.DataDir + ")?\nChoose No to keep them for a later reinstall."),
                        title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            }

            if (!Sys.CloseRunningApp(dir))
            {
                if (!silent) MessageBox.Show(L.T("Hãy đóng Nexo Converter rồi thử lại.", "Please close Nexo Converter and try again."), title,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 3;
            }

            // Start-menu and desktop shortcuts (product-specific names created by Setup.exe)
            foreach (string lnk in new[] { Product.StartMenuLink, Product.DesktopLink }) Sys.TryDelete(lnk);

            Sys.TryDelete(Path.Combine(dir, Product.ExeName));
            Sys.TryDelete(Path.Combine(dir, Product.ExeName + ".new"));
            // other files Setup.exe recorded in files.lst (only plain names inside the install folder)
            string list = Path.Combine(dir, Product.FileList);
            try
            {
                if (File.Exists(list))
                    foreach (string raw in File.ReadAllLines(list))
                    {
                        string name = raw.Trim();
                        if (name.Length == 0 || name.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) continue;
                        if (string.Equals(name, Product.UninstallExe, StringComparison.OrdinalIgnoreCase)) continue;
                        Sys.TryDelete(Path.Combine(dir, name));
                    }
            }
            catch { }
            Sys.TryDelete(list);
            try { Registry.CurrentUser.DeleteSubKeyTree(Product.RegKey, false); } catch { }
            if (removeData) { try { Directory.Delete(Product.DataDir, true); } catch { } }

            // remove Uninstall.exe and the folder once this process has exited
            string self = Path.Combine(dir, Product.UninstallExe);
            string cmd = "/c ping 127.0.0.1 -n 3 > nul & del /f /q \"" + self + "\" & rmdir \"" + dir + "\"";
            try
            {
                Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            }
            catch { }

            if (!silent) MessageBox.Show(L.T("Đã gỡ Nexo Converter.", "Nexo Converter was removed."), title,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
    }
}
