using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NexoConverter.App.Services;

namespace NexoConverter.App.Controls;

/// <summary>
/// The small "!" next to a section title: hovering shows a short how-to (text I.&lt;Key&gt;), clicking opens the full
/// explanation in a popup (texts named in <see cref="More"/>, default I.&lt;Key&gt;.More). A popup is not clipped by the
/// window, so it is readable in a small window too.
/// </summary>
public sealed class InfoMark : Button
{
    public string Key { get; set; } = "";
    /// <summary>Text keys of the detail, separated by spaces.</summary>
    public string? More { get; set; }

    public InfoMark()
    {
        ToolTip = "";
        ToolTipService.SetInitialShowDelay(this, 150);
        ToolTipService.SetShowDuration(this, 60000);
        ToolTipOpening += (_, _) => ToolTip = Loc.T("I." + Key) + "\n\n" + Loc.T("I.ClickMore");
        Loaded += (_, _) => AutomationProperties.SetName(this, Loc.T("I." + Key));
    }

    protected override void OnClick()
    {
        base.OnClick();
        var body = string.Join("\n\n", (More ?? $"I.{Key}.More").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Loc.T));
        var stack = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        stack.Children.Add(Text(Loc.T("I." + Key), "B.Text", 13.5, FontWeights.SemiBold));
        var detail = Text(body, "B.Text2", 13, FontWeights.Normal);
        detail.Margin = new Thickness(0, 8, 0, 0);
        detail.LineHeight = 20;
        stack.Children.Add(detail);
        double k = SettingsService.Current.UiScale;
        var card = new Border
        {
            Width = 440, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(8),
            LayoutTransform = new ScaleTransform(k, k),
            Child = new ScrollViewer { MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack },
        };
        card.SetResourceReference(Border.BackgroundProperty, "B.Card");
        card.SetResourceReference(Border.BorderBrushProperty, "B.Accent");
        var popup = new Popup
        {
            Child = card, PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
        };
        // Escape closes it like a click outside does
        card.Focusable = true;
        card.FocusVisualStyle = null;
        card.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { popup.IsOpen = false; e.Handled = true; } };
        popup.Opened += (_, _) => card.Focus();
        popup.IsOpen = true;
    }

    private static TextBlock Text(string s, string brush, double size, FontWeight weight)
    {
        var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, FontSize = size, FontWeight = weight };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        t.SetResourceReference(TextBlock.FontFamilyProperty, "F.Text");
        return t;
    }
}
