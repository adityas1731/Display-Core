using System.Numerics;
using DisplayCore.App.Controls;
using DisplayCore.Application.Presentation;
using Microsoft.UI.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace DisplayCore.App;

public sealed partial class MainWindow
{
    private ProfileOrderPreferences? _profileOrder;
    private readonly Dictionary<Guid, Button> _profileDragHandles = [];
    private readonly DispatcherTimer _profileDragScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private ProfileDrag? _profileDrag;
    private Border? _profileDropSlot;
    private bool _savingProfileOrder;

    public void ConfigureProfileOrder(ProfileOrderPreferences order) => _profileOrder = order;

    private void InitializeProfileReordering()
    {
        _profileDragScrollTimer.Tick += (_, _) => ScrollProfileDrag();
        ProfileListHost.SizeChanged += (_, _) => CancelProfileDrag();
    }

    private Button CreateProfileDragHandle(Guid id, string name, Border row)
    {
        var handle = new ProfileDragHandle
        {
            Width = 28, Height = 32, MinWidth = 28, MinHeight = 32, Padding = new Thickness(7),
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreIconActionButtonStyle"],
            Tag = id,
            Content = AppIcon("DisplayCoreReorderIconSource", 14)
        };
        AutomationProperties.SetName(handle, $"Reorder {name}");
        AutomationProperties.SetHelpText(handle, "Drag to reorder. Alt + Up or Down moves one place. Escape cancels dragging.");
        ToolTipService.SetToolTip(handle, "Drag to reorder · Alt + Up/Down");
        handle.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) => BeginProfileDrag(handle, row, id, args)), true);
        handle.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(ProfileDragMoved), true);
        handle.DragReleased += ProfileDragReleased;
        handle.PointerCanceled += (_, _) => CancelProfileDrag();
        handle.PointerCaptureLost += (_, _) => CancelProfileDrag();
        handle.KeyDown += ProfileDragKeyDown;
        _profileDragHandles[id] = handle;
        return handle;
    }

    private void BeginProfileDrag(Button handle, Border row, Guid id, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(ProfileListHost);
        if (_savingProfileOrder || _profileOrder is null || !point.IsInContact
            || (args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)) return;
        CancelProfileDrag();
        if (!handle.CapturePointer(args.Pointer)) return;
        handle.Focus(FocusState.Pointer);
        var contentY = args.GetCurrentPoint(ProfileList).Position.Y;
        var rows = ProfileList.Children.OfType<Border>().ToArray();
        var rowTops = rows.Select(RowTop).ToArray();
        _profileDrag = new(id, row, handle, args.Pointer, contentY,
            contentY - point.Position.Y - ProfileListHost.VerticalOffset, RowTop(row), Array.IndexOf(rows, row),
            rows, rowTops, ProfileList.Spacing);
        row.RenderTransform = new CompositeTransform
        {
            CenterX = row.ActualWidth / 2, CenterY = row.ActualHeight / 2,
            ScaleX = new UISettings().AnimationsEnabled ? 1.01 : 1,
            ScaleY = new UISettings().AnimationsEnabled ? 1.01 : 1
        };
        row.Shadow = new ThemeShadow();
        row.Translation = new Vector3(0, 0, 16);
        Canvas.SetZIndex(row, 10);
        _profileDragScrollTimer.Start();
        UpdateProfileDrag(point.Position.X, point.Position.Y);
        args.Handled = true;
    }

    private void ProfileDragMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_profileDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId) return;
        var point = args.GetCurrentPoint(ProfileListHost).Position;
        UpdateProfileDrag(point.X, point.Y);
        args.Handled = true;
    }

    private void UpdateProfileDrag(double x, double y)
    {
        if (_profileDrag is not { } drag) return;
        drag.ViewportX = x; drag.ViewportY = y;
        var delta = y + ProfileListHost.VerticalOffset + drag.ContentOffset - drag.StartY;
        ((CompositeTransform)drag.Row.RenderTransform).TranslateY = delta;
        var destination = drag.Layout.Destination(drag.Source,
            drag.OriginY - drag.ListTop + delta + drag.Row.ActualHeight / 2);
        // Use original geometry, not TransformToVisual on rows currently moving.
        if (drag.PreviewDestination == destination) return;
        drag.Destination = destination;
        drag.PreviewDestination = destination;
        var preview = drag.Layout.Preview(drag.Source, destination);
        foreach (var sibling in drag.Siblings)
            sibling.MoveTo(preview.Offsets[sibling.Index], drag.AnimationsEnabled);
        if (_profileDropSlot is null)
        {
            _profileDropSlot = new Border
            {
                CornerRadius = new CornerRadius(10), IsHitTestVisible = false,
                BorderThickness = new Thickness(1), Opacity = .35
            };
            ProfileReorderOverlay.Children.Add(_profileDropSlot);
        }
        _profileDropSlot.BorderBrush = ResourceBrush("DisplayCoreAccentBrush");
        _profileDropSlot.Width = drag.Row.ActualWidth;
        _profileDropSlot.Height = preview.GapHeight;
        _profileDropSlot.Visibility = Visibility.Visible;
        Canvas.SetLeft(_profileDropSlot, 0);
        Canvas.SetTop(_profileDropSlot, drag.ListTop + preview.GapTop);
    }

    private void ScrollProfileDrag()
    {
        if (_profileDrag is not { } drag) return;
        // Keep the drop target under the pointer while scrolling long lists.
        var step = drag.ViewportY < 36 ? -8 : drag.ViewportY > ProfileListHost.ActualHeight - 36 ? 8 : 0;
        if (step == 0 || drag.ViewportX < 0 || drag.ViewportX > ProfileListHost.ActualWidth) return;
        var offset = Math.Clamp(ProfileListHost.VerticalOffset + step, 0, ProfileListHost.ScrollableHeight);
        if (Math.Abs(offset - ProfileListHost.VerticalOffset) < .1) return;
        ProfileListHost.ChangeView(null, offset, null, disableAnimation: true);
        UpdateProfileDrag(drag.ViewportX, drag.ViewportY);
    }

    private async void ProfileDragReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_profileDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId) return;
        var point = args.GetCurrentPoint(ProfileListHost).Position;
        UpdateProfileDrag(point.X, point.Y);
        var destination = drag.Destination;
        var inside = point.X >= 0 && point.X <= ProfileListHost.ActualWidth && point.Y >= 0 && point.Y <= ProfileListHost.ActualHeight;
        CancelProfileDrag();
        args.Handled = true;
        if (inside) await MoveProfileAsync(drag.Id, destination);
    }

    private async void ProfileDragKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && _profileDrag is not null)
        { CancelProfileDrag(); args.Handled = true; return; }
        if (sender is not Button { Tag: Guid id } || args.Key is not (VirtualKey.Up or VirtualKey.Down)
            || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down)) return;
        args.Handled = true;
        CancelProfileDrag();
        var ids = VisibleProfileIds();
        var index = ids.IndexOf(id);
        if (index >= 0) await MoveProfileAsync(id, index + (args.Key == VirtualKey.Up ? -1 : 1));
    }

    private List<Guid> VisibleProfileIds() => ProfileList.Children.OfType<Border>()
        .Select(row => row.Tag).OfType<Guid>().ToList();
    private double RowTop(Border row) => row.TransformToVisual(ProfileList).TransformPoint(new Point(0, 0)).Y;

    private async Task MoveProfileAsync(Guid id, int destination)
    {
        if (_profileOrder is null || _savingProfileOrder || _closed) return;
        _savingProfileOrder = true;
        try
        {
            if (await _profileOrder.MoveAsync(VisibleProfileIds(), id, destination, _lifetime.Token) && !_closed)
            {
                RenderProfiles();
                if (_profileDragHandles.TryGetValue(id, out var handle)) handle.Focus(FocusState.Programmatic);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (ProfileOrderException exception)
        {
            _logger.LogWarning(exception, "Profile order could not be saved.");
            if (!_closed) ShowMessage("Order wasn't saved", "Try moving the profile again.", InfoBarSeverity.Warning);
        }
        finally { _savingProfileOrder = false; }
    }

    private void CancelProfileDrag()
    {
        _profileDragScrollTimer.Stop();
        if (_profileDropSlot is not null) _profileDropSlot.Visibility = Visibility.Collapsed;
        if (_profileDrag is not { } drag) return;
        _profileDrag = null; // CaptureLost must not cancel a later drag.
        foreach (var sibling in drag.Siblings) sibling.Restore();
        drag.Row.RenderTransform = drag.OriginalTransform;
        drag.Row.Shadow = drag.OriginalShadow;
        drag.Row.Translation = drag.OriginalTranslation;
        Canvas.SetZIndex(drag.Row, drag.OriginalZIndex);
        drag.Handle.ReleasePointerCapture(drag.Pointer);
    }

    private sealed class ProfileDrag(Guid id, Border row, Button handle, Pointer pointer,
        double startY, double contentOffset, double originY, int source,
        Border[] rows, double[] rowTops, double spacing)
    {
        public Guid Id { get; } = id;
        public Border Row { get; } = row;
        public Button Handle { get; } = handle;
        public Pointer Pointer { get; } = pointer;
        public double StartY { get; } = startY;
        public double ContentOffset { get; } = contentOffset;
        public double OriginY { get; } = originY;
        public int Source { get; } = source;
        public int Destination { get; set; } = source;
        public int PreviewDestination { get; set; } = -1;
        public double ListTop { get; } = rowTops[0];
        public ProfileReorderLayout Layout { get; } = new(rows.Select(item => item.ActualHeight).ToArray(), spacing);
        public ProfileDragSibling[] Siblings { get; } = rows.Select((item, index) => (item, index))
            .Where(pair => pair.index != source).Select(pair => new ProfileDragSibling(pair.item, pair.index)).ToArray();
        public bool AnimationsEnabled { get; } = new UISettings().AnimationsEnabled;
        public double ViewportX { get; set; }
        public double ViewportY { get; set; }
        public Transform OriginalTransform { get; } = row.RenderTransform;
        public Shadow OriginalShadow { get; } = row.Shadow;
        public Vector3 OriginalTranslation { get; } = row.Translation;
        public int OriginalZIndex { get; } = Canvas.GetZIndex(row);
    }

    private sealed class ProfileDragSibling(Border row, int index)
    {
        private readonly Transform _originalTransform = row.RenderTransform;
        private readonly CompositeTransform _offset = new();
        private Storyboard? _animation;
        private double _target;
        private bool _attached;
        public int Index { get; } = index;

        public void MoveTo(double offset, bool animate)
        {
            if (_attached && Math.Abs(_target - offset) < .1) return;
            if (!_attached)
            {
                var transforms = new TransformGroup();
                if (_originalTransform is not null) transforms.Children.Add(_originalTransform);
                transforms.Children.Add(_offset);
                row.RenderTransform = transforms;
                _attached = true;
            }
            var current = _offset.TranslateY;
            _animation?.Stop();
            _offset.TranslateY = offset;
            _target = offset;
            if (!animate || Math.Abs(current - offset) < .1) return;
            var move = new DoubleAnimation
            {
                From = current, To = offset, Duration = TimeSpan.FromMilliseconds(140),
                EnableDependentAnimation = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(move, _offset);
            Storyboard.SetTargetProperty(move, "TranslateY");
            _animation = new Storyboard();
            _animation.Children.Add(move);
            _animation.Begin();
        }

        public void Restore()
        {
            _animation?.Stop();
            if (_attached) row.RenderTransform = _originalTransform;
        }
    }
}
