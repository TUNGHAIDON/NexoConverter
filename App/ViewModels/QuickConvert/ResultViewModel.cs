using System.IO;
using System.Windows.Input;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

public sealed class ResultVm
{
    public HistoryEntry? Entry { get; init; }
    public string Title => Loc.T(Status switch { "ok" => "Q.ResultTitle", "cancelled" => "Q.ResultCancelled", _ => "Q.ResultFailed" });
    public string Line => Entry == null ? "" : Status == "failed" ? Entry.FailureMessage ?? ""
        : Loc.F("Q.ResultLine", Entry.FilesWritten, Entry.FilesSkipped, Entry.Warnings, Entry.Errors, QuickConvertViewModel.FormatDuration(Entry.DurationSeconds));
    public string OutputNexo { get; init; } = "";
    public string? ZipPath { get; init; }
    public string Status { get; init; } = "ok";
    public bool Ok => Status == "ok";
    public string? Failure { get; init; }
}

/// <summary>The result card shown after a conversion (summary + shortcuts to the output, pack check and push pages).</summary>
public sealed class ResultViewModel : ObservableObject
{
    private ResultVm? _result;
    public ResultVm? Result { get => _result; private set { if (Set(ref _result, value)) OnPropertyChanged(nameof(HasResult)); } }
    public bool HasResult => Result != null;

    public ICommand OpenOutputCommand { get; }
    public ICommand GoCheckCommand { get; }
    public ICommand GoPushCommand { get; }
    public ICommand DismissResultCommand { get; }

    public ResultViewModel(MainViewModel main, OptionsViewModel options)
    {
        OpenOutputCommand = new RelayCommand(() => AppServices.OpenFolder(Result?.OutputNexo ?? Path.Combine(options.OutputDir, "Nexo")));
        GoCheckCommand = new RelayCommand(() => main.OpenCheck(Result?.OutputNexo));
        GoPushCommand = new RelayCommand(() => main.Navigate("push"));
        DismissResultCommand = new RelayCommand(Clear);
    }

    public void Clear() => Result = null;

    public void Show(HistoryEntry history) => Result = new ResultVm
    {
        Status = history.Status,
        Entry = history,
        OutputNexo = history.OutputNexo,
        ZipPath = history.ZipPath,
    };
}
