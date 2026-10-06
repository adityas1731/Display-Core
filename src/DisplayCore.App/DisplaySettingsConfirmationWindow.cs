using DisplayCore.Application.Presentation;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.System;

namespace DisplayCore.App;

/// <summary>A compact topmost safety surface styled as part of DisplayCore.</summary>
internal sealed class DisplaySettingsConfirmationWindow : Window
{
    private readonly TextBlock _countdown;
    private readonly Action _keep;
    private readonly Action _revert;
    private bool _programmaticClose;

    internal DisplaySettingsConfirmationWindow(ElementTheme theme, Action keep, Action revert)
    {
        _keep = keep;
        _revert = revert;
        Title = "DisplayCore";
        if (File.Exists(DisplayCoreIconAssets.IconPath)) AppWindow.SetIcon(DisplayCoreIconAssets.IconPath);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }
        AppWindow.Closing += (_, args) =>
        {
            if (_programmaticClose) return;
            args.Cancel = true;
            _revert();
        };

        ExtendsContentIntoTitleBar = true;

        var keepButton = new Button
        {
            Content = "Keep",
            Style = ResourceStyle("AccentButtonStyle"),
            MinWidth = 96
        };
        keepButton.Click += (_, _) => _keep();
        ToolTipService.SetToolTip(keepButton, "Keep the new display settings");
        var revertButton = new Button
        {
            Content = "Revert",
            Style = ResourceStyle("DisplayCoreSecondaryButtonStyle"),
            MinWidth = 96
        };
        revertButton.Click += (_, _) => _revert();
        ToolTipService.SetToolTip(revertButton, "Restore the previous display settings");
        _countdown = new TextBlock
        {
            Style = ResourceStyle("DisplayCoreMetadataTextStyle"),
            TextWrapping = TextWrapping.Wrap
        };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        actions.Children.Add(revertButton);
        actions.Children.Add(keepButton);
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = "Keep display changes?",
            Style = ResourceStyle("DisplayCoreSectionTitleTextStyle")
        });
        content.Children.Add(_countdown);
        content.Children.Add(actions);
        var surface = new Border
        {
            Padding = new Thickness(22, 18, 22, 18),
            Style = ResourceStyle("DisplayCoreSurfaceStyle"),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Child = content
        };
        var titleBarContent = new Grid
        {
            Height = 44,
            Padding = new Thickness(18, 0, 48, 0)
        };
        titleBarContent.ColumnDefinitions.Add(new ColumnDefinition());
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.Children.Add(new TextBlock
        {
            Text = "DisplayCore",
            Style = ResourceStyle("DisplayCoreBodyStrongTextStyle"),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleBarContent.Children.Add(title);
        var titleBarSurface = new Border
        {
            Style = ResourceStyle("DisplayCoreSurfaceStyle"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(0),
            Child = titleBarContent
        };
        var root = new Grid
        {
            RequestedTheme = theme
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(titleBarSurface);
        Grid.SetRow(surface, 1);
        root.Children.Add(surface);
        root.KeyDown += OnKeyDown;
        root.Loaded += (_, _) => keepButton.Focus(FocusState.Programmatic);
        Content = root;
        SetTitleBar(titleBarContent);
    }

    internal void Place(RectInt32 workArea)
    {
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = Math.Max(1, GetDpiForWindow(windowHandle)) / 96d;
        var width = (int)Math.Round(420 * scale);
        var height = (int)Math.Round(205 * scale);
        AppWindow.Resize(new SizeInt32(width, height));
        AppWindow.Move(new PointInt32(
            workArea.X + Math.Max(12, (workArea.Width - width) / 2),
            workArea.Y + Math.Max(12, (workArea.Height - height) / 2)));
    }

    internal void UpdateCountdown(int seconds) => _countdown.Text =
        $"Reverting in {seconds} second{(seconds == 1 ? "" : "s")}";

    internal void CloseSafely()
    {
        _programmaticClose = true;
        Close();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            _keep();
        }
        else if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            _revert();
        }
    }

    private static Style ResourceStyle(string key) =>
        (Style)Microsoft.UI.Xaml.Application.Current.Resources[key];

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
}
