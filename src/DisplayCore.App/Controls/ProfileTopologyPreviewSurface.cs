using DisplayCore.Application.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App.Controls;

public sealed class ProfileTopologyPreviewSurface : Canvas
{
    private const double CaptionHeight = 14;
    private IReadOnlyList<NormalizedDisplayTile> _layout = [];
    private readonly List<TileVisual> _visuals = [];
    private bool _showCaptions = true;

    public bool ShowCaptions
    {
        get => _showCaptions;
        set
        {
            if (_showCaptions == value) return;
            _showCaptions = value;
            foreach (var visual in _visuals)
                visual.Caption.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateGeometry();
        }
    }

    public ProfileTopologyPreviewSurface()
    {
        SizeChanged += (_, args) =>
        {
            UpdateGeometry();
        };
        ActualThemeChanged += (_, _) => RefreshTheme();
    }

    public void Show(ProfilePreview? preview, IEnumerable<DisplayPresentation>? currentDisplays = null)
    {
        var wallpapers = (currentDisplays ?? []).Where(display => display.Identity is not null)
            .ToDictionary(display => display.Identity!.Value,
                display => (display.CurrentWallpaperPath, display.CurrentWallpaperAvailable));
        var next = preview?.EnabledLayout.Select(tile => tile with
        {
            Display = tile.Display with
            {
                CurrentWallpaperPath = tile.Display.Identity is { } id
                    ? wallpapers.GetValueOrDefault(id).CurrentWallpaperPath : null,
                CurrentWallpaperAvailable = tile.Display.Identity is { } identity
                    && wallpapers.GetValueOrDefault(identity).CurrentWallpaperAvailable
            }
        }).ToArray() ?? [];
        if (CanReuseVisuals(next))
        {
            UpdateContent(next);
            return;
        }
        _layout = next;
        RebuildContent();
    }

    public void RefreshTheme()
    {
        var surface = ResourceBrush("DisplayCoreDisplaySurfaceBrush");
        var border = ResourceBrush("DisplayCoreBorderBrush");
        foreach (var visual in _visuals)
        {
            if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            {
                visual.Image.Visibility = Visibility.Collapsed;
            }
            else visual.Image.Visibility = Visibility.Visible;
            visual.Screen.Background = surface;
            visual.Screen.BorderBrush = border;
            visual.Caption.Foreground = ResourceBrush(visual.Tile.Display.IsPrimary
                ? "DisplayCoreAccentBrush" : "DisplayCoreTextSecondaryBrush");
        }
    }

