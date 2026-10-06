using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DisplayCore.App;

public sealed partial class MainWindow
{
    // These handlers only arrange visual elements; they never refresh or mutate display state.
    private void DisplaysInspectorSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var stacked = args.NewSize.Width < 1040;
        SetInspectorColumns(DisplaySettingsColumns, DisplayAdvancedCard, stacked, 1, 1);

        var headerStacked = args.NewSize.Width < 800;
        Grid.SetColumn(DisplaySettingsActions, headerStacked ? 0 : 1);
        Grid.SetRow(DisplaySettingsActions, headerStacked ? 1 : 0);
        DisplaySettingsHeader.RowSpacing = headerStacked ? 12 : 0;
        DisplaySettingsHeader.ColumnDefinitions[1].Width = headerStacked
            ? new GridLength(0) : GridLength.Auto;
    }

    private void DisplaysPageSizeChanged(object sender, SizeChangedEventArgs args) =>
        UpdateTopologyWorkspaceSize(DisplaysPage);

    private void DisplaysPageLoaded(object sender, RoutedEventArgs args) =>
        UpdateTopologyWorkspaceSize(DisplaysPage);

    private void DashboardPageSizeChanged(object sender, SizeChangedEventArgs args) =>
        UpdateTopologyWorkspaceSize(DashboardPage);

    private void DashboardPageLoaded(object sender, RoutedEventArgs args) =>
        UpdateTopologyWorkspaceSize(DashboardPage);

    private void UpdateTopologyWorkspaceSize(FrameworkElement page)
    {
        if (page.Visibility != Visibility.Visible || page.ActualWidth <= 0 || page.ActualHeight <= 0) return;
        // Only the visible viewport controls the workspace, never the inspector's
        // scroll extent or its stacked/two-column breakpoint.
        var height = DisplayCore.Application.Presentation.DisplaysWorkspacePresentation
            .HeightForViewport(page.ActualHeight);
        if (Math.Abs(DisplaysTopology.Height - height) > .5)
            DisplaysTopology.Height = height;
        if (Math.Abs(TopologySurface.Height - height) > .5)
            TopologySurface.Height = height;
    }

    private static void SetInspectorColumns(Grid grid, FrameworkElement second,
        bool stacked, double firstWeight, double secondWeight)
    {
        Grid.SetColumn(second, stacked ? 0 : 1);
        Grid.SetRow(second, stacked ? 1 : 0);
        grid.ColumnDefinitions[0].Width = new GridLength(stacked ? 1 : firstWeight, GridUnitType.Star);
        grid.ColumnDefinitions[1].Width = stacked ? new GridLength(0)
            : new GridLength(secondWeight, GridUnitType.Star);
        grid.RowSpacing = stacked ? 24 : 0;
    }

    private void DisplaysHeaderSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var stacked = args.NewSize.Width < 1000;
        Grid.SetColumn(DisplaysHeaderActions, stacked ? 0 : 1);
        Grid.SetRow(DisplaysHeaderActions, stacked ? 1 : 0);
        DisplaysHeader.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : GridLength.Auto;
        DisplaysHeader.RowSpacing = stacked ? 12 : 0;
    }

    private void InspectorFieldSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is not Grid field) return;
        var stacked = args.NewSize.Width < 440;
        field.ColumnDefinitions[0].Width = stacked
            ? new GridLength(1, GridUnitType.Star) : new GridLength(160);
        field.ColumnDefinitions[1].Width = new GridLength(stacked ? 0
            : Math.Clamp(args.NewSize.Width - 176, 0, 420));
        field.RowSpacing = stacked ? 6 : 0;
        foreach (var control in field.Children.OfType<FrameworkElement>().Skip(1))
        {
            Grid.SetColumn(control, stacked ? 0 : 1);
            Grid.SetRow(control, stacked ? 1 : 0);
            if (control is ComboBox dropdown)
                dropdown.Width = Math.Min(dropdown.MaxWidth,
                    Math.Max(0, args.NewSize.Width - (stacked ? 16 : 176)));
        }
    }

    private static void InspectorPropertySizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is not Grid row) return;
        var stacked = args.NewSize.Width < 400;
        row.ColumnDefinitions[0].Width = stacked
            ? new GridLength(1, GridUnitType.Star) : new GridLength(160);
        row.ColumnDefinitions[1].Width = stacked ? new GridLength(0)
            : new GridLength(1, GridUnitType.Star);
        row.RowSpacing = stacked ? 3 : 0;
        var value = (FrameworkElement)row.Children[1];
        Grid.SetColumn(value, stacked ? 0 : 1);
        Grid.SetRow(value, stacked ? 1 : 0);
    }

}
