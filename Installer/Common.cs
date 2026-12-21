// Shared by Setup.exe and Uninstall.exe. Compiled with the C# 5 compiler that ships with Windows
// (%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe) against .NET Framework 4.x, which is part of every
// Windows 10/11 install, so neither the installer nor its build needs any third-party tool.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace NexoConverterInstaller
{
    internal static class Product
    {
        public const string Name = "Nexo Converter";
        public const string ExeName = "NexoConverter.exe";
        public const string UninstallExe = "Uninstall.exe";
        /// <summary>List of the files Setup.exe wrote into the install folder (one relative name per line).</summary>
        public const string FileList = "files.lst";
        public const string Publisher = "Tùng Hài Dón";
        public const string Url = "https://www.youtube.com/@TungHaiDon";
        public const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NexoConverter";

        public static string DefaultDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name); }
        }
        public static string StartMenuLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk"); }
        }
        public static string DesktopLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk"); }
        }
        /// <summary>Settings / history folder used by the app itself.</summary>
        public static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NexoConverter"); }
        }
    }

    internal static class L
    {
        public static readonly bool Vi = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "vi"
                                         || CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "vi";
        public static string T(string vi, string en) { return Vi ? vi : en; }
    }

    internal static class Sys
    {
        /// <summary>Creates a .lnk through the WScript.Shell COM object (present on every Windows).</summary>
        public static void CreateShortcut(string lnk, string target, string workDir, string description)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk));
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Type st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }

        /// <summary>One line in the update log the app writes too (%TEMP%\NexoConverter-update\update.log).</summary>
        public static void Log(string msg)
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "NexoConverter-update");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "update.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " setup: " + msg + Environment.NewLine);
            }
            catch { }
        }

        public static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }

        /// <summary>Closes running copies of the app that live in <paramref name="dir"/>. Returns false if one stays open.</summary>
        public static bool CloseRunningApp(string dir)
        {
            string target = Path.GetFullPath(Path.Combine(dir, Product.ExeName));
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Product.ExeName)))
            {
                try
                {
                    string path = p.MainModule.FileName;
                    if (!string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase)) continue;
                    // after "Update" the app is already closing itself (no window left): give it time before killing it
                    p.CloseMainWindow();
                    if (p.WaitForExit(10000)) continue;
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch { }
            }
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Product.ExeName)))
            {
                try { if (string.Equals(Path.GetFullPath(p.MainModule.FileName), target, StringComparison.OrdinalIgnoreCase)) return false; }
                catch { }
            }
            return true;
        }

        public static bool IsAppRunning(string dir)
        {
            string target = Path.GetFullPath(Path.Combine(dir, Product.ExeName));
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Product.ExeName)))
            {
                try { if (string.Equals(Path.GetFullPath(p.MainModule.FileName), target, StringComparison.OrdinalIgnoreCase)) return true; }
                catch { }
            }
            return false;
        }

        public static string InstalledDir()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Product.RegKey))
                return k == null ? null : k.GetValue("InstallLocation") as string;
        }

        public static string InstalledVersion()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Product.RegKey))
                return k == null ? null : k.GetValue("DisplayVersion") as string;
        }

        public static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
    }
}
