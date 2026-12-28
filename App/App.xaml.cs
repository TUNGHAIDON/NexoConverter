using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NexoConverter.App.Services;
using NexoConverter.App.ViewModels;
using NexoConverter.Core;

namespace NexoConverter.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Controls.DialogPlacement.Install();
        DispatcherUnhandledException += (_, ex) =>
        {
            AppServices.ReportError(ex.Exception);
            ex.Handled = true;
        };

        var args = e.Args;
        int tu = Array.IndexOf(args, "--test-update");
        if (tu >= 0)
        {
            // debug: release-asset choice + portable detection + swap script (no network)
            File.WriteAllText(Arg(args, tu + 1) ?? "test-update.log", UpdateSelfTest());
            Shutdown();
            return;
        }
        int snap = Array.IndexOf(args, "--render-snapshots");
        int e2e = Array.IndexOf(args, "--e2e");
        // portable build (exe name contains "Portable" or portable.txt next to it): data next to the exe
        SettingsService.InitPortable(redirectDir: snap < 0 && e2e < 0);
        if (snap >= 0 || e2e >= 0)
        {
            // debug modes never touch the user's real settings
            SettingsService.Dir = Path.Combine(Path.GetTempPath(), "NexoConverter-debug-" + Environment.ProcessId);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        SettingsService.Load();
        NexoConverter.App.ViewModels.SettingsViewModel.LoadSavedJar();
        Loc.I.Language = SettingsService.Current.Language;
        if (SettingsService.Current.Theme == "dark") AppServices.ApplyTheme("dark");

        if (snap >= 0)
        {
            string dir = Arg(args, snap + 1) ?? "ui-snapshots";
            string? sample = Arg(args, Array.IndexOf(args, "--sample") + 1);
            _ = RenderSnapshotsAsync(dir, sample);
            return;
        }
        if (e2e >= 0)
        {
            _ = RunE2EAsync(Arg(args, e2e + 1)!, Arg(args, e2e + 2)!, Arg(args, e2e + 3) ?? "e2e.log");
            return;
        }

        var mainVm = new MainViewModel();
        var w = new MainWindow { DataContext = mainVm };
        MainWindow = w;
        w.Show();
        mainVm.Updates.StartupCheck();
        if (args.Length > 0 && (Directory.Exists(args[0]) || File.Exists(args[0])))
            _ = ((MainViewModel)w.DataContext).Quick.OpenInputAsync(args[0]);
    }

    private static string? Arg(string[] a, int i) => i > 0 && i < a.Length && !a[i].StartsWith("--") ? a[i] : null;

    // ------------------------------------------------------------------ debug: render pages to PNG
    private async Task RenderSnapshotsAsync(string dir, string? sample)
    {
        var report = new StringBuilder();
        try
        {
            Directory.CreateDirectory(dir);
            var vm = new MainViewModel();
            var w = new MainWindow
            {
                DataContext = vm, Width = 1100, Height = 720, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false,
            };
            MainWindow = w;
            w.Show();
            await Settle();

            async Task Shot(string name, bool quick = false)
            {
                if (quick) await Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background); else await Settle();
                // the window's root visual (not w.Content) so the UI-scale LayoutTransform is captured too
                var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
                root.UpdateLayout();
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle((Brush)FindResource("B.WindowBg"), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, root.ActualWidth, root.ActualHeight), AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                }
                rtb.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(dir, name + ".png"));
                enc.Save(fs);
                report.AppendLine("rendered " + name);
            }

            await Shot("01-quick-empty");
            if (sample != null)
            {
                await vm.Quick.OpenInputAsync(sample);
                vm.Quick.OutputDir = Path.Combine(Path.GetFullPath(dir), "..", "ui-test-out");
                await Shot("02-quick-scanned");

                // leave two packs out with the × on their chips, then bring them back
                var chips = vm.Quick.PluginGroups.SelectMany(g => g.Members).Where(c => c.CanExclude).Skip(2).Take(2).ToList();
                if (chips.Count > 0)
                {
                    int before = vm.Quick.SelectedCount;
                    foreach (var g in vm.Quick.PluginGroups) g.IsExpanded = true;
                    foreach (var c in chips) vm.Quick.ToggleExcludeCommand.Execute(c);
                    var o = vm.Quick.Options.BuildOptions(vm.Quick.Scan);
                    report.AppendLine($"exclude: selected {before} -> {vm.Quick.SelectedCount}, left out {vm.Quick.ExcludedCount} ({string.Join(", ", chips.Select(c => c.Label))}), " +
                        $"active roots {vm.Quick.Scan.ActiveRoots.Count}/{vm.Quick.Scan.Session?.Roots.Count}, excluded paths: {string.Join("; ", o.Excluded.SelectMany(kv => kv.Value))}");
                    await Shot("02b-quick-excluded");
                    vm.Quick.RestoreExcludedCommand.Execute(null);
                    report.AppendLine($"restore: selected {vm.Quick.SelectedCount}, left out {vm.Quick.ExcludedCount}");
                }
                var first = vm.Quick.Categories.FirstOrDefault();
                if (first != null)
                {
                    first.IsExpanded = true;
                    if (first.Entries.Count > 1) first.Entries[^1].IsChecked = false;
                }
                vm.Quick.OptionsOpen = true;
                await Shot("03-quick-expanded");
                if (first != null) first.IsExpanded = false;
                vm.Quick.OptionsOpen = false;

                // scan section: every group expanded with the open-in-Explorer buttons, then collapsed
                vm.Quick.ExpandAllCommand.Execute(null);
                await Shot("22-scan-expanded-open-buttons");
                if (QuickScroll(w) is { } qs1) { qs1.ScrollToVerticalOffset(420); await Shot("22b-scan-expanded-scrolled"); qs1.ScrollToTop(); }
                vm.Quick.CollapseAllCommand.Execute(null);
                vm.Quick.ScanCollapsed = true;
                await Shot("23-scan-collapsed");
                vm.Quick.ScanCollapsed = false;

                // options panel (light): one feature off to show the dependency note
                vm.Quick.OptionsOpen = true;
                vm.Quick.FeatureOf(ConvertFeature.Sounds).IsOn = false;
                if (QuickScroll(w) is { } qs2)
                {
                    await Settle();
                    qs2.ScrollToBottom(); await Shot("26-options-light");
                    qs2.ScrollToVerticalOffset(Math.Max(0, qs2.ScrollableHeight - 520)); await Shot("26b-options-light-top");
                    qs2.ScrollToTop();
                }
                vm.Quick.FeatureOf(ConvertFeature.Sounds).IsOn = true;
                vm.Quick.OptionsOpen = false;

                // scanning with the cancel button, then cancel (clean page + toast)
                var scanTask = vm.Quick.OpenInputAsync(sample);
                for (int i = 0; i < 40 && !vm.Quick.IsScanning; i++) await Task.Delay(25);
                // catch the bar part-way (a warm disk cache scans in well under a second)
                for (int i = 0; i < 400 && vm.Quick.IsScanning && vm.Quick.ScanProgress < 0.45; i++) await Task.Delay(2);
                report.AppendLine($"scan progress at shot: {vm.Quick.ScanPercentText} scanning={vm.Quick.IsScanning} stage={vm.Quick.ScanStage}");
                await Shot("24-scanning-cancel", quick: true);
                vm.Quick.CancelScan();
                await scanTask;
                await Shot("25-scan-cancelled");
                report.AppendLine($"after cancel: scanning={vm.Quick.IsScanning} categories={vm.Quick.Categories.Count} plugins={vm.Quick.PluginGroups.Sum(g => g.Members.Count)} status={vm.Quick.Status ?? "-"}");
                await vm.Quick.OpenInputAsync(sample);
                await vm.Quick.RunConversionAsync();
                await Shot("04-quick-result");
                vm.Quick.IsLogOpen = true;
                await Task.Delay(500);
                await Shot("04b-quick-log-open");
                vm.Quick.IsLogOpen = false;
                await Task.Delay(400);
                foreach (var g in vm.Quick.PluginGroups) g.IsExpanded = true;
                await Shot("04c-quick-groups-open");
                foreach (var g in vm.Quick.PluginGroups) g.IsExpanded = false;
            }
            // a folder of loose model .json + .png (NEXOCONV_SNAPSHOT_LOOSE): reported with the option off, then built
            // as a Nexo pack (switching the option scans again) and converted
            if (Environment.GetEnvironmentVariable("NEXOCONV_SNAPSHOT_LOOSE") is { } looseDir && Directory.Exists(looseDir))
            {
                vm.Quick.Options.LoosePack = LoosePackMode.Off;
                await vm.Quick.OpenInputAsync(looseDir);
                await Shot("32-loose-found");
                vm.Quick.Options.LoosePack = LoosePackMode.Nexo;
                for (int i = 0; i < 200 && (vm.Quick.IsScanning || !vm.Quick.HasCategories); i++) await Task.Delay(25);
                await Shot("32b-loose-built");
                report.AppendLine($"loose: roots={vm.Quick.Scan.Session?.Roots.Count} packs={vm.Quick.Scan.Session?.LoosePacks.Count} " +
                                  $"items={vm.Quick.Scan.Session?.LoosePacks.Sum(p => p.Items)} categories={vm.Quick.Categories.Count}");
                await vm.Quick.RunConversionAsync();
                await Shot("32c-loose-result");
                vm.Quick.Options.LoosePack = LoosePackMode.Off;
            }
            vm.Navigate("check");
            if (Directory.Exists(vm.Check.Folder)) await vm.Check.ValidateAsync();
            await Shot("05-check");
            // server log tab: sample log from NEXOCONV_SNAPSHOT_LOG (any latest.log), analysed against the check folder
            vm.Check.Tab = "log";
            await Shot("05b-log-empty");
            if (Environment.GetEnvironmentVariable("NEXOCONV_SNAPSHOT_LOG") is { } snapLog && File.Exists(snapLog))
            {
                await vm.Check.Log.LoadFileAsync(snapLog);
                await Shot("05c-log-result");
                vm.Check.Log.ToggleIgnoredCommand.Execute(null);
                await Shot("05d-log-ignored-open");
                report.AppendLine($"log: app={vm.Check.Log.AppCount} stale={vm.Check.Log.StaleCount} ignored={vm.Check.Log.IgnoredCount}");
            }
            vm.Check.Tab = "client";
            await Shot("05e-check-client");
            vm.Check.Tab = "folder";
            vm.Check.FixListCommand.Execute(null);
            await Shot("05f-fix-list");
            vm.Check.FixListCommand.Execute(null);
            // smallest window: the result list must stay readable
            (w.Width, w.Height) = (900, 600);
            await Shot("05g-check-small");
            (w.Width, w.Height) = (1100, 720);
            vm.Navigate("clean");
            while (vm.Clean.IsBusy) await Settle();
            await Shot("33-clean");
            vm.Navigate("push");
            await vm.Push.LoadSitesAsync();
            await Shot("06-push");
            vm.Navigate("settings");
            await Shot("08-settings");
            vm.Navigate("utils");
            await Shot("08b-utils");
            if (FindScroll(w) is { } su) { su.ScrollToVerticalOffset(700); await Shot("08c-utils-mid"); su.ScrollToBottom(); await Shot("08d-utils-bottom"); su.ScrollToTop(); }
            if (FindScroll(w) is { Content: FrameworkElement page } && page.FindName("TeEditToggle") is System.Windows.Controls.Primitives.ToggleButton te)
            {
                te.IsChecked = true;
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                te.BringIntoView(new Rect(0, -420, 1, 700));
                await Shot("08f-utils-effects");
                te.IsChecked = false; FindScroll(w)?.ScrollToTop();
            }
            vm.Updates.FakeAvailable("3.0.0", body: "## Tiếng Việt\n### Tính năng mới\n- Trang **Tiện ích**: PackSquash, LobFile, Text Effects\n- Chọn nguồn bằng một nút\n### Sửa lỗi\n- Chữ không còn mờ khi phóng to\n\n## English\n- Utilities page\n", progress: 0.19);
            await Shot("08e-update-dialog");
            vm.Updates.IsDialogOpen = false;
            vm.Updates.FakeAvailable("1.3.0");
            vm.Navigate("quick");
            await Shot("12-update-card");
            (w.Width, w.Height) = (900, 600);
            await Shot("12b-update-card-small");
            (w.Width, w.Height) = (1100, 720);
            vm.IsDonateOpen = true;
            await Shot("13-donate");
            vm.Donate.Options[3].IsSelected = true;
            await Shot("14-donate-buffet");
            vm.IsDonateOpen = false;
            vm.ShowText("Lic.Notices", "THIRD-PARTY-NOTICES.txt");
            await Shot("15-notices");
            vm.ShowText("Lic.License", "LICENSE.txt");
            await Shot("16-license");
            vm.IsTextOpen = false;
            vm.UiScale = 1.25;
            vm.Navigate("settings");
            await Shot("17-settings-125");
            if (FindScroll(w) is { } sv) { sv.ScrollToBottom(); await Shot("18-settings-125-bottom"); sv.ScrollToTop(); }
            vm.UiScale = 1.0;
            Loc.I.Language = "en";
            vm.Navigate("quick");
            await Shot("09-quick-english");
            AppServices.ApplyTheme("dark");
            await Shot("10-quick-dark");
            vm.Quick.OptionsOpen = true;
            vm.Quick.FeatureOf(ConvertFeature.Items).IsOn = false;
            if (QuickScroll(w) is { } qd)
            {
                await Settle();
                qd.ScrollToBottom(); await Shot("27-options-dark");
                qd.ScrollToVerticalOffset(Math.Max(0, qd.ScrollableHeight - 520)); await Shot("27b-options-dark-top");
                qd.ScrollToTop();
            }
            vm.Quick.FeatureOf(ConvertFeature.Items).IsOn = true;
            vm.Quick.OptionsOpen = false;
            if (vm.Quick.HasCategories) { vm.Quick.ExpandAllCommand.Execute(null); await Shot("28-scan-dark-open-buttons"); vm.Quick.CollapseAllCommand.Execute(null); }
            vm.Navigate("settings");
            await Shot("11-settings-dark");
            if (FindScroll(w) is { } sv2) { sv2.ScrollToBottom(); await Shot("19-settings-dark-bottom"); sv2.ScrollToTop(); }
            vm.Updates.FakeAvailable("1.3.0", ready: true);
            vm.Navigate("quick");
            vm.IsDonateOpen = true;
            await Shot("20-donate-dark");
            vm.IsDonateOpen = false;
            vm.ShowText("Lic.License", "LICENSE.txt");
            await Shot("21-license-dark");
            vm.IsTextOpen = false;
            // every other page in dark mode (text colours)
            vm.Navigate("check");
            vm.Check.Tab = "folder";
            await Shot("29-check-dark");
            vm.Check.Tab = "log";
            await Shot("29b-log-dark");
            vm.Check.Tab = "folder";
            vm.Navigate("push");
            await Shot("30-push-dark");
            vm.Navigate("clean");
            while (vm.Clean.IsBusy) await Settle();
            await Shot("31-clean-dark");
            vm.Navigate("mobs");
            await Shot("34-mobs-dark");
            vm.Navigate("mmo");
            while (vm.Mmo.IsScanning) await Settle();
            if (vm.Mmo.Types.LastOrDefault(t => t.HasEntries) is { } open) open.IsExpanded = true;
            await Shot("35-mmo-dark");
            if (FindScroll(w) is { } sm) { sm.ScrollToBottom(); await Shot("35b-mmo-bottom"); sm.ScrollToTop(); }
            if (vm.Mmo.Types.LastOrDefault(t => t.HasEntries) is { } shown)
            {
                int before = shown.Entries.Count;
                shown.Entries[0].Type = "ring";   // the row must move to the other type
                await Settle();
                report.AppendLine($"mmoitems move: {shown.Type} {before} -> {shown.Entries.Count}, ring {vm.Mmo.Types.First(t => t.Type == "ring").Entries.Count}");
            }
            if (vm.Mmo.InstallCommand.CanExecute(null))
            {
                vm.Mmo.InstallCommand.Execute(null);
                while (vm.Mmo.IsRunning) await Settle();
                await Shot("35c-mmo-result");
                report.AppendLine($"mmoitems: {vm.Mmo.ResultTitle} {vm.Mmo.ResultLine}");
            }
        }
        catch (Exception ex) { report.AppendLine("ERROR " + ex); }
        File.WriteAllText(Path.Combine(dir, "render-report.txt"), report.ToString());
        Shutdown();
    }

    private static System.Windows.Controls.ScrollViewer? FindScroll(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is System.Windows.Controls.UserControl uc && uc.Content is System.Windows.Controls.ScrollViewer sv) return sv;
            if (c is System.Windows.Controls.UserControl { Content: System.Windows.Controls.Grid g } && g.Children.OfType<System.Windows.Controls.ScrollViewer>().FirstOrDefault() is { } inner) return inner;
            if (FindScroll(c) is { } r) return r;
        }
        return null;
    }

    private static string UpdateSelfTest()
    {
        var sb = new StringBuilder();
        int fails = 0;
        void Check(string what, bool ok) { sb.AppendLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }
        UpdateService.ReleaseAsset A(string n) => new(n, "https://example.invalid/" + n, 100);
        var full = new[]
        {
            A("NexoConverter-1.3.0.zip"), A("NexoConverter-Setup-1.3.0.exe.sha256"), A("NexoConverter-Portable-1.3.0.exe"),
            A("NexoConverter-Setup-1.3.0.exe"), A("NexoConverter-Portable-1.3.0.exe.sha256"),
        };
        var inst = UpdateService.PickAsset(full, portable: false);
        Check("installed picks setup", inst.Asset?.Name == "NexoConverter-Setup-1.3.0.exe");
        Check("installed picks setup sha", inst.Sha?.Name == "NexoConverter-Setup-1.3.0.exe.sha256");
        var port = UpdateService.PickAsset(full, portable: true);
        Check("portable picks portable exe", port.Asset?.Name == "NexoConverter-Portable-1.3.0.exe");
        Check("portable picks portable sha", port.Sha?.Name == "NexoConverter-Portable-1.3.0.exe.sha256");
        var noPortSha = UpdateService.PickAsset(full.Where(a => a.Name != "NexoConverter-Portable-1.3.0.exe.sha256").ToList(), portable: true);
        Check("portable never takes the setup sha", noPortSha.Asset != null && noPortSha.Sha == null);
        var onlySetup = UpdateService.PickAsset(new[] { A("NexoConverter-Setup-1.3.0.exe") }, portable: true);
        Check("portable without portable asset -> none", onlySetup.Asset == null);
        var generic = UpdateService.PickAsset(new[] { A("NexoConverter-Setup-1.3.0.exe"), A("checksums.sha256") }, portable: false);
        Check("installed falls back to generic sha", generic.Sha?.Name == "checksums.sha256");
        Check("lone body hash not used for portable", UpdateService.ShaFromBody(new string('a', 64), "NexoConverter-Portable-1.3.0.exe", allowLoneHash: false) == null);
        Check("lone body hash used for installer", UpdateService.ShaFromBody(new string('a', 64), "NexoConverter-Setup-1.3.0.exe") != null);

        Check("detect: Portable in name", SettingsService.DetectPortable(@"C:\x\NexoConverter-Portable-1.2.0.exe"));
        Check("detect: lower-case name", SettingsService.DetectPortable(@"C:\x\nexoconverter-portable.exe"));
        Check("detect: plain name", !SettingsService.DetectPortable(Path.Combine(Path.GetTempPath(), "no-such-dir-" + Guid.NewGuid().ToString("N"), "NexoConverter.exe")));
        var dir = Path.Combine(Path.GetTempPath(), "nexoconv-portable-test-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, SettingsService.PortableMarker), "");
        Check("detect: portable.txt", SettingsService.DetectPortable(Path.Combine(dir, "NexoConverter.exe")));
        Directory.Delete(dir, true);

        var target = UpdateService.PortableTarget(@"D:\Tools\NexoConverter-Portable-1.2.0.exe", "NexoConverter-Portable-1.3.0.exe");
        Check("target next to old exe", target == @"D:\Tools\NexoConverter-Portable-1.3.0.exe");
        var script = UpdateService.BuildSwapScript(4242, @"D:\Tools\NexoConverter-Portable-1.3.0.exe.download", target, @"D:\Tools\NexoConverter-Portable-1.2.0.exe");
        Check("script waits for pid", script.Contains("PID eq 4242"));
        Check("script deletes old exe", script.Contains("del /F /Q \"D:\\Tools\\NexoConverter-Portable-1.2.0.exe\""));
        Check("script starts new exe", script.Contains("start \"\" \"D:\\Tools\\NexoConverter-Portable-1.3.0.exe\""));
        sb.AppendLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
        sb.AppendLine("---- script ----").Append(script);
        return sb.ToString();
    }

    /// <summary>The Quick-convert page's main ScrollViewer.</summary>
    private static System.Windows.Controls.ScrollViewer? QuickScroll(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is Views.QuickConvertView qv) return FindDescendant<System.Windows.Controls.ScrollViewer>(qv);
            if (QuickScroll(c) is { } r) return r;
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindDescendant<T>(c) is { } r) return r;
        }
        return null;
    }

    private static async Task Settle()
    {
        await Task.Delay(450);
        await Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    // ------------------------------------------------------------------ debug: end-to-end scan + convert
    private async Task RunE2EAsync(string input, string outDir, string logFile)
    {
        var sb = new StringBuilder();
        try
        {
            var vm = new MainViewModel();
            await vm.Quick.OpenInputAsync(input);
            sb.AppendLine("Status: " + (vm.Quick.Status ?? "ok"));
            sb.AppendLine("Plugins: " + string.Join(", ", vm.Quick.PluginGroups.SelectMany(g => g.Members).Select(p => p.Label + " [" + p.Path?.Tip + "]")));
            sb.AppendLine("Features present: " + string.Join(", ", vm.Quick.FeatureGroups.SelectMany(g => g.Features).Where(f => f.Present == true).Select(f => f.Feature)));
            // optional: --e2e <in> <out> <log> --off Elytras,Sounds … switches features off for this run
            var offArg = Arg(Environment.GetCommandLineArgs(), Array.IndexOf(Environment.GetCommandLineArgs(), "--off") + 1);
            if (offArg != null)
                foreach (var name in offArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (Enum.TryParse<ConvertFeature>(name, true, out var f)) vm.Quick.FeatureOf(f).IsOn = false;
            sb.AppendLine("Hero: " + vm.Quick.SelectedText + " | " + vm.Quick.FoundText);
            foreach (var c in vm.Quick.Categories)
            {
                sb.AppendLine($"[{c.Kind}] {c.Title}: {c.CountText} ({c.Entries.Count} entries, broken {c.Broken})");
                foreach (var en in c.Entries.Take(8)) sb.AppendLine($"    {en.Label} -> {en.CountText}{(en.HasError ? " BROKEN" : "")}");
            }
            // exercise exclusion: untick the last Items entry if there are several
            var items = vm.Quick.Categories.FirstOrDefault(c => c.Kind == CategoryKind.Items);
            if (items != null && items.Entries.Count > 1) items.Entries[^1].IsChecked = false;
            var opts = vm.Quick.BuildOptions();
            sb.AppendLine("Options: " + string.Join(" ", Enum.GetValues<ConvertFeature>().Select(f => $"{f}={opts[f]}")));
            foreach (var kv in opts.Excluded) sb.AppendLine($"Excluded[{kv.Key}] = {string.Join(", ", kv.Value)}");
            if (items != null && items.Entries.Count > 1) items.Entries[^1].IsChecked = true; // convert everything

            vm.Quick.OutputDir = outDir;
            var result = await vm.Quick.RunConversionAsync();
            await Task.Delay(300);
            sb.AppendLine("Result: " + (vm.Quick.Result?.Title ?? "-") + " | " + vm.Quick.Result?.Line);
            if (result != null) sb.AppendLine($"Produced files: {result.ProducedFiles.Count}, zip: {result.ZipPath}");
            sb.AppendLine("Log:");
            foreach (var l in vm.Quick.Log) sb.AppendLine($"  {l.Time} [{l.Level}] {l.Text}");
            sb.AppendLine("History entries: " + SettingsService.Current.History.Count);
            if (result != null && Directory.Exists(result.OutputNexo))
            {
                var rep = await Task.Run(() => PackValidator.Validate(result.OutputNexo, CancellationToken.None));
                sb.AppendLine($"Validator: {rep.Issues.Count} issues, {rep.ModelsChecked} models");
            }
            // merge helper smoke test
            var tmp = Path.Combine(Path.GetTempPath(), "nexoconv-merge-test.yml");
            File.WriteAllText(tmp, "itemsadderConverter:\n  changedItemIds:\n    a: b\n    c: d\n");
            var (merged, n) = ConverterYmlMerger.Merge("# remote comment\nitemsadderConverter:\n  # keep me\n  changedItemIds: {}\n  other: true\n", tmp);
            sb.AppendLine($"Merge test ({n} added):\n{merged}");
            var (merged2, n2) = ConverterYmlMerger.Merge("itemsadderConverter:\n  changedItemIds:\n    a: b\n  other: true # c\n", tmp);
            sb.AppendLine($"Merge test 2 ({n2} added):\n{merged2}");
            File.Delete(tmp);
        }
        catch (Exception ex) { sb.AppendLine("ERROR " + ex); }
        File.WriteAllText(logFile, sb.ToString());
        Shutdown();
    }
}
