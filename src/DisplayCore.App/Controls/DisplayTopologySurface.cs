using DisplayCore.Application.Presentation;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace DisplayCore.App.Controls;

public sealed class DisplayTopologySurface : Canvas
{
    private const double MetadataHeight = 58;
    private const double SafeInset = 4;
    private const double TopologyOuterMargin = 28;
    private const double DragSnapZone = 18;
    private const double MonitorGap = 2;
    private const double NumberBadgeAreaHeight = 44;
    private DisplayTopologyViewModel? _model;
    private int _renderedRevision = -1;
    private DisplayIdentity? _renderedSelection;
    private IReadOnlyList<NormalizedDisplayTile> _layout = [];
    private readonly List<TileVisual> _visuals = [];
    private readonly DisplayLayoutDragSession _drag = new();
    private IReadOnlyList<DisplayLayoutRectangle> _dragBaseline = [];
    private IReadOnlyDictionary<DisplayIdentity, DesktopPosition> _lastReflowPositions =
        new Dictionary<DisplayIdentity, DesktopPosition>();
    private double _layoutUnit = 1;
    private double _dragUnit = 1;

    public bool FitHeightToTopology { get; set; }
    public double MaximumCompositionWidth { get; set; } = TopologyViewportPresentation.MaximumCompositionWidth;
    public bool IsInteractive { get; set; }
    public bool ShowDisplayNumbers { get; set; } = true;

    // Keep the same camera bounds on Dashboard and Displays. Hiding the numbers
    // must not enlarge the screen previews by giving their reserved space back.
    private double DisplayNumberAreaHeight => NumberBadgeAreaHeight;

    public DisplayTopologySurface()
    {
        SizeChanged += (_, _) =>
        {
            UpdateAdaptiveHeight();
            UpdateGeometry();
        };
        ActualThemeChanged += (_, _) => Render();
    }

    public event EventHandler? SelectionChanged;
    public event EventHandler? LayoutChanged;
    public event EventHandler? InvalidLayoutRejected;

    public void Show(DisplayTopologyViewModel model)
    {
        _model = model;
        UpdateAdaptiveHeight();
        if (_renderedRevision == model.Revision && _renderedSelection == model.SelectedIdentity) return;
        Render();
    }

    public void RefreshTheme() => Render();

