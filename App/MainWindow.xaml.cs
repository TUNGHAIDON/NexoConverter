using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using NexoConverter.App.ViewModels;

namespace NexoConverter.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged o) o.PropertyChanged -= OnVmChanged;
            if (e.NewValue is INotifyPropertyChanged n) n.PropertyChanged += OnVmChanged;
            ApplyScale();
        };
        StateChanged += (_, _) => UpdateMaxState();
        SourceInitialized += (_, _) => ApplyWin11Corners();
        DragEnter += OnDragOver; DragOver += OnDragOver;
        DragLeave += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        Drop += OnDrop;
        KeyDown += (_, e) => { if (e.Key == Key.Escape && Vm != null && Vm.CloseTopOverlay()) e.Handled = true; };
        PreviewKeyDown += OnScaleKeys;
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UiScale)) ApplyScale();
        else if (e.PropertyName == nameof(MainViewModel.Current))
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            PageShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        }
        else if (e.PropertyName == nameof(MainViewModel.ToastVisible) && Vm != null)
        {
            ToastIcon.Text = Vm.ToastIsError ? "" : "";
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(Vm.ToastVisible ? 1 : 0, TimeSpan.FromMilliseconds(Vm.ToastVisible ? 160 : 300)));
        }
    }

    // ---------------------------------------------------------------- chrome
    private void OnMinimize(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object s, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (Vm is { IsWorking: true }
            && MessageBox.Show(this, Services.Loc.T("Close.Busy"), "Nexo Converter", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            e.Cancel = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Vm?.Quick.Scan.Session?.Dispose(); // the extracted zips in %TEMP%
        Vm?.Mobs.DisposeScan();
        Services.SettingsService.Flush();
    }

    private void UpdateMaxState()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxBtn.Content = max ? "" : "";
        // a maximized WindowChrome window overhangs the screen by the resize border
        RootGrid.Margin = max ? new Thickness(7) : new Thickness(0);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void ApplyWin11Corners()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        }
        catch { /* pre-Windows 11 */ }
    }

    private void OnHelpBackdrop(object s, MouseButtonEventArgs e) { if (Vm != null) Vm.IsHelpOpen = false; }
    private void OnOverlayBackdrop(object s, MouseButtonEventArgs e) => Vm?.CloseTopOverlay();

    // ---------------------------------------------------------------- ui scale
    private const double BaseMinWidth = 900, BaseMinHeight = 600;

    private void ApplyScale()
    {
        double k = Vm?.UiScale ?? 1.0;
        RootScale.ScaleX = RootScale.ScaleY = k;
        // shadow effects render their element (text included) into a bitmap before this scale: Card styles drop
        // them while scaled so the text stays sharp
        Controls.UiScaleState.Instance.IsScaled = Math.Abs(k - 1.0) > 0.001;
        // keep the logical layout at least as large as at 100 %, within the screen
        var wa = SystemParameters.WorkArea;
        MinWidth = Math.Min(BaseMinWidth * Math.Max(1, k), wa.Width);
        MinHeight = Math.Min(BaseMinHeight * Math.Max(1, k), wa.Height);
    }

    private void OnScaleKeys(object s, KeyEventArgs e)
    {
        if (Vm == null || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        switch (e.Key)
        {
            case Key.OemPlus: case Key.Add: Vm.StepScale(+1); e.Handled = true; break;
            case Key.OemMinus: case Key.Subtract: Vm.StepScale(-1); e.Handled = true; break;
            case Key.D0: case Key.NumPad0: Vm.StepScale(0); e.Handled = true; break;
        }
    }
    private void OnSwallow(object s, MouseButtonEventArgs e) => e.Handled = true;

    // ---------------------------------------------------------------- drag & drop
    private string? DroppedPath(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        var p = files?.FirstOrDefault();
        if (p == null) return null;
        return Directory.Exists(p) || (File.Exists(p) && (p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || IsJar(p)
            || OnMobs && (p.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)))) ? p : null;
    }

    private bool OnMobs => Vm != null && Vm.Current == Vm.Mobs;
    private bool OnMmo => Vm != null && Vm.Current == Vm.Mmo;
    private static bool IsJar(string p) => p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);

    private void OnDragOver(object s, DragEventArgs e)
    {
        var ok = DroppedPath(e) != null && Vm != null && !(OnMobs ? Vm.Mobs.IsRunning : OnMmo ? Vm.Mmo.IsRunning : Vm.Quick.IsRunning);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private async void OnDrop(object s, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        var p = DroppedPath(e);
        if (p == null || Vm == null) return;
        if (OnMobs && !IsJar(p)) { await Vm.Mobs.OpenInputAsync(p); return; }
        if (OnMmo && !IsJar(p)) { await Vm.Mmo.OpenInputAsync(p); return; }
        if (Vm.Quick.IsRunning) return;
        if (IsJar(p)) { Vm.Navigate("settings"); await Vm.Settings.ImportJarAsync(p); return; }
        Vm.Navigate("quick");
        await Vm.Quick.OpenInputAsync(p);
    }
}
