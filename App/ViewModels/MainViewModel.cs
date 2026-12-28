using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;
public sealed class MainViewModel : ObservableObject
{
    public static string AppVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public QuickConvertViewModel Quick { get; }
    public PackCheckViewModel Check { get; }
    public PushViewModel Push { get; }
    public HistoryViewModel History { get; }
    public SettingsViewModel Settings { get; }
    public UtilitiesViewModel Utilities { get; }
    public MobsViewModel Mobs { get; }
    public MmoItemsViewModel Mmo { get; }
    public CleanViewModel Clean { get; }

    public MainViewModel()
    {
        Quick = new QuickConvertViewModel(this);
        Check = new PackCheckViewModel();
        Push = new PushViewModel();
        History = new HistoryViewModel(this);
        Settings = new SettingsViewModel(this);
        Utilities = new UtilitiesViewModel(this);
        Mobs = new MobsViewModel(Utilities);
        Mmo = new MmoItemsViewModel(Utilities);
        Clean = new CleanViewModel(this);
        _current = Quick;
        NavigateCommand = new RelayCommand(p => Navigate(p?.ToString() ?? "quick"));
        HelpCommand = new RelayCommand(() => IsHelpOpen = !IsHelpOpen);
        Donate = new DonateViewModel();
        Updates = new UpdateViewModel(this);
        DiscordCommand = new RelayCommand(() => AppServices.OpenUrl("https://discord.com/invite/sTWbxxFyYW"));
        DonateCommand = new RelayCommand(() => IsDonateOpen = !IsDonateOpen);
        ShowLicenseCommand = new RelayCommand(() => ShowText("Lic.License", "LICENSE.txt"));
        ShowNoticesCommand = new RelayCommand(() => ShowText("Lic.Notices", "THIRD-PARTY-NOTICES.txt"));
        CloseOverlayCommand = new RelayCommand(() => CloseTopOverlay());
        AppServices.Toast = ShowToast;
        Loc.LanguageChanged += () => { OnPropertyChanged(nameof(VersionText)); OnPropertyChanged(nameof(CreditsText)); OnPropertyChanged(nameof(TextTitle)); };
    }

    /// <summary>Work that must not be cut off by an update, a clean-up or closing the window.</summary>
    public bool IsWorking => Quick.IsRunning || Push.IsUploading || Settings.Reference.IsRunning || Utilities.IsBusy || Mobs.IsRunning || Mmo.IsRunning;

    private string _page = "quick";
    public string Page { get => _page; set { if (value != null && value != _page) Navigate(value); } }

    /// <summary>Convert Pack, Convert Mob Pack or Convert MMOItems: one sidebar entry, the tabs above the page switch between them.</summary>
    public bool IsConvertPage { get => _page is "quick" or "mobs" or "mmo"; set { if (value && !IsConvertPage) Navigate("quick"); } }

    private object _current;
    public object Current { get => _current; private set => Set(ref _current, value); }

    public ICommand NavigateCommand { get; }
    public ICommand HelpCommand { get; }

    private bool _help;
    public bool IsHelpOpen { get => _help; set => Set(ref _help, value); }

    // ---- donate / text overlays
    public DonateViewModel Donate { get; }
    public UpdateViewModel Updates { get; }
    public ICommand DonateCommand { get; }
    public ICommand DiscordCommand { get; }
    public ICommand ShowLicenseCommand { get; }
    public ICommand ShowNoticesCommand { get; }
    public ICommand CloseOverlayCommand { get; }

    private bool _donate;
    public bool IsDonateOpen { get => _donate; set => Set(ref _donate, value); }

    private bool _textOpen;
    public bool IsTextOpen { get => _textOpen; set => Set(ref _textOpen, value); }
    private string _textTitleKey = "Lic.License";
    public string TextTitle => Loc.T(_textTitleKey);
    private string _textBody = "";
    public string TextBody { get => _textBody; private set => Set(ref _textBody, value); }

    public void ShowText(string titleKey, string asset)
    {
        _textTitleKey = titleKey; OnPropertyChanged(nameof(TextTitle));
        TextBody = ReadAsset(asset);
        IsTextOpen = true;
    }

