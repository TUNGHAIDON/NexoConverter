using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;

namespace NexoConverter.App.Controls;

/// <summary>
/// Attached behaviour: AuthorLink.IsLink="True" turns any element (logo, "Tùng Hài Dón" text) into a link to the
/// author's YouTube channel (hand cursor, tooltip, opens the default browser on click).
/// </summary>
public static class AuthorLink
{
    public const string Url = "https://www.youtube.com/@TungHaiDon";

    public static readonly DependencyProperty IsLinkProperty = DependencyProperty.RegisterAttached(
        "IsLink", typeof(bool), typeof(AuthorLink), new PropertyMetadata(false, OnChanged));

    public static bool GetIsLink(DependencyObject o) => (bool)o.GetValue(IsLinkProperty);
    public static void SetIsLink(DependencyObject o, bool v) => o.SetValue(IsLinkProperty, v);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        if (e.NewValue is true)
        {
            fe.Cursor = Cursors.Hand;
            fe.ToolTip ??= Url;
            WindowChrome.SetIsHitTestVisibleInChrome(fe, true);
            fe.MouseLeftButtonUp += OnClick;
        }
        else fe.MouseLeftButtonUp -= OnClick;
    }

    private static void OnClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Open();
    }

    public static void Open()
    {
        try { Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true }); }
        catch { /* no browser registered */ }
    }
}
