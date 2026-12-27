using System.Collections.Specialized;
using System.Windows.Controls;

namespace NexoConverter.App.Views;

public partial class LogDrawer : UserControl
{
    public LogDrawer()
    {
        InitializeComponent();
        // keeps the log on the newest line (batched flushes: one scroll per batch)
        ((INotifyCollectionChanged)LogList.Items).CollectionChanged += (_, _) =>
        {
            if (LogList.IsVisible) Dispatcher.BeginInvoke(() => { if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]); }, System.Windows.Threading.DispatcherPriority.Background);
        };
    }
}