    private void RebuildContent()
    {
        Children.Clear();
        _visuals.Clear();
        foreach (var tile in _layout)
        {
            ImageSource? wallpaper = null;
            if (tile.Display.CurrentWallpaperAvailable
                && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
                && WallpaperImageSourceCache.Get(tile.Display.CurrentWallpaperPath, 320) is { } source)
                wallpaper = source;
            var screen = MonitorPreviewVisual.Create(
                1,
                1,
                ResourceBrush("DisplayCoreDisplaySurfaceBrush"),
                ResourceBrush("DisplayCoreBorderBrush"),
                new Thickness(1),
                new CornerRadius(6),
                null);
            var image = new Image
            {
                Source = wallpaper,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            screen.Child = image;
            var caption = new TextBlock
            {
                Text = tile.Display.Name + (tile.Display.IsPrimary ? " · Primary" : string.Empty),
                FontSize = 9,
                Foreground = ResourceBrush(tile.Display.IsPrimary
                    ? "DisplayCoreAccentBrush" : "DisplayCoreTextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(1, 1, 1, 0),
                Visibility = ShowCaptions ? Visibility.Visible : Visibility.Collapsed
            };
            var container = new Grid { Width = 1 };
            container.RowDefinitions.Add(new() { Height = new GridLength(1) });
            container.RowDefinitions.Add(new() { Height = GridLength.Auto });
            container.Children.Add(screen);
            Grid.SetRow(caption, 1);
            container.Children.Add(caption);
            Children.Add(container);
            _visuals.Add(new(tile, container, screen, image, caption));
            AutomationProperties.SetName(container,
                tile.Display.Name + (tile.Display.IsPrimary ? ", primary" : string.Empty));
        }
        UpdateGeometry();
    }

    private bool CanReuseVisuals(IReadOnlyList<NormalizedDisplayTile> next)
    {
        if (_visuals.Count != next.Count || _layout.Count != next.Count) return false;
        for (var index = 0; index < next.Count; index++)
            if (_layout[index].Display.Identity != next[index].Display.Identity) return false;
        return true;
    }

    private void UpdateContent(IReadOnlyList<NormalizedDisplayTile> next)
    {
        _layout = next;
        for (var index = 0; index < next.Count; index++)
        {
            var visual = _visuals[index];
            var tile = next[index];
            visual.Tile = tile;
            visual.Caption.Text = tile.Display.Name
                + (tile.Display.IsPrimary ? " · Primary" : string.Empty);
            visual.Caption.Foreground = ResourceBrush(tile.Display.IsPrimary
                ? "DisplayCoreAccentBrush" : "DisplayCoreTextSecondaryBrush");
            AutomationProperties.SetName(visual.Container,
                tile.Display.Name + (tile.Display.IsPrimary ? ", primary" : string.Empty));

            if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            {
                visual.Image.Visibility = Visibility.Collapsed;
            }
            else if (tile.Display.CurrentWallpaperAvailable
                && WallpaperImageSourceCache.Get(tile.Display.CurrentWallpaperPath, 320) is { } source)
            {
                visual.Image.Visibility = Visibility.Visible;
                if (!ReferenceEquals(visual.Image.Source, source)) visual.Image.Source = source;
            }
            // Preserve the last valid source when a display is temporarily absent or Windows is
            // between wallpaper observations. A later valid path replaces it without blanking first.
            else visual.Image.Visibility = Visibility.Visible;
        }
        UpdateGeometry();
    }

    private void UpdateGeometry()
    {
        if (_layout.Count == 0 || _visuals.Count != _layout.Count
            || ActualWidth <= 0 || ActualHeight <= 0) return;

        var maxX = _layout.Max(tile => tile.X + tile.Width);
        var maxY = _layout.Max(tile => tile.Y + tile.Height);
        var captionHeight = ShowCaptions ? CaptionHeight : 0;
        var unit = Math.Min((ActualWidth - 12) / Math.Max(maxX, 0.0001),
            Math.Max(1, ActualHeight - 12 - captionHeight) / Math.Max(maxY, 0.0001));
        var originX = (ActualWidth - maxX * unit) / 2;
        var originY = (ActualHeight - (maxY * unit + captionHeight)) / 2;

        foreach (var visual in _visuals)
        {
            var width = Math.Max(1, visual.Tile.Width * unit - 4);
            var height = Math.Max(1, visual.Tile.Height * unit - 4);
            visual.Screen.Width = width;
            visual.Screen.Height = height;
            visual.Image.Width = Math.Max(0, width - 2);
            visual.Image.Height = Math.Max(0, height - 2);
            visual.Container.Width = width;
            visual.Container.RowDefinitions[0].Height = new GridLength(height);
            SetLeft(visual.Container, originX + visual.Tile.X * unit + 2);
            SetTop(visual.Container, originY + visual.Tile.Y * unit + 2);
        }
    }

    private Brush ResourceBrush(string key) => ThemePalette.Brush(this, key);

    private sealed class TileVisual(NormalizedDisplayTile tile, Grid container, Border screen,
        Image image, TextBlock caption)
    {
        public NormalizedDisplayTile Tile { get; set; } = tile;
        public Grid Container { get; } = container;
        public Border Screen { get; } = screen;
        public Image Image { get; } = image;
        public TextBlock Caption { get; } = caption;
    }
}
