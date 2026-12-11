using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NexoConverter.App.Services;
using NexoConverter.App.ViewModels;

namespace NexoConverter.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            AppServices.ReportError(ex.Exception);
            ex.Handled = true;
        };

        var args = e.Args;
        int snap = Array.IndexOf(args, "--render-snapshots");
        int e2e = Array.IndexOf(args, "--e2e");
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

            async Task Shot(string name)
            {
                await Settle();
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
                var first = vm.Quick.Categories.FirstOrDefault();
                if (first != null)
                {
                    first.IsExpanded = true;
                    if (first.Entries.Count > 1) first.Entries[^1].IsChecked = false;
                }
                vm.Quick.OptionsOpen = true;
                await Shot("03-quick-expanded");
                first!.IsExpanded = false; vm.Quick.OptionsOpen = false;
                await vm.Quick.RunConversionAsync();
                await Shot("04-quick-result");
                vm.Quick.IsLogOpen = false;
            }
            vm.Navigate("check");
            if (Directory.Exists(vm.Check.Folder)) await vm.Check.ValidateAsync();
            await Shot("05-check");
            vm.Navigate("push");
            await vm.Push.LoadSitesAsync();
            await Shot("06-push");
            vm.Navigate("history");
            await Shot("07-history");
            vm.Navigate("settings");
            await Shot("08-settings");
            vm.Updates.FakeAvailable("1.3.0");
            vm.Navigate("quick");
            await Shot("12-update-card");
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
            if (FindScroll(c) is { } r) return r;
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
            sb.AppendLine("Plugins: " + string.Join(", ", vm.Quick.Plugins));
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
            sb.AppendLine($"Options: items={opts.ConvertItems} glyphs={opts.ConvertGlyphs} recipes={opts.ConvertRecipes} pack={opts.ConvertResourcePack} settings={opts.ConvertSettings}");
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
