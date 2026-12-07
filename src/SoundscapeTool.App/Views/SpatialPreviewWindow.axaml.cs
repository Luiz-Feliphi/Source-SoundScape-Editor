using Avalonia.Controls;

namespace SoundscapeTool.App.Views;

/// <summary>The Spatial Preview window; its DataContext is the preview's <c>SpatialPreviewViewModel</c>.</summary>
public partial class SpatialPreviewWindow : Window
{
    public SpatialPreviewWindow()
    {
        InitializeComponent();
        Opened += (_, _) => MapControl.Focus(); // WASD goes to the map straight away
    }
}
