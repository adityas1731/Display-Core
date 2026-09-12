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
        var equivalent = _layout.SequenceEqual(next);
        if (equivalent) return;
        _layout = next;
        RebuildContent();
    }

    public void RefreshTheme()
    {
        var surface = ResourceBrush("DisplayCoreDisplaySurfaceBrush");
        var border = ResourceBrush("DisplayCoreBorderBrush");
        foreach (var visual in _visuals)
        {
            if (!visual.HasWallpaper) visual.Screen.Background = surface;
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
                wallpaper);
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
            _visuals.Add(new(tile, container, screen, caption, wallpaper is not null));
            AutomationProperties.SetName(container,
                tile.Display.Name + (tile.Display.IsPrimary ? ", primary" : string.Empty));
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
            visual.Container.Width = width;
            visual.Container.RowDefinitions[0].Height = new GridLength(height);
            SetLeft(visual.Container, originX + visual.Tile.X * unit + 2);
            SetTop(visual.Container, originY + visual.Tile.Y * unit + 2);
        }
    }

    private Brush ResourceBrush(string key) => ThemePalette.Brush(this, key);

    private sealed record TileVisual(NormalizedDisplayTile Tile, Grid Container, Border Screen,
        TextBlock Caption, bool HasWallpaper);
}