    /// <summary>Reads a text file embedded as a WPF resource (Assets\*.txt).</summary>
    public static string ReadAsset(string name)
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/NexoConverter;component/Assets/{name}"));
            if (info == null) return name;
            using var r = new StreamReader(info.Stream);
            return r.ReadToEnd().Replace("\r\n", "\n").TrimEnd();
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Closes the top-most overlay; false when none was open.</summary>
    public bool CloseTopOverlay()
    {
        if (IsTextOpen) { IsTextOpen = false; return true; }
        if (Updates.IsDialogOpen && !Updates.IsDownloading) { Updates.IsDialogOpen = false; return true; }
        if (IsDonateOpen) { IsDonateOpen = false; return true; }
        if (IsHelpOpen) { IsHelpOpen = false; return true; }
        return false;
    }

    // ---- ui scale
    public static readonly double[] ScaleSteps = { 0.9, 1.0, 1.1, 1.25, 1.5 };
    public double UiScale
    {
        get => SettingsService.Current.UiScale;
        set
        {
            double v = ScaleSteps.OrderBy(s => Math.Abs(s - value)).First();
            if (Math.Abs(SettingsService.Current.UiScale - v) < 0.001) return;
            SettingsService.Current.UiScale = v; SettingsService.Save();
            OnPropertyChanged(); Settings?.RaiseScale();
        }
    }
    public void StepScale(int dir)
    {
        int i = Array.FindIndex(ScaleSteps, s => Math.Abs(s - UiScale) < 0.001);
        if (i < 0) i = 1;
        if (dir == 0) UiScale = 1.0;
        else UiScale = ScaleSteps[Math.Clamp(i + dir, 0, ScaleSteps.Length - 1)];
    }

    public string VersionText => Loc.F("Nav.Version", AppVersionDisplay);
    /// <summary>"1.3.0" or "1.3.0 · Portable".</summary>
    public static string AppVersionDisplay => SettingsService.IsPortable ? AppVersion + " · Portable" : AppVersion;
    /// <summary>"Based on Nexo X converter" for the active profile (built-in or imported jar).</summary>
    public string CreditsText => Loc.F("S.Credits", NexoProfile.Version);
    public void RaiseNexoVersion() { OnPropertyChanged(nameof(CreditsText)); Settings?.RaiseCredits(); }

    public void Navigate(string page)
    {
        _page = page;
        OnPropertyChanged(nameof(Page)); OnPropertyChanged(nameof(IsConvertPage));
        Current = page switch
        {
            "check" => Check,
            "push" => Push,
            "settings" => Settings,
            "utils" => Utilities,
            "mobs" => Mobs,
            "mmo" => Mmo,
            "clean" => Clean,
            _ => Quick,
        };
        if (Current == Utilities || Current == Mobs || Current == Mmo) Utilities.OnShown();
        if (Current == Mmo) Mmo.OnShown();
        if (Current == Clean) Clean.RefreshCommand.Execute(null);
    }

    public void OpenCheck(string? folder)
    {
        if (!string.IsNullOrEmpty(folder)) Check.Folder = folder;
        Check.Tab = "folder";
        Navigate("check");
        if (Directory.Exists(Check.Folder)) _ = Check.ValidateAsync();
    }

    public void OnRunFinished(HistoryEntry h)
    {
        History.Reload();
        if (h.Status == "ok")
        {
            Check.Folder = h.OutputNexo;
            Push.UseRun(h);
            Mmo.Forget(h.OutputNexo);
        }
    }

    // ---- toast
    private string? _toast;
    public string? ToastText { get => _toast; private set => Set(ref _toast, value); }
    private bool _toastError;
    public bool ToastIsError { get => _toastError; private set => Set(ref _toastError, value); }
    private bool _toastVisible;
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }
    private int _toastId;

    private async void ShowToast(string text, bool error)
    {
        int id = ++_toastId;
        ToastText = text; ToastIsError = error; ToastVisible = true;
        await Task.Delay(error ? 6000 : 3500);
        if (id == _toastId) ToastVisible = false;
    }
}
