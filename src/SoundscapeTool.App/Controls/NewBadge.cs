using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SoundscapeTool.App.Services;

namespace SoundscapeTool.App.Controls;

/// <summary>
/// Marks a control as a feature of a recent update: <c>c:NewBadge.Feature="1.0.4/effects-studio"</c> puts a small "NEW" tag on its
/// top-right corner. The first time the user hovers or clicks the control the tag goes away for good (remembered in the settings).
/// </summary>
public static class NewBadge
{
    public static readonly AttachedProperty<string?> FeatureProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Feature", typeof(NewBadge));

    static NewBadge() => FeatureProperty.Changed.AddClassHandler<Control>((c, _) => Hook(c));

    /// <summary>Where seen features are stored; set by the application. Null (tests, designer) shows no tags.</summary>
    public static AppSettings? Settings { get; set; }

    public static string? GetFeature(Control control) => control.GetValue(FeatureProperty);

    public static void SetFeature(Control control, string? value) => control.SetValue(FeatureProperty, value);

    public static bool IsShown(Control control) => AdornerLayer.GetAdorner(control) is not null;

    private static void Hook(Control c)
    {
        c.AttachedToVisualTree -= OnAttached;
        c.AttachedToVisualTree += OnAttached;
        c.PointerEntered -= OnPointer;
        c.PointerEntered += OnPointer;
        c.RemoveHandler(InputElement.PointerPressedEvent, OnPointer);
        c.AddHandler(InputElement.PointerPressedEvent, OnPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        Refresh(c);
    }

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => Refresh((Control)sender!);

    private static void OnPointer(object? sender, PointerEventArgs e) => MarkSeen((Control)sender!);

    private static void Refresh(Control c)
    {
        bool show = Settings is { } s && GetFeature(c) is { Length: > 0 } id && !s.SeenFeatures.Contains(id);
        if (show && AdornerLayer.GetAdorner(c) is null)
        {
            var tag = CreateTag();
            // The tag sits on the corner, partly outside the control: clipped to the control it showed only as a red sliver.
            AdornerLayer.SetIsClipEnabled(tag, false);
            // Adorners ignore the adorned control's visibility; hiding a panel always runs a layout pass, so follow it there.
            tag.LayoutUpdated += (_, _) =>
            {
                if (tag.IsVisible != c.IsEffectivelyVisible)
                {
                    tag.IsVisible = c.IsEffectivelyVisible;
                }
            };
            AdornerLayer.SetAdorner(c, tag);
        }
        else if (!show && AdornerLayer.GetAdorner(c) is not null)
        {
            AdornerLayer.SetAdorner(c, null);
        }
    }

    public static void MarkSeen(Control c)
    {
        if (Settings is { } s && GetFeature(c) is { Length: > 0 } id && s.SeenFeatures.Add(id))
        {
            s.Save();
        }

        Refresh(c);
    }

    private static Control CreateTag() => new Border
    {
        Background = new SolidColorBrush(Color.Parse("#E5484D")),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(4, 0, 4, 1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, -7, -6, 0),
        IsHitTestVisible = false,
        Child = new TextBlock { Text = "NEW", FontSize = 8.5, FontWeight = FontWeight.Bold, Foreground = Brushes.White },
    };
}
