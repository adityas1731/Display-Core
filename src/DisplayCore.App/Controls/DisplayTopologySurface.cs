using DisplayCore.Application.Presentation;
using DisplayCore.Core.Displays;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App.Controls;

public sealed class DisplayTopologySurface : Canvas
{
    private DisplayTopologyViewModel? _model;

    public DisplayTopologySurface() => SizeChanged += (_, _) => Render();

    public event EventHandler? SelectionChanged;

    public void Show(DisplayTopologyViewModel model)
    {
        _model = model;
        Render();
    }

    public void RefreshTheme() => Render();

    private void Render()
    {
        Children.Clear();
        var layout = _model?.Normalize() ?? [];
        if (layout.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        const double inset = 12;
        var availableWidth = Math.Max(1, ActualWidth - inset * 2);
        var availableHeight = Math.Max(1, ActualHeight - inset * 2);
        var maxX = layout.Max(tile => tile.X + tile.Width);
        var maxY = layout.Max(tile => tile.Y + tile.Height);
        var unit = Math.Min(availableWidth / Math.Max(maxX, 0.0001),
            availableHeight / Math.Max(maxY, 0.0001));
        var originX = (ActualWidth - maxX * unit) / 2;
        var originY = (ActualHeight - maxY * unit) / 2;
        foreach (var tile in layout)
        {
            var button = CreateButton(tile.Display,
                Math.Max(1, tile.Width * unit - 6), Math.Max(1, tile.Height * unit - 6));
            SetLeft(button, originX + tile.X * unit + 3);
            SetTop(button, originY + tile.Y * unit + 3);
            Children.Add(button);
        }
    }

    private Button CreateButton(DisplayPresentation display, double width, double height)
    {
        var selected = display.Identity == _model?.SelectedIdentity;
        var content = new StackPanel { Spacing = 6, Margin = new Thickness(5) };
        content.Children.Add(new TextBlock
        {
            Text = display.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 14, Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap
        });
        if (height >= 72)
            content.Children.Add(new TextBlock
            {
                Text = $"{display.Resolution.Width} × {display.Resolution.Height}",
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataTextStyle"]
            });
        if (height >= 88 && (display.IsPrimary || selected))
        {
            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            if (display.IsPrimary) badges.Children.Add(CreateBadge("Primary", accent: false));
            if (selected) badges.Children.Add(CreateBadge("Selected", accent: true));
            content.Children.Add(badges);
        }
        var button = new Button
        {
            Tag = display.Identity, Content = content, Width = width, Height = height,
            MinWidth = 0, MinHeight = 0, Padding = new Thickness(4), CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = ResourceBrush(selected ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
            Background = ResourceBrush(selected ? "DisplayCoreDisplaySelectedBrush" : "DisplayCoreDisplaySurfaceBrush"),
            UseSystemFocusVisuals = true
        };
        button.Click += TileClicked;
        AutomationProperties.SetName(button,
            $"{display.Name}, {display.Resolution.Width} by {display.Resolution.Height}, "
            + $"{(display.IsPrimary ? "primary display" : "display")}, position {display.Position.X}, {display.Position.Y}"
            + (selected ? ", selected" : string.Empty));
        AutomationProperties.SetHelpText(button, selected
            ? "Selected physical display. Its information is shown below."
            : "Select this physical display to view its information.");
        return button;
    }

    private static Border CreateBadge(string text, bool accent) => new()
    {
        Background = ResourceBrush(accent ? "DisplayCoreAccentSoftBrush" : "DisplayCoreBadgeBrush"),
        BorderBrush = ResourceBrush(accent ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(6, 2, 6, 2),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ResourceBrush(accent ? "DisplayCoreAccentBrush" : "DisplayCoreTextSecondaryBrush")
        }
    };

    private void TileClicked(object sender, RoutedEventArgs args)
    {
        if (_model is not null && sender is Button { Tag: DisplayIdentity identity } && _model.Select(identity))
        {
            Render();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static Brush ResourceBrush(string key) =>
        (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];
}
