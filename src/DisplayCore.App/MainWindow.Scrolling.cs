using DisplayCore.Application.Presentation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace DisplayCore.App;

public sealed partial class MainWindow
{
    private bool _dashboardWheelFallbackQueued;
    private double _dashboardWheelStartOffset;
    private int _dashboardWheelDelta;

    private void AttachWheelRouting() => DashboardProfileDrawer.AddHandler(
        UIElement.PointerWheelChangedEvent,
        new PointerEventHandler(DashboardProfilePointerWheelChanged),
        handledEventsToo: true);

    private void DetachWheelRouting() => DashboardProfileDrawer.RemoveHandler(
        UIElement.PointerWheelChangedEvent,
        new PointerEventHandler(DashboardProfilePointerWheelChanged));

    private void DashboardProfilePointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (_closed || !_dashboardProfilesOpen
            || DashboardProfileScroll.Visibility != Visibility.Visible
            || DashboardProfileScroll.XamlRoot is null) return;

        var point = args.GetCurrentPoint(DashboardProfileScroll);
        if (point.Position.X < 0 || point.Position.X > DashboardProfileScroll.ActualWidth
            || point.Position.Y < 0 || point.Position.Y > DashboardProfileScroll.ActualHeight)
            return;

        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;
        if (!_dashboardWheelFallbackQueued)
        {
            _dashboardWheelStartOffset = DashboardProfileScroll.VerticalOffset;
            _dashboardWheelDelta = 0;
            _dashboardWheelFallbackQueued = true;
        }
        _dashboardWheelDelta = checked(_dashboardWheelDelta + delta);

        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ApplyDashboardWheelFallback))
        {
            _dashboardWheelFallbackQueued = false;
            _dashboardWheelDelta = 0;
        }
    }

    private void ApplyDashboardWheelFallback()
    {
        if (!_dashboardWheelFallbackQueued) return;
        var startOffset = _dashboardWheelStartOffset;
        var delta = _dashboardWheelDelta;
        _dashboardWheelFallbackQueued = false;
        _dashboardWheelDelta = 0;

        if (_closed || !_dashboardProfilesOpen
            || !ScrollRouting.TryGetFallbackTarget(
                startOffset,
                DashboardProfileScroll.VerticalOffset,
                DashboardProfileScroll.ScrollableHeight,
                delta,
                out var targetOffset))
            return;

        DashboardProfileScroll.ChangeView(null, targetOffset, null, disableAnimation: false);
    }
}
