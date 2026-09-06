using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Profiles;

namespace DisplayCore.App;

public sealed partial class MainWindow : Window
{
    private DisplayDiscoveryService? _discovery;
    private DisplayProfileService? _profiles;
    private readonly CancellationTokenSource _lifetime = new();
    private string? _notificationWarning;
    private bool _refreshing, _pendingRefresh, _closed;
    private int _refreshCount;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 900));
        Closed += OnClosed;
    }

    public void StartDiscovery(DisplayDiscoveryService discovery, DisplayProfileService profiles, string? notificationWarning)
    {
        _discovery = discovery;
        _profiles = profiles;
        _notificationWarning = notificationWarning;
        discovery.DisplaysChanged += OnDisplaysChanged;
        _ = RefreshAsync();
        _ = ReloadProfilesAsync();
    }

    private void OnDisplaysChanged(object? sender, EventArgs args)
        => DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());

    private async void RefreshClicked(object sender, RoutedEventArgs args) => await RefreshAsync();

    private async void SaveProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null) return;
        try
        {
            var profile = await _profiles.CaptureAsync(ProfileName.Text, _lifetime.Token);
            ProfileName.Text = "";
            await ReloadProfilesAsync();
            ShowMessage("Profile saved", $"{profile.Name} now represents the current display topology.", InfoBarSeverity.Success);
        }
        catch (Exception exception) when (exception is DisplayProfileException or OperationCanceledException)
        {
            if (!_closed) ShowMessage("Unable to save profile", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async void ApplyProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || sender is not Button { Tag: Guid id }) return;
        try
        {
            var result = await _profiles.ApplyAsync(id, _lifetime.Token);
            if (_closed) return;
            await RefreshAsync();
            if (_closed) return;
            ShowMessage(result.Succeeded ? "Profile applied" : "Profile was not fully applied",
                string.Join(Environment.NewLine, result.Diagnostics), result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_closed) ShowMessage("Unable to apply profile", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async void DeleteProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || sender is not Button { Tag: Guid id }) return;
        try
        {
            await _profiles.DeleteAsync(id, _lifetime.Token);
            await ReloadProfilesAsync();
        }
        catch (DisplayProfileException exception) { ShowMessage("Unable to delete profile", exception.Message, InfoBarSeverity.Error); }
    }

    private async Task ReloadProfilesAsync()
    {
        if (_profiles is null || _closed) return;
        try
        {
            var profiles = await _profiles.ListAsync(_lifetime.Token);
            if (_closed) return;
            ProfileList.Children.Clear();
            foreach (var profile in profiles) ProfileList.Children.Add(CreateProfileRow(profile));
        }
        catch (DisplayProfileException exception) { ShowMessage("Profiles unavailable", exception.Message, InfoBarSeverity.Warning); }
    }

    private UIElement CreateProfileRow(DisplayProfile profile)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var name = new TextBlock { Text = profile.Name, VerticalAlignment = VerticalAlignment.Center };
        var apply = new Button { Content = "Apply", Tag = profile.Id };
        var delete = new Button { Content = "Delete", Tag = profile.Id };
        apply.Click += ApplyProfileClicked;
        delete.Click += DeleteProfileClicked;
        Grid.SetColumn(apply, 1); Grid.SetColumn(delete, 2);
        row.Children.Add(name); row.Children.Add(apply); row.Children.Add(delete);
        return row;
    }

    private async Task RefreshAsync()
    {
        if (_closed || _discovery is null) return;
        if (_refreshing) { _pendingRefresh = true; return; }
        _refreshing = true;
        RefreshButton.IsEnabled = false;
        LoadingRing.IsActive = true;
        try
        {
            do
            {
                _pendingRefresh = false;
                MessageBar.IsOpen = false;
                StatusText.Text = "Discovering active displays…";
                var snapshot = await _discovery.RefreshAsync(_lifetime.Token);
                if (_closed) return;
                var verticalOffset = DisplayScroll.VerticalOffset;
                var expanded = DisplayCards.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                    .SelectMany(p => p.Children.OfType<Expander>()).Where(e => e.IsExpanded).Select(e => e.Tag).ToHashSet();
                DisplayCards.Children.Clear();
                foreach (var entry in snapshot.Displays.OrderByDescending(e => e.Display.IsPrimary).ThenBy(e => e.Display.Position.X))
                    DisplayCards.Children.Add(CreateCard(entry, expanded.Contains(CardKey(entry))));
                DisplayScroll.UpdateLayout();
                DisplayScroll.ChangeView(null, verticalOffset, null, disableAnimation: true);
                var count = snapshot.Displays.Count;
                StatusText.Text = count == 0 ? "No active displays found." : $"{count} active {(count == 1 ? "display" : "displays")} connected";
                UpdatedText.Text = $"Updated {snapshot.CapturedAt:HH:mm:ss} · Refresh #{++_refreshCount}";
                var warnings = snapshot.Warnings.ToList();
                if (_notificationWarning is not null) warnings.Add(_notificationWarning);
                if (warnings.Count > 0) ShowMessage("Some details are unavailable", string.Join(Environment.NewLine, warnings), InfoBarSeverity.Warning);
            } while (_pendingRefresh && !_closed);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (_closed) return;
            DisplayCards.Children.Clear();
            StatusText.Text = "Display discovery failed.";
            UpdatedText.Text = "Use Refresh to try again.";
            ShowMessage("Unable to discover displays", exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _refreshing = false;
            if (!_closed)
            {
                LoadingRing.IsActive = false;
                RefreshButton.IsEnabled = true;
                if (_pendingRefresh) { _pendingRefresh = false; DispatcherQueue.TryEnqueue(() => _ = RefreshAsync()); }
            }
        }
    }

    private static string CardKey(DisplayEntry entry) => entry.Identity?.Id?.ToString() ?? entry.Display.DeviceIdentity ?? entry.Display.EnumerationId.ToString();

    private static Border CreateCard(DisplayEntry entry, bool expanded)
    {
        var display = entry.Display;
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = display.Name, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        var rate = display.RefreshRate.Hertz;
        panel.Children.Add(new TextBlock { Text = $"{display.Resolution.Width} × {display.Resolution.Height}" + (rate.HasValue ? $" · {rate.Value:0.##} Hz" : " · Refresh rate unavailable") });
        var orientation = display.Orientation switch
        {
            DisplayOrientation.LandscapeFlipped => "Landscape (flipped)",
            DisplayOrientation.PortraitFlipped => "Portrait (flipped)",
            _ => display.Orientation.ToString()
        };
        panel.Children.Add(new TextBlock { Text = (display.IsPrimary ? "Primary · " : "") + orientation });
        var connection = display.Connection switch
        {
            DisplayConnection.IndirectWired => "Indirect wired display (driver-reported)",
            DisplayConnection.IndirectVirtual => "Indirect virtual display (driver-reported)",
            DisplayConnection.Internal => "Internal display",
            DisplayConnection.Unknown => "Connection unknown",
            _ => display.Connection.ToString()
        };
        panel.Children.Add(new TextBlock { Text = connection });
        var details = new StackPanel { Spacing = 6 };
        foreach (var field in entry.Diagnostics)
            details.Children.Add(new TextBlock { Text = $"{field.Name}: {field.Value}", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var expander = new Expander
        {
            Tag = CardKey(entry), IsExpanded = expanded,
            Header = $"Diagnostics · Position ({display.Position.X}, {display.Position.Y})",
            Content = details, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(expander, $"DisplayDiagnostics{display.EnumerationId}");
        panel.Children.Add(expander);
        return new Border
        {
            Padding = new Thickness(16), BorderThickness = new Thickness(1),
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            Child = panel
        };
    }

    private void ShowMessage(string title, string message, InfoBarSeverity severity)
    {
        MessageBar.Title = title;
        MessageBar.Message = message;
        MessageBar.Severity = severity;
        MessageBar.IsOpen = true;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _lifetime.Cancel();
        if (_discovery is not null)
        {
            _discovery.DisplaysChanged -= OnDisplaysChanged;
            _discovery.Dispose();
        }
        _lifetime.Dispose();
    }
}
