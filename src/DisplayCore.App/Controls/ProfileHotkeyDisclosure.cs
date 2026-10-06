using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App.Controls;

public sealed class ProfileHotkeyDisclosure : Grid
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(object), typeof(ProfileHotkeyDisclosure),
        new PropertyMetadata(null, OnHeaderChanged));

    public static readonly DependencyProperty DisclosureContentProperty = DependencyProperty.Register(
        nameof(DisclosureContent), typeof(UIElement), typeof(ProfileHotkeyDisclosure),
        new PropertyMetadata(null, OnDisclosureContentChanged));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(ProfileHotkeyDisclosure),
        new PropertyMetadata(false, OnIsExpandedChanged));

    private readonly ContentPresenter _headerPresenter;
    private readonly ContentPresenter _contentPresenter;
    private readonly RotateTransform _chevronRotation = new();

    public ProfileHotkeyDisclosure()
    {
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });

        _headerPresenter = new ContentPresenter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        var chevron = new Viewbox
        {
            Width = 12,
            Height = 12,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
            RenderTransform = _chevronRotation,
            Child = new PathIcon
            {
                Width = 16,
                Height = 16,
                Data = Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                    typeof(Geometry), "M3,10.25 8,5.25 13,10.25 11.95,11.3 8,7.35 4.05,11.3 Z") as Geometry
            }
        };
        var headerLayout = new Grid { ColumnSpacing = 12 };
        headerLayout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerLayout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerLayout.Children.Add(_headerPresenter);
        Grid.SetColumn(chevron, 1);
        headerLayout.Children.Add(chevron);

        var headerButton = new Button
        {
            Content = headerLayout,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDisclosureHeaderButtonStyle"]
        };
        AutomationProperties.SetName(headerButton, "Toggle profile hotkey options");
        ToolTipService.SetToolTip(headerButton, "Show or hide shortcut options");
        headerButton.Click += (_, _) => IsExpanded = !IsExpanded;
        Children.Add(headerButton);

        _contentPresenter = new ContentPresenter
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetRow(_contentPresenter, 1);
        Children.Add(_contentPresenter);
        UpdateExpandedState();
    }

    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public UIElement? DisclosureContent
    {
        get => (UIElement?)GetValue(DisclosureContentProperty);
        set => SetValue(DisclosureContentProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public event EventHandler? ExpansionChanged;

    private static void OnHeaderChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((ProfileHotkeyDisclosure)sender)._headerPresenter.Content = args.NewValue;

    private static void OnDisclosureContentChanged(DependencyObject sender,
        DependencyPropertyChangedEventArgs args) =>
        ((ProfileHotkeyDisclosure)sender)._contentPresenter.Content = args.NewValue;

    private static void OnIsExpandedChanged(DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var disclosure = (ProfileHotkeyDisclosure)sender;
        disclosure.UpdateExpandedState();
        disclosure.ExpansionChanged?.Invoke(disclosure, EventArgs.Empty);
    }

    private void UpdateExpandedState()
    {
        _contentPresenter.Visibility = IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        _chevronRotation.Angle = IsExpanded ? 0 : 180;
    }
}
