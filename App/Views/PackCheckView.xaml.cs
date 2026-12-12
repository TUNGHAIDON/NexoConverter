using System.IO;
using System.Windows;
using System.Windows.Controls;
using NexoConverter.App.ViewModels;

namespace NexoConverter.App.Views;

public partial class PackCheckView : UserControl
{
    public PackCheckView() => InitializeComponent();

    /// <summary>Server log tab: a dropped log file or dropped log text is analysed.</summary>
    private void OnLogDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnLogDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not PackCheckViewModel vm) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.FirstOrDefault(File.Exists) is { } f)
            await vm.Log.LoadFileAsync(f);
        else if (e.Data.GetData(DataFormats.UnicodeText) is string text && text.Trim().Length > 0)
            await vm.Log.LoadTextAsync(text);
    }
}
