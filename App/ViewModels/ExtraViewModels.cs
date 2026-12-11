using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using QRCoder;

namespace NexoConverter.App.ViewModels;

// ====================================================================== donate
public sealed class DonateOption : ObservableObject
{
    private readonly DonateViewModel _owner;
    public DonateOption(DonateViewModel owner, string key, string icon, long amount, string content)
    {
        _owner = owner; Key = key; Icon = icon; Amount = amount; Content = content;
    }
    public string Key { get; }
    /// <summary>Emoji glyph (rendered monochrome by WPF and tinted with the accent colour).</summary>
    public string Icon { get; }
    public long Amount { get; }
    /// <summary>Transfer note, ASCII without diacritics (bank apps strip them anyway).</summary>
    public string Content { get; }
    public string Label => Loc.T("Don." + Key);
    public string AmountText => Amount.ToString("#,0", CultureInfo.GetCultureInfo("vi-VN")) + "đ";

    private bool _selected;
    public bool IsSelected
    {
        get => _selected;
        set { if (Set(ref _selected, value) && value) _owner.Selected = this; }
    }
    internal void RaiseLabel() => OnPropertyChanged(nameof(Label));
}

public sealed class DonateViewModel : ObservableObject
{
    public const string BankName = "VietinBank";
    public const string BankBin = "970415";
    public const string AccountNumber = "107886655584";
    public const string AccountHolder = "NGUYEN PHAM SON TUNG";

    public List<DonateOption> Options { get; }

    public DonateViewModel()
    {
        Options = new()
        {
            new(this, "Noodle", "\U0001F35C", 10_000, "Tang ban goi my tom"),
            new(this, "Coffee", "☕", 50_000, "Tang ban ly ca phe"),
            new(this, "Pho", "\U0001F372", 100_000, "Tang ban bat pho"),
            new(this, "Buffet", "\U0001F37D", 500_000, "Tang ban bua buffet"),
        };
        CopyAccountCommand = new RelayCommand(() => Copy(AccountNumber));
        CopyContentCommand = new RelayCommand(() => Copy(Selected?.Content ?? ""));
        Options[1].IsSelected = true;
        Loc.LanguageChanged += () => Options.ForEach(o => o.RaiseLabel());
    }

    public string Bank => BankName;
    public string Account => AccountNumber;
    public string Holder => AccountHolder;

    private DonateOption? _selected;
    public DonateOption? Selected
    {
        get => _selected;
        set
        {
            if (value == null || !Set(ref _selected, value)) return;
            foreach (var o in Options) if (o != value) o.IsSelected = false;
            OnPropertyChanged(nameof(Content));
            Payload = VietQr.Build(BankBin, AccountNumber, value.Amount, value.Content);
            QrImage = RenderQr(Payload);
        }
    }

    public string Content => Selected?.Content ?? "";

    private string _payload = "";
    public string Payload { get => _payload; private set => Set(ref _payload, value); }

    private BitmapSource? _qr;
    public BitmapSource? QrImage { get => _qr; private set { if (Set(ref _qr, value)) OnPropertyChanged(nameof(QrSize)); } }
    /// <summary>Display size in DIPs = bitmap pixels (1 px per DIP at 100 %), independent of the PNG's DPI tag.</summary>
    public double QrSize => _qr?.PixelWidth ?? 228;

    public ICommand CopyAccountCommand { get; }
    public ICommand CopyContentCommand { get; }

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); AppServices.Notify(Loc.F("Common.Copied", text)); }
        catch (Exception e) { AppServices.ReportError(e); }
    }

    /// <summary>
    /// QR (ECC M, fixed version 8 so every amount gives the same 49 modules) as a black-on-white PNG with a 4-module
    /// quiet zone, 4 px per module (228 px); shown at its pixel size with nearest-neighbour scaling.
    /// </summary>
    public static BitmapSource RenderQr(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M, requestedVersion: payload.Length <= 152 ? 8 : -1);
        var png = new PngByteQRCode(data).GetGraphic(4, new byte[] { 0, 0, 0 }, new byte[] { 255, 255, 255 }, true);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }
}

