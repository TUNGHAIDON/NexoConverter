using System.Collections.Specialized;
using System.Windows.Controls;
using NexoConverter.App.ViewModels;

namespace NexoConverter.App.Views;

public partial class QuickConvertView : UserControl
{
    private QuickConvertViewModel? _vm;

    public QuickConvertView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.Log.CollectionChanged -= OnLog;
            _vm = DataContext as QuickConvertViewModel;
            if (_vm != null) _vm.Log.CollectionChanged += OnLog;
        };
        Unloaded += (_, _) => { if (_vm != null) _vm.Log.CollectionChanged -= OnLog; };
        Loaded += (_, _) => { if (_vm != null) { _vm.Log.CollectionChanged -= OnLog; _vm.Log.CollectionChanged += OnLog; } };
    }

    /// <summary>Keeps the log pinned to the newest line (batched flushes → one scroll per batch).</summary>
    private void OnLog(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (_vm == null || _vm.Log.Count == 0 || !_vm.IsLogOpen) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_vm.Log.Count > 0) LogList.ScrollIntoView(_vm.Log[^1]);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }
}
