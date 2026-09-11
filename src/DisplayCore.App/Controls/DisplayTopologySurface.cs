using DisplayCore.Application.Presentation;
using DisplayCore.Core.Displays;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App.Controls;

public sealed class DisplayTopologySurface : Canvas
{
    private const double MetadataHeight = 58;
    private const double SafeInset = 4;
    private const double MonitorGap = 2;
    private DisplayTopologyViewModel? _model;
    private int _renderedRevision = -1;
    private DisplayIdentity? _renderedSelection;

    public bool FitHeightToTopology { get; set; }

    public DisplayTopologySurface()
    {
        SizeChanged += (_, _) =>
        {
            UpdateAdaptiveHeight();
            Render();
        };
        ActualThemeChanged += (_, _) => Render();
    }

    public event EventHandler? SelectionChanged;

    public void Show(DisplayTopologyViewModel model)
    {
        _model = model;
        UpdateAdaptiveHeight();
        if (_renderedRevision == model.Revision && _renderedSelection == model.SelectedIdentity) return;
        Render();
    }

    public void RefreshTheme() => Render();

    private void UpdateAdaptiveHeight()
    {
        if (!FitHeightToTopology || ActualWidth <= 0 || _model is null) return;
        var layout = _model.Normalize();
        if (layout.Count == 0) return;
        var minX = layout.Min(tile => tile.X);
        var minY = layout.Min(tile => tile.Y);
        var topologyWidth = layout.Max(tile => tile.X + tile.Width) - minX;
        var topologyHeight = layout.Max(tile => tile.Y + tile.Height) - minY;
        var target = TopologyViewportPresentation.HeightForWidth(
            ActualWidth, topologyWidth, topologyHeight);
        if (!double.IsFinite(Height) || Math.Abs(Height - target) > .5) Height = target;
    }

    private void Render()
    {
        Children.Clear();
        _renderedRevision = _model?.Revision ?? -1;
        _renderedSelection = _model?.SelectedIdentity;
        var layout = _model?.Normalize() ?? [];
        if (layout.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        var minX = layout.Min(tile => tile.X);
        var minY = layout.Min(tile => tile.Y);
        var maxX = layout.Max(tile => tile.X + tile.Width);
        var maxY = layout.Max(tile => tile.Y + tile.Height);
        var topologyWidth = Math.Max(maxX - minX, 0.0001);
        var topologyHeight = Math.Max(maxY - minY, 0.0001);
        var usableWidth = Math.Max(1, ActualWidth - SafeInset * 2);
        usableWidth = Math.Min(usableWidth, TopologyViewportPresentation.MaximumCompositionWidth);
        var viewportLeft = (ActualWidth - usableWidth) / 2;
        var usableHeight = Math.Max(1, ActualHeight - SafeInset * 2);
        var screenHeight = Math.Max(1, usableHeight - MetadataHeight);
        var unit = Math.Min(usableWidth / topologyWidth, screenHeight / topologyHeight);
        var originX = viewportLeft + (usableWidth - topologyWidth * unit) / 2 - minX * unit;
        var originY = SafeInset + (usableHeight - (topologyHeight * unit + MetadataHeight)) / 2
            - minY * unit;
        foreach (var tile in layout)
        {
            var display = CreateDisplay(tile.Display,
                Math.Max(1, tile.Width * unit - MonitorGap * 2),
                Math.Max(1, tile.Height * unit - MonitorGap * 2));
            SetLeft(display, originX + tile.X * unit + MonitorGap);
            SetTop(display, originY + tile.Y * unit + MonitorGap);
            Children.Add(display);
        }
    }

    private FrameworkElement CreateDisplay(DisplayPresentation display, double width, double height)
    {
        var selected = display.Identity == _model?.SelectedIdentity;
        ImageSource? wallpaper = null;
        if (display.CurrentWallpaperAvailable
            && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
            && WallpaperImageSourceCache.Get(display.CurrentWallpaperPath, 480) is { } source)
            wallpaper = source;
        var screen = MonitorPreviewVisual.Create(
            width,
            height,
            ResourceBrush("DisplayCoreDisplaySurfaceBrush"),
            ResourceBrush(selected ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
            new Thickness(selected ? 2 : 1),
            new CornerRadius(8),
            wallpaper);

        var button = new Button
        {
            Tag = display.Identity, Content = screen, Width = width, Height = height,
            MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            UseSystemFocusVisuals = true
        };
        button.Click += TileClicked;

        var caption = new StackPanel { Spacing = 2, Margin = new Thickness(3, 4, 3, 0) };
        caption.Children.Add(new TextBlock
        {
            Text = display.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 12, Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            TextAlignment = TextAlignment.Center
        });
        caption.Children.Add(new TextBlock
        {
            Text = $"{display.Resolution.Width} × {display.Resolution.Height} · {FormatRefreshRate(display)}",
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataTextStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            TextAlignment = TextAlignment.Center
        });
        if (display.IsPrimary || selected)
        {
            var badges = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            if (display.IsPrimary) badges.Children.Add(CreateBadge("Primary", accent: false));
            if (selected) badges.Children.Add(CreateBadge("Selected", accent: true));
            caption.Children.Add(badges);
        }

        var container = new Grid { Width = width };
        container.RowDefinitions.Add(new() { Height = new GridLength(height) });
        container.RowDefinitions.Add(new() { Height = GridLength.Auto });
        container.Children.Add(button);
        Grid.SetRow(caption, 1);
        container.Children.Add(caption);

        AutomationProperties.SetName(button,
            $"{display.Name}, {display.Resolution.Width} by {display.Resolution.Height}, "
            + $"{(display.IsPrimary ? "primary display" : "display")}, position {display.Position.X}, {display.Position.Y}"
            + (selected ? ", selected" : string.Empty));
        AutomationProperties.SetHelpText(button, selected
            ? "Selected physical display. Its information is shown below."
            : "Select this physical display to view its information.");
        return container;
    }

    private static string FormatRefreshRate(DisplayPresentation display) =>
        display.RefreshRate.Hertz is { } hertz ? $"{hertz:0.##} Hz" : "Unavailable";

    private Border CreateBadge(string text, bool accent) => new()
    {
        Background = ResourceBrush(accent ? "DisplayCoreAccentSoftBrush" : "DisplayCoreBadgeBrush"),
        BorderBrush = ResourceBrush(accent ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(6, 1, 6, 1),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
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

    private Brush ResourceBrush(string key) => ThemePalette.Brush(this, key);
}
