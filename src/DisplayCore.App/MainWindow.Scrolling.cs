using DisplayCore.Application.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DisplayCore.App;

public sealed partial class MainWindow
{
    private void AttachWheelRouting()
    {
        RootLayout.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(RootPointerWheelChanged),
            handledEventsToo: true);
    }

    private void DetachWheelRouting() => RootLayout.RemoveHandler(
        UIElement.PointerWheelChangedEvent,
        new PointerEventHandler(RootPointerWheelChanged));

    private void RootPointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (_closed || RootLayout.XamlRoot is null) return;
        var point = args.GetCurrentPoint(RootLayout);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;

        var owner = args.OriginalSource is DependencyObject source
            ? FindScrollOwner(source)
            : null;
        if (owner is null)
        {
            owner = VisualTreeHelper.FindElementsInHostCoordinates(point.Position, RootLayout)
                .Select(FindScrollOwner)
                .FirstOrDefault(candidate => candidate is not null);
        }
        owner ??= FindDeepestScrollOwnerAt(
            point.Position,
            args.OriginalSource as DependencyObject);

        if (args.Handled) return;

        if (owner is null || !ScrollRouting.TryGetTargetOffset(
                owner.VerticalOffset,
                owner.ScrollableHeight,
                delta,
                out var targetOffset))
            return;

        owner.ChangeView(null, targetOffset, null, disableAnimation: true);
        args.Handled = true;
    }

    private static ScrollViewer? FindScrollOwner(DependencyObject source) => ScrollRouting.FindNearest(
        source,
        VisualParent,
        static candidate => candidate is ScrollViewer viewer
            && viewer.IsLoaded
            && viewer.Visibility == Visibility.Visible
            && viewer.ScrollableHeight > 0) as ScrollViewer;

    private ScrollViewer? FindDeepestScrollOwnerAt(Point point, DependencyObject? routedSource)
    {
        var candidates = new List<(ScrollViewer Viewer, int Depth, Rect Bounds)>();
        Visit(RootLayout, 0);
        var containing = candidates.Where(candidate => candidate.Bounds.Contains(point)).ToArray();
        if (containing.Length > 0)
            return containing.OrderByDescending(candidate => candidate.Depth)
                .ThenBy(candidate => candidate.Bounds.Width * candidate.Bounds.Height)
                .Select(candidate => candidate.Viewer)
                .First();

        return candidates.Where(candidate => routedSource is not null
                && IsVisualAncestor(routedSource, candidate.Viewer)
                && point.Y >= candidate.Bounds.Top
                && point.Y <= candidate.Bounds.Bottom)
            .OrderBy(candidate => HorizontalDistance(point.X, candidate.Bounds))
            .ThenByDescending(candidate => candidate.Depth)
            .Select(candidate => candidate.Viewer)
            .FirstOrDefault();

        void Visit(DependencyObject element, int depth)
        {
            if (element is FrameworkElement framework
                && (!framework.IsLoaded || framework.Visibility != Visibility.Visible))
                return;

            if (element is ScrollViewer viewer && viewer.ScrollableHeight > 0)
            {
                try
                {
                    var bounds = viewer.TransformToVisual(RootLayout).TransformBounds(
                        new Rect(0, 0, viewer.ActualWidth, viewer.ActualHeight));
                    candidates.Add((viewer, depth, bounds));
                }
                catch (ArgumentException) { }
            }

            var count = VisualTreeHelper.GetChildrenCount(element);
            for (var index = 0; index < count; index++)
                Visit(VisualTreeHelper.GetChild(element, index), depth + 1);
        }

        static double HorizontalDistance(double x, Rect bounds) => x < bounds.Left
            ? bounds.Left - x
            : x > bounds.Right
                ? x - bounds.Right
                : 0;

        static bool IsVisualAncestor(DependencyObject ancestor, DependencyObject descendant)
        {
            for (var current = descendant; current is not null; current = VisualParent(current))
                if (ReferenceEquals(current, ancestor)) return true;
            return false;
        }
    }

    private static DependencyObject? VisualParent(DependencyObject element)
    {
        try { return VisualTreeHelper.GetParent(element); }
        catch (ArgumentException) { return null; }
    }
}
