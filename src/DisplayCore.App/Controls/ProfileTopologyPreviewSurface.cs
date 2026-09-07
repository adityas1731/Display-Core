using DisplayCore.Application.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App.Controls;

public sealed class ProfileTopologyPreviewSurface : Canvas
{
    private IReadOnlyList<NormalizedDisplayTile> _layout = [];

    public ProfileTopologyPreviewSurface() => SizeChanged += (_, _) => Render();

    public void Show(ProfilePreview? preview)
    {
        _layout = preview?.EnabledLayout ?? [];
        Render();
    }

    public void RefreshTheme() => Render();

    private void Render()
    {
        Children.Clear();
        if (_layout.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        var maxX = _layout.Max(tile => tile.X + tile.Width);
        var maxY = _layout.Max(tile => tile.Y + tile.Height);
        var unit = Math.Min((ActualWidth - 16) / Math.Max(maxX, 0.0001),
            (ActualHeight - 16) / Math.Max(maxY, 0.0001));
        var originX = (ActualWidth - maxX * unit) / 2;
        var originY = (ActualHeight - maxY * unit) / 2;
        foreach (var tile in _layout)
        {
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(new TextBlock
            {
                Text = tile.Display.Name,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush")
            });
            if (tile.Display.IsPrimary && tile.Height * unit >= 60)
                content.Children.Add(new TextBlock
                {
                    Text = "Primary",
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = ResourceBrush("DisplayCoreAccentBrush")
                });
            var border = new Border
            {
                Width = Math.Max(1, tile.Width * unit - 4), Height = Math.Max(1, tile.Height * unit - 4),
                BorderThickness = new Thickness(tile.Display.IsPrimary ? 2 : 1),
                BorderBrush = ResourceBrush(tile.Display.IsPrimary
                    ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
                Background = ResourceBrush("DisplayCoreDisplaySurfaceBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Child = content
            };
            SetLeft(border, originX + tile.X * unit + 2);
            SetTop(border, originY + tile.Y * unit + 2);
            Children.Add(border);
            AutomationProperties.SetName(border, tile.Display.Name + (tile.Display.IsPrimary ? ", primary" : string.Empty));
        }
    }

    private static Brush ResourceBrush(string key) =>
        (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];
}
