using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;
public sealed class HistoryItemVm : ObservableObject
{
    public HistoryEntry E { get; }
    public HistoryItemVm(HistoryEntry e) => E = e;
    public string Time => E.Time.ToString("dd/MM/yyyy  HH:mm");
    public string Input => E.Input;
    public string Output => E.OutputNexo;
    public string Plugins => string.Join(" + ", E.Plugins);
    public string Line => Loc.F("H.Line", E.FilesWritten, E.FilesSkipped, E.Warnings, E.Errors, QuickConvertViewModel.FormatDuration(E.DurationSeconds));
    public string StatusText => Loc.T("H.Status." + Status);
    /// <summary>"ok", "errors" (written, with errors in the log), "cancelled" or "failed".</summary>
    public string Status => E.Status == "ok" && E.Errors > 0 ? "errors" : E.Status;
    public string? Failure => E.FailureMessage;
}

public sealed class HistoryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    public ObservableCollection<HistoryItemVm> Items { get; } = new();

    public HistoryViewModel(MainViewModel main)
    {
        _main = main;
        OpenCommand = new RelayCommand(p => { if (p is HistoryItemVm h) AppServices.OpenFolder(h.E.OutputNexo); });
        RescanCommand = new AsyncCommand(async p =>
        {
            if (p is not HistoryItemVm h) return;
            _main.Navigate("quick");
            await _main.Quick.OpenInputAsync(h.E.Input);
        });
        DeleteCommand = new RelayCommand(p =>
        {
            if (p is not HistoryItemVm h) return;
            SettingsService.Current.History.Remove(h.E);
            SettingsService.Save();
            Items.Remove(h);
            OnPropertyChanged(nameof(IsEmpty));
            _main.Clean.RefreshCommand.Execute(null);
        });
        ClearCommand = new RelayCommand(() => { Clear(); _main.Clean.RefreshCommand.Execute(null); }, () => Items.Count > 0);
        Loc.LanguageChanged += () => { foreach (var i in Items) i.RaiseAll(); };
        Reload();
    }

    public bool IsEmpty => Items.Count == 0;
    public ICommand OpenCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ClearCommand { get; }

    public void Reload()
    {
        Items.Clear();
        foreach (var h in SettingsService.Current.History) Items.Add(new HistoryItemVm(h));
        OnPropertyChanged(nameof(IsEmpty));
    }

    public void Clear()
    {
        SettingsService.Current.History.Clear();
        SettingsService.Save();
        Reload();
    }
}