    public void RefreshLayout()
    {
        _layout = _model?.Normalize() ?? [];
        UpdateGeometry();
    }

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
            ActualWidth, topologyWidth, topologyHeight) + DisplayNumberAreaHeight;
        if (!double.IsFinite(Height) || Math.Abs(Height - target) > .5) Height = target;
    }

    private void Render()
    {
        _renderedRevision = _model?.Revision ?? -1;
        _renderedSelection = _model?.SelectedIdentity;
        _layout = _model?.Normalize() ?? [];
        var previous = _visuals.ToList();
        var reuse = DisplayVisualContinuity.MatchReusableIndices(
            previous.Select(candidate => candidate.Display).ToArray(),
            _layout.Select(tile => tile.Display).ToArray());
        var retained = new HashSet<int>();
        _visuals.Clear();
        for (var index = 0; index < _layout.Count; index++)
        {
            var tile = _layout[index];
            var reusableIndex = reuse[index];
            var visual = reusableIndex >= 0 ? previous[reusableIndex] : null;
            if (visual is null)
            {
                visual = CreateDisplay(tile.Display, 1, 1);
                Children.Add(visual.Container);
            }
            else
            {
                retained.Add(reusableIndex);
                UpdateDisplay(visual, tile.Display);
            }
            _visuals.Add(visual);
        }
        for (var index = 0; index < previous.Count; index++)
            if (!retained.Contains(index)) Children.Remove(previous[index].Container);
        UpdateGeometry();
    }

    private void UpdateGeometry(double? preferredScale = null, bool animateReflow = false)
    {
        var layout = _layout;
        if (layout.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0 || _model is null) return;
        var previous = animateReflow
            ? _visuals.ToDictionary(visual => visual,
                visual => (Left: GetLeft(visual.Container), Top: GetTop(visual.Container)))
            : null;
        var usableWidth = Math.Max(1, ActualWidth - SafeInset * 2);
        usableWidth = Math.Min(usableWidth, MaximumCompositionWidth);
        var viewportLeft = (ActualWidth - usableWidth) / 2;
        var numberAreaHeight = DisplayNumberAreaHeight;
        var usableHeight = Math.Max(1, ActualHeight - SafeInset * 2 - numberAreaHeight);
        var screenHeight = Math.Max(1, usableHeight - MetadataHeight);
        var rectangles = _model.Displays.Where(display => display.Identity is not null)
            .Select(display =>
            {
                var size = DisplayLayoutGeometry.LogicalSize(display.Resolution, display.Orientation);
                return new DisplayLayoutRectangle(display.Identity!.Value, display.Position.X,
                    display.Position.Y, size.Width, size.Height);
            }).ToArray();
        var viewport = DisplayTopologyViewportTransform.Create(rectangles, usableWidth,
            screenHeight, TopologyOuterMargin, preferredScale);
        _layoutUnit = viewport.Scale;
        for (var index = 0; index < layout.Count; index++)
        {
            var tile = layout[index];
            var visual = _visuals[index];
            var display = tile.Display;
            var size = DisplayLayoutGeometry.LogicalSize(display.Resolution, display.Orientation);
            var position = viewport.ToPreview(display.Position);
            var width = Math.Max(1, Math.Round(size.Width * viewport.Scale - MonitorGap * 2));
            var height = Math.Max(1, Math.Round(size.Height * viewport.Scale - MonitorGap * 2));
            visual.Container.Width = visual.Button.Width = visual.Screen.Width = width;
            visual.Button.Height = visual.Screen.Height = height;
            visual.Container.RowDefinitions[0].Height = new GridLength(numberAreaHeight);
            visual.Container.RowDefinitions[1].Height = new GridLength(height);
            SetLeft(visual.Container, Math.Round(viewportLeft + position.X + MonitorGap));
            SetTop(visual.Container, Math.Round(SafeInset + numberAreaHeight + position.Y
                + MonitorGap - numberAreaHeight));
        }
        if (previous is not null && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            foreach (var visual in _visuals.Where(item => item.Display.Identity != _drag.DisplayId))
                if (previous.TryGetValue(visual, out var old))
                    AnimateTranslation(visual, old.Left, old.Top, TimeSpan.FromMilliseconds(180));
    }

    private TileVisual CreateDisplay(DisplayPresentation display, double width, double height)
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

        var number = new TextBlock
        {
            Text = display.DisplayNumber > 0 ? display.DisplayNumber.ToString() : "•",
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = (FontFamily)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreFontFamily"],
            Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            UseLayoutRounding = true
        };
        var numberIndicator = new Border
        {
            Width = 26,
            Height = 4,
            Background = ResourceBrush(selected ? "DisplayCoreAccentBrush" : "DisplayCoreBorderBrush"),
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            UseLayoutRounding = true
        };
        var numberContent = new StackPanel
        {
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        numberContent.Children.Add(number);
        numberContent.Children.Add(numberIndicator);
        var numberBadge = new Border
        {
            Width = 42,
            Height = 42,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            UseLayoutRounding = true,
            Visibility = ShowDisplayNumbers ? Visibility.Visible : Visibility.Collapsed,
            Child = numberContent
        };
        var screenHost = new Grid();
        // The whole tile owns pointer routing. Child imagery and labels are presentation-only
        // so they can never become separate drag targets.
        screenHost.IsHitTestVisible = false;
        screenHost.Children.Add(screen);
        var button = new Button
        {
            Tag = display.Identity, Content = screenHost, Width = width, Height = height,
            MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            UseSystemFocusVisuals = true,
            UseLayoutRounding = true
        };
        button.RenderTransformOrigin = new Point(.5, .5);
        button.Click += TileClicked;
        ToolTipService.SetToolTip(button, IsInteractive
            ? "Select this display or drag to rearrange it" : "Select this display");

        var caption = new StackPanel { Spacing = 2, Margin = new Thickness(3, 4, 3, 0) };
        caption.Children.Add(new TextBlock
        {
            Text = display.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI"),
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

        var container = new Grid { Width = width, Tag = display.Identity, UseLayoutRounding = true };
        container.RenderTransformOrigin = new Point(.5, .5);
        container.RowDefinitions.Add(new() { Height = new GridLength(DisplayNumberAreaHeight) });
        container.RowDefinitions.Add(new() { Height = new GridLength(height) });
        container.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetRow(button, 1);
        container.Children.Add(button);
        Grid.SetRow(numberBadge, 0);
        container.Children.Add(numberBadge);
        Grid.SetRow(caption, 2);
        container.Children.Add(caption);
        // ButtonBase handles pointer events internally. handledEventsToo is required so a
        // press originating on the button or any child still reaches the tile drag owner.
        container.AddHandler(PointerPressedEvent, new PointerEventHandler(TilePointerPressed), true);
        container.AddHandler(PointerMovedEvent, new PointerEventHandler(TilePointerMoved), true);
        container.AddHandler(PointerReleasedEvent, new PointerEventHandler(TilePointerReleased), true);
        container.AddHandler(PointerCanceledEvent, new PointerEventHandler(TilePointerCanceled), true);

        AutomationProperties.SetName(button,
            $"{display.Name}, {display.Resolution.Width} by {display.Resolution.Height}, "
            + $"{(display.IsPrimary ? "primary display" : "display")}, position {display.Position.X}, {display.Position.Y}"
            + (selected ? ", selected" : string.Empty));
        AutomationProperties.SetHelpText(button, selected
            ? "Selected physical display. Its information is shown below."
            : "Select this physical display to view its information.");
        return new(display, container, button, screen, caption, numberBadge, number, numberIndicator);
    }

    private void UpdateDisplay(TileVisual visual, DisplayPresentation display)
    {
        var selected = display.Identity == _model?.SelectedIdentity;
        var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        if (highContrast)
            visual.Screen.Background = ResourceBrush("DisplayCoreDisplaySurfaceBrush");
        else if (display.CurrentWallpaperAvailable
            && WallpaperImageSourceCache.Get(display.CurrentWallpaperPath, 480) is { } source)
            MonitorPreviewVisual.SetWallpaper(visual.Screen, source);
        else if (visual.Screen.Background is not ImageBrush)
            visual.Screen.Background = ResourceBrush("DisplayCoreDisplaySurfaceBrush");
        visual.Screen.BorderBrush = ResourceBrush(selected ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush");
        visual.Screen.BorderThickness = new Thickness(selected ? 2 : 1);
        var name = (TextBlock)visual.Caption.Children[0];
        name.Text = display.Name;
        name.Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush");
        ((TextBlock)visual.Caption.Children[1]).Text =
            $"{display.Resolution.Width} × {display.Resolution.Height} · {FormatRefreshRate(display)}";
        visual.Number.Text = display.DisplayNumber > 0 ? display.DisplayNumber.ToString() : "•";
        visual.NumberBadge.Visibility = ShowDisplayNumbers ? Visibility.Visible : Visibility.Collapsed;
        visual.Number.Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush");
        visual.NumberIndicator.Background = ResourceBrush(selected
            ? "DisplayCoreAccentBrush" : "DisplayCoreBorderBrush");
        // Only metadata changes here; the screen and its decoded image remain attached.
        if (visual.Caption.Children.Count > 2) visual.Caption.Children.RemoveAt(2);
        if (display.IsPrimary || selected)
        {
            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Center };
            if (display.IsPrimary) badges.Children.Add(CreateBadge("Primary", false));
            if (selected) badges.Children.Add(CreateBadge("Selected", true));
            visual.Caption.Children.Add(badges);
        }
        visual.Button.Tag = display.Identity;
        visual.Container.Tag = display.Identity;
        AutomationProperties.SetName(visual.Button,
            $"{display.Name}, {display.Resolution.Width} by {display.Resolution.Height}, "
            + $"{(display.IsPrimary ? "primary display" : "display")}, position {display.Position.X}, {display.Position.Y}"
            + (selected ? ", selected" : string.Empty));
        AutomationProperties.SetHelpText(visual.Button, selected
            ? "Selected physical display. Its information is shown below."
            : "Select this physical display to view its information.");
        visual.Display = display;
    }

    private sealed class TileVisual(DisplayPresentation display, Grid container, Button button,
        Border screen, StackPanel caption, Border numberBadge, TextBlock number,
        Border numberIndicator)
    {
        public DisplayPresentation Display { get; set; } = display;
        public Grid Container { get; } = container;
        public Button Button { get; } = button;
        public Border Screen { get; } = screen;
        public StackPanel Caption { get; } = caption;
        public Border NumberBadge { get; } = numberBadge;
        public TextBlock Number { get; } = number;
        public Border NumberIndicator { get; } = numberIndicator;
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
        UseLayoutRounding = true,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI"),
            Foreground = ResourceBrush(accent ? "DisplayCoreAccentBrush" : "DisplayCoreTextSecondaryBrush"),
            TextAlignment = TextAlignment.Center,
            UseLayoutRounding = true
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

    private void TilePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!IsInteractive || _model is null || sender is not FrameworkElement { Tag: DisplayIdentity identity }
            || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _model.Select(identity);
        var point = args.GetCurrentPoint(this).Position;
        _drag.Begin(identity, _model.Displays.Single(display => display.Identity == identity).Position,
            point.X, point.Y);
        _dragBaseline = _model.Displays.Where(display => display.Identity is not null)
            .Select(display =>
            {
                var size = DisplayLayoutGeometry.LogicalSize(display.Resolution, display.Orientation);
                return new DisplayLayoutRectangle(display.Identity!.Value, display.Position.X,
                    display.Position.Y, size.Width, size.Height);
            }).ToArray();
        _dragUnit = _layoutUnit;
        _lastReflowPositions = new Dictionary<DisplayIdentity, DesktopPosition>();
        ((UIElement)sender).CapturePointer(args.Pointer);
        Render();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        args.Handled = true;
    }

    private void TilePointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!IsInteractive || _model is null || !_drag.IsActive
            || sender is not FrameworkElement || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = args.GetCurrentPoint(this).Position;
        if (!_drag.TryMove(point.X, point.Y, _dragUnit, out var identity, out var translated)) return;
        var display = _model.Displays.Single(item => item.Identity == identity);
        var size = DisplayLayoutGeometry.LogicalSize(display.Resolution, display.Orientation);
        var candidate = new DisplayLayoutRectangle(identity,
            translated.X, translated.Y, size.Width, size.Height);
        var others = _model.Displays.Where(item => item.Identity is not null && item.Identity != identity)
            .Select(item =>
            {
                var otherSize = DisplayLayoutGeometry.LogicalSize(item.Resolution, item.Orientation);
                return new DisplayLayoutRectangle(item.Identity!.Value, item.Position.X, item.Position.Y,
                    otherSize.Width, otherSize.Height);
            });
        var snapped = DisplayLayoutGeometry.Snap(candidate, others,
            Math.Max(1, (int)Math.Ceiling(DragSnapZone / _dragUnit)));
        var next = _dragBaseline.ToDictionary(item => item.DisplayId,
            item => item.DisplayId == identity
                ? snapped
                : new DesktopPosition(item.X, item.Y));
        var didReflow = DisplayLayoutGeometry.TryReflowInsertion(identity, _drag.Origin, snapped,
            _dragBaseline, out var reflowed);
        var animateReflow = didReflow && ReflowNeighboursChanged(identity, reflowed);
        if (didReflow)
        {
            next = reflowed.ToDictionary(item => item.Key, item => item.Value);
            _lastReflowPositions = next;
        }
        else
        {
            _lastReflowPositions = new Dictionary<DisplayIdentity, DesktopPosition>();
        }
        _model.SetPendingPositions(next);
        // Candidate coordinates remain native and pointer-derived. Recompute only the
        // preview camera so an expanding topology can pan instead of clipping at the
        // bounds that existed when the drag began.
        _layout = _model.Normalize();
        UpdateGeometry(_dragUnit, animateReflow);
        args.Handled = true;
    }

    private void TilePointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not FrameworkElement element
            || !_drag.End(out var identity, out var origin, out var moved)) return;
        element.ReleasePointerCapture(args.Pointer);
        if (moved && _model is not null && !_model.CompletePendingMove(identity, origin))
        {
            RefreshPendingGeometry(animate: true);
            InvalidLayoutRejected?.Invoke(this, EventArgs.Empty);
        }
        else if (moved)
        {
            RefreshPendingGeometry(animate: true);
        }
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        args.Handled = moved;
    }

    private void TilePointerCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (_model is null || !_drag.Cancel(out var identity, out var origin)) return;
        _model.MovePending(identity, origin);
        RefreshPendingGeometry();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshPendingGeometry(bool animate = false)
    {
        var previous = _visuals.ToDictionary(visual => visual,
            visual => (Left: GetLeft(visual.Container), Top: GetTop(visual.Container)));
        RefreshLayout();
        if (!animate || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        foreach (var visual in _visuals)
        {
            if (!previous.TryGetValue(visual, out var old)) continue;
            var left = GetLeft(visual.Container);
            var top = GetTop(visual.Container);
            if (!double.IsFinite(old.Left) || !double.IsFinite(old.Top)
                || !double.IsFinite(left) || !double.IsFinite(top)) continue;
            AnimateTranslation(visual, old.Left, old.Top, MotionPresentation.PageDuration);
        }
    }

    private bool ReflowNeighboursChanged(DisplayIdentity movingId,
        IReadOnlyDictionary<DisplayIdentity, DesktopPosition> positions) =>
        positions.Any(item => item.Key != movingId
            && (!_lastReflowPositions.TryGetValue(item.Key, out var previous) || previous != item.Value));

    private static void AnimateTranslation(TileVisual visual, double oldLeft, double oldTop,
        TimeSpan duration)
    {
        var left = GetLeft(visual.Container);
        var top = GetTop(visual.Container);
        if (!double.IsFinite(oldLeft) || !double.IsFinite(oldTop)
            || !double.IsFinite(left) || !double.IsFinite(top)
            || (Math.Abs(oldLeft - left) < .5 && Math.Abs(oldTop - top) < .5)) return;
        var transform = new TranslateTransform { X = oldLeft - left, Y = oldTop - top };
        visual.Container.RenderTransform = transform;
        var storyboard = new Storyboard();
        foreach (var (property, from) in new[] { ("X", transform.X), ("Y", transform.Y) })
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = 0,
                Duration = new Duration(duration),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, transform);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
        storyboard.Begin();
    }

    private Brush ResourceBrush(string key) => ThemePalette.Brush(this, key);
}
