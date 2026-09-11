using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App.Controls;

internal static class MonitorPreviewVisual
{
    public static Border Create(
        double width,
        double height,
        Brush surface,
        Brush outline,
        Thickness outlineThickness,
        CornerRadius cornerRadius,
        ImageSource? wallpaper)
    {
        Brush background = surface;
        if (wallpaper is not null)
        {
            background = new ImageBrush
            {
                ImageSource = wallpaper,
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center
            };
        }

        return new Border
        {
            Width = width,
            Height = height,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            Background = background,
            BorderBrush = outline,
            BorderThickness = outlineThickness,
            CornerRadius = cornerRadius
        };
    }
}