// ====================================================================== updates
public sealed class UpdateViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private AppSettings S => SettingsService.Current;
    private UpdateInfo? _info;

    public UpdateViewModel(MainViewModel main)
    {
        _main = main;
        CheckCommand = new AsyncCommand(() => CheckAsync(silent: false), () => !IsChecking);
        UpdateCommand = new AsyncCommand(RunUpdateAsync, () => !IsDownloading);
        OpenNotesCommand = new RelayCommand(() =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ReleaseUrl!) { UseShellExecute = true }); } catch { }
        }, () => ReleaseUrl != null);
        Loc.LanguageChanged += () => { OnPropertyChanged(nameof(CardTitle)); OnPropertyChanged(nameof(ButtonText)); RefreshStatus(); };
    }

    public string CurrentVersion => MainViewModel.AppVersion;
    public string CurrentVersionDisplay => MainViewModel.AppVersionDisplay;
    public bool AutoCheck { get => S.AutoCheckUpdates; set { S.AutoCheckUpdates = value; SettingsService.Save(); OnPropertyChanged(); } }
    public bool AutoInstall
    {
        get => S.AutoInstallUpdates;
        set
        {
            S.AutoInstallUpdates = value; SettingsService.Save(); OnPropertyChanged();
            if (value && IsAvailable && !IsReady && !IsDownloading) _ = DownloadAsync(silent: true);
        }
    }

    private bool _checking;
    public bool IsChecking { get => _checking; private set { if (Set(ref _checking, value)) CommandManager.InvalidateRequerySuggested(); } }

    private bool _available;
    /// <summary>A newer release exists (drives the sidebar card).</summary>
    public bool IsAvailable { get => _available; private set => Set(ref _available, value); }

    private string _newVersion = "";
    public string NewVersion { get => _newVersion; private set { if (Set(ref _newVersion, value)) OnPropertyChanged(nameof(CardTitle)); } }
    public string CardTitle => Loc.F("Upd.NewVersion", NewVersion);

    private bool _downloading;
    public bool IsDownloading { get => _downloading; private set { if (Set(ref _downloading, value)) { OnPropertyChanged(nameof(ButtonText)); CommandManager.InvalidateRequerySuggested(); } } }

    private double _progress;
    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) OnPropertyChanged(nameof(ButtonText)); } }

    private string? _downloaded;
    public bool IsReady => _downloaded != null;

    public string ButtonText =>
        IsDownloading ? Loc.F("Upd.Downloading", (int)Math.Round(Progress * 100)) :
        IsReady ? Loc.T("Upd.Restart") : Loc.T("Upd.Update");

    private string? _releaseUrl;
    public string? ReleaseUrl { get => _releaseUrl; private set { if (Set(ref _releaseUrl, value)) CommandManager.InvalidateRequerySuggested(); } }

    // settings-page status line
    private string _statusKey = ""; private object? _statusArg;
    private bool _statusError;
    public bool StatusIsError { get => _statusError; private set => Set(ref _statusError, value); }
    public string StatusText => _statusKey == "" ? "" : Loc.F(_statusKey, _statusArg);
    private void SetStatus(string key, object? arg = null, bool error = false)
    {
        _statusKey = key; _statusArg = arg; StatusIsError = error; OnPropertyChanged(nameof(StatusText));
    }
    private void RefreshStatus() => OnPropertyChanged(nameof(StatusText));

    public ICommand CheckCommand { get; }
    public ICommand UpdateCommand { get; }
    public ICommand OpenNotesCommand { get; }

    private bool Busy => _main.Quick.IsRunning || _main.Push.IsUploading;

    /// <summary>Startup: background check when enabled and the last check is older than 6 hours.</summary>
    public void StartupCheck()
    {
        if (!S.AutoCheckUpdates) return;
        if (S.LastUpdateCheck is { } last && DateTime.Now - last < TimeSpan.FromHours(6)) return;
        _ = CheckAsync(silent: true);
    }

    public async Task CheckAsync(bool silent)
    {
        if (IsChecking) return;
        IsChecking = true;
        if (!silent) SetStatus("Upd.Checking");
        try
        {
            var info = await UpdateService.GetLatestAsync();
            S.LastUpdateCheck = DateTime.Now; SettingsService.Save();
            if (info == null) { SetStatus("Upd.UpToDate", CurrentVersion); return; }
            ReleaseUrl = info.HtmlUrl;
            if (!UpdateService.IsNewer(info, CurrentVersion)) { SetStatus("Upd.UpToDate", CurrentVersion); return; }
            _info = info;
            NewVersion = info.VersionText;
            IsAvailable = true;
            SetStatus("Upd.Available", NewVersion);
            UpdateService.Log($"update available: {info.Tag} (asset {info.AssetName ?? "none"})");
            if (S.AutoInstallUpdates && !IsReady) _ = DownloadAsync(silent: true);
        }
        catch (Exception e)
        {
            UpdateService.Log("check failed: " + e.Message);
            if (!silent) SetStatus("Upd.Error", e.Message, error: true);
        }
        finally { IsChecking = false; }
    }

    private async Task<bool> DownloadAsync(bool silent)
    {
        if (_info == null || IsDownloading) return false;
        IsDownloading = true; Progress = 0;
        try
        {
            var p = new Progress<double>(f => Progress = f);
            _downloaded = await UpdateService.DownloadAsync(_info, p);
            OnPropertyChanged(nameof(IsReady)); OnPropertyChanged(nameof(ButtonText));
            if (silent) SetStatus("Upd.Ready", NewVersion);
            return true;
        }
        catch (Exception e)
        {
            UpdateService.Log("download failed: " + e.Message);
            if (!silent) AppServices.Toast?.Invoke(Loc.F("Upd.DownloadFailed", e.Message), true);
            return false;
        }
        finally { IsDownloading = false; }
    }

    private async Task RunUpdateAsync()
    {
        if (Busy) { AppServices.Toast?.Invoke(Loc.T("Upd.Busy"), true); return; }
        if (!IsReady && !await DownloadAsync(silent: false)) return;
        if (Busy) { AppServices.Toast?.Invoke(Loc.T("Upd.Busy"), true); return; }
        try
        {
            if (_info is { Portable: true })
                UpdateService.StartPortableSwap(_downloaded!, _info);   // waits for this process, swaps the exe, relaunches
            else
                UpdateService.StartInstaller(_downloaded!);
            Application.Current.Shutdown();
        }
        catch (Exception e) { AppServices.ReportError(e); }
    }

    /// <summary>Snapshot mode only: pretend a newer release exists.</summary>
    internal void FakeAvailable(string version, bool ready = false)
    {
        NewVersion = version; IsAvailable = true; ReleaseUrl = $"https://github.com/{UpdateService.Repo}/releases";
        SetStatus("Upd.Available", version);
        _downloaded = ready ? "fake" : null;
        OnPropertyChanged(nameof(IsReady)); OnPropertyChanged(nameof(ButtonText));
    }
}
