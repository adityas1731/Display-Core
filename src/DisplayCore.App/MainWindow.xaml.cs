using DisplayCore.Application.Background;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App;

public sealed partial class MainWindow : Window, IBackgroundWindow
{
    private readonly DisplayTopologyViewModel _topology = new();
    private readonly CancellationTokenSource _lifetime = new();
    private DisplayDiscoveryService? _discovery;
    private IDisplayProfileService? _profiles;
    private ProfilesViewModel? _profilePresentation;
    private IBackgroundSettings? _backgroundSettings;
    private Func<bool>? _closeRequested;
    private string? _notificationWarning;
    private bool _refreshing, _pendingRefresh, _closed, _allowClose, _updatingStartup, _detailsDialogOpen;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1120, 820));
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
    }

    public event EventHandler? ProfilesChanged;
    public event EventHandler? ReallyClosed;

    public void ConfigureCloseRequest(Func<bool> closeRequested) => _closeRequested = closeRequested;

    public void ConfigureBackground(IBackgroundSettings settings)
    {
        _backgroundSettings = settings;
        _updatingStartup = true;
        StartupToggle.IsOn = settings.StartupEnabled;
        _updatingStartup = false;
    }

    public void StartDiscovery(DisplayDiscoveryService discovery, IDisplayProfileService profiles,
        ProfileCommandService profileCommands, string? notificationWarning)
    {
        _discovery = discovery;
        _profiles = profiles;
        _profilePresentation = new(profiles, profileCommands);
        _notificationWarning = notificationWarning;
        discovery.DisplaysChanged += OnDisplaysChanged;
        _ = RefreshAsync();
        _ = ReloadProfilesAsync();
    }

    private void NavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var page = args.SelectedItemContainer?.Tag as string ?? "Displays";
        DisplaysPage.Visibility = page == "Displays" ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPage.Visibility = page == "Profiles" ? Visibility.Visible : Visibility.Collapsed;
        WallpapersPage.Visibility = page == "Wallpapers" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Profiles") _ = ReloadProfilesAsync();
        if (page == "Settings" && _backgroundSettings is { } settings)
        {
            _updatingStartup = true;
            StartupToggle.IsOn = settings.StartupEnabled;
            _updatingStartup = false;
        }
    }

    private void OnDisplaysChanged(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());

    private async void RefreshClicked(object sender, RoutedEventArgs args) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_closed || _discovery is null) return;
        if (_refreshing) { _pendingRefresh = true; return; }
        _refreshing = true;
        RefreshButton.IsEnabled = false;
        LoadingRing.IsActive = true;
        if (_topology.Displays.Count == 0) StatusText.Text = "Discovering active displays…";
        try
        {
            do
            {
                _pendingRefresh = false;
                var snapshot = await _discovery.RefreshAsync(_lifetime.Token);
                if (_closed) return;
                RenderPageWarnings(snapshot);
                if (_topology.Update(snapshot))
                {
                    RenderDisplays();
                    await ReloadProfilesAsync();
                }
            } while (_pendingRefresh && !_closed);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (_closed) return;
            StatusText.Text = "Display discovery failed.";
            ShowMessage("Unable to discover displays", exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _refreshing = false;
            if (!_closed)
            {
                LoadingRing.IsActive = false;
                RefreshButton.IsEnabled = true;
                if (_pendingRefresh)
                {
                    _pendingRefresh = false;
                    DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());
                }
            }
        }
    }

    private void RenderDisplays()
    {
        var count = _topology.Displays.Count;
        StatusText.Text = count == 0 ? "No active displays found."
            : $"{count} active {(count == 1 ? "display" : "displays")}";
        UpdatedText.Text = $"Updated {DateTime.Now:HH:mm:ss}";
        EmptyTopologyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TopologySurface.Show(_topology);
        RenderSelectedDisplay();
        RenderKnownDisplays();
        RenderWallpapers();
    }

    private static Brush ResourceBrush(string key) =>
        (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];

    private void RenderSelectedDisplay()
    {
        var details = _topology.SelectedDetails;
        SelectedDisplayName.Text = details?.Name ?? "Select a display";
        SelectedStatus.Text = details?.Status ?? "—";
        SelectedResolution.Text = details?.Resolution ?? "—";
        SelectedRefresh.Text = details?.RefreshRate ?? "—";
        SelectedOrientation.Text = details?.Orientation ?? "—";
        SelectedConnection.Text = details?.Connection ?? "—";
    }

    private void RenderPageWarnings(DisplaySnapshot snapshot)
    {
        var warnings = PageWarningPresenter.Create(snapshot);
        var displayWarnings = warnings.Displays.ToList();
        if (_notificationWarning is not null) displayWarnings.Add(_notificationWarning);
        SetWarning(DisplayWarningBar, "Some display information is unavailable", displayWarnings);
        SetWarning(ProfileWarningBar, "Some profiles may be unavailable", warnings.Profiles);
        SetWarning(WallpaperWarningBar, "Wallpaper information", warnings.Wallpapers);
    }

    private static void SetWarning(InfoBar bar, string title, IEnumerable<string> warnings)
    {
        var current = warnings.Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        bar.Title = current.Length == 0 ? string.Empty : title;
        bar.Message = current.Length == 0 ? string.Empty : string.Join(Environment.NewLine, current);
        bar.IsOpen = current.Length > 0;
    }

    private void RenderKnownDisplays()
    {
        KnownDisplaysList.Children.Clear();
        var unavailable = _topology.KnownDisplays.Where(display => !display.IsAvailable).ToArray();
        DisconnectedDisplaysSection.Visibility = unavailable.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (unavailable.Length == 0)
            return;

        foreach (var display in unavailable)
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock { Text = display.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            panel.Children.Add(new TextBlock
            {
                Text = $"Unavailable / disconnected · {display.Identity}",
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["CaptionTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap
            });
            KnownDisplaysList.Children.Add(panel);
        }
    }

    private void RenderWallpapers()
    {
        WallpaperList.Children.Clear();
        foreach (var display in _topology.Displays)
        {
            var row = new Grid { Padding = new Thickness(0, 8, 0, 8), ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = display.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = display.WallpaperFileName ?? "No confirmed image" });
            row.Children.Add(text);
            var state = new TextBlock { Text = display.WallpaperState ?? "Unavailable", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(state, 1);
            row.Children.Add(state);
            WallpaperList.Children.Add(row);
        }
    }

    private void TopologySelectionChanged(object sender, EventArgs args) => RenderSelectedDisplay();

    private async void MoreDetailsClicked(object sender, RoutedEventArgs args)
    {
        var details = _topology.SelectedDetails;
        if (details is null || _detailsDialogOpen) return;
        _detailsDialogOpen = true;
        try
        {
            var content = new StackPanel { Spacing = 10, MinWidth = 360 };
            AddDetail(content, "Status", details.Status);
            AddDetail(content, "Resolution", details.Resolution);
            AddDetail(content, "Refresh rate", details.RefreshRate);
            AddDetail(content, "Orientation", details.Orientation);
            AddDetail(content, "Desktop position", details.Position);
            AddDetail(content, "Connection", details.Connection);
            AddDetail(content, "DisplayCore ID", details.PersistentIdentity, selectable: true);
            AddDetail(content, "Wallpaper", details.Wallpaper);
            var dialog = new ContentDialog
            {
                XamlRoot = ((FrameworkElement)Content).XamlRoot,
                Title = details.Name,
                Content = content,
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close
            };
            await dialog.ShowAsync();
        }
        finally { _detailsDialogOpen = false; }
    }

    private static void AddDetail(StackPanel parent, string label, string value, bool selectable = false)
    {
        var group = new StackPanel { Spacing = 2 };
        group.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["CaptionTextBlockStyle"]
        });
        group.Children.Add(new TextBlock
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = selectable
        });
        parent.Children.Add(group);
    }

    private async void SaveProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null) return;
        try
        {
            var profile = await _profiles.CaptureAsync(ProfileName.Text, _lifetime.Token);
            ProfileName.Text = string.Empty;
            await ReloadProfilesAsync();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            ShowMessage("Profile saved", $"{profile.Name} now represents the current display topology.", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (DisplayProfileException exception)
        {
            if (!_closed) ShowMessage("Unable to save profile", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async Task ReloadProfilesAsync()
    {
        if (_profilePresentation is null || _closed) return;
        try
        {
            await _profilePresentation.LoadAsync(_topology.KnownDisplays, _topology.DiscoveredDisplays, _lifetime.Token);
            if (!_closed) RenderProfiles();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (DisplayProfileException exception)
        {
            if (!_closed) ShowMessage("Profiles unavailable", exception.Message, InfoBarSeverity.Warning);
        }
    }

    private void RenderProfiles()
    {
        if (_profilePresentation is null) return;
        ProfileList.Children.Clear();
        foreach (var item in _profilePresentation.Profiles)
        {
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var select = new Button
            {
                Tag = item.Preview.Profile.Id,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = ResourceBrush(item.Preview.Profile.Id == _profilePresentation.SelectedProfileId
                    ? "SubtleFillColorSecondaryBrush" : "SubtleFillColorTransparentBrush")
            };
            var summary = new StackPanel { Spacing = 2 };
            summary.Children.Add(new TextBlock { Text = item.Preview.Profile.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var state = item.MatchesCurrent ? "Current · verified" : item.IsLastApplied ? "Last applied" : null;
            summary.Children.Add(new TextBlock
            {
                Text = $"{item.Preview.EnabledCount} enabled display{(item.Preview.EnabledCount == 1 ? "" : "s")}" +
                    (state is null ? string.Empty : $" · {state}"),
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["CaptionTextBlockStyle"]
            });
            select.Content = summary;
            select.Click += ProfileSelectedClicked;
            AutomationProperties.SetName(select, $"{item.Preview.Profile.Name}, {item.Preview.EnabledCount} enabled displays");
            var apply = new Button { Content = "Apply", Tag = item.Preview.Profile.Id, VerticalAlignment = VerticalAlignment.Center };
            apply.Click += ApplyProfileClicked;
            var delete = new Button { Content = "Delete", Tag = item.Preview.Profile.Id, VerticalAlignment = VerticalAlignment.Center };
            delete.Click += DeleteProfileClicked;
            Grid.SetColumn(apply, 1);
            Grid.SetColumn(delete, 2);
            row.Children.Add(select);
            row.Children.Add(apply);
            row.Children.Add(delete);
            ProfileList.Children.Add(row);
        }
        RenderProfilePreview();
    }

    private void ProfileSelectedClicked(object sender, RoutedEventArgs args)
    {
        if (_profilePresentation is null || sender is not Button { Tag: Guid id }) return;
        _profilePresentation.Select(id);
        RenderProfiles();
    }

    private async void ApplyProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profilePresentation is null || sender is not Button { Tag: Guid id }) return;
        var profile = _profilePresentation.Profiles.SingleOrDefault(item => item.Preview.Profile.Id == id);
        if (profile is null) return;
        try
        {
            SetProfileButtonsEnabled(false);
            var outcome = await _profilePresentation.ApplyAsync(id, _lifetime.Token);
            if (_closed) return;
            if (!outcome.Accepted && outcome.Feedback is { } busy)
                ShowMessage(busy.Title, busy.Message, InfoBarSeverity.Informational);
            else if (outcome.Result?.Succeeded == true)
                ShowMessage($"Profile applied: {profile.Preview.Profile.Name}", string.Empty, InfoBarSeverity.Success);
            else if (outcome.Feedback is { } feedback)
                ShowMessage(feedback.Title, feedback.Message, feedback.Severity switch
                {
                    Application.Tray.UserNotificationSeverity.Information => InfoBarSeverity.Informational,
                    Application.Tray.UserNotificationSeverity.Warning => InfoBarSeverity.Warning,
                    _ => InfoBarSeverity.Error
                });
            await RefreshAsync();
            await ReloadProfilesAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_closed) ShowMessage("Unable to apply profile", exception.Message, InfoBarSeverity.Error);
        }
        finally { if (!_closed) SetProfileButtonsEnabled(true); }
    }

    private void SetProfileButtonsEnabled(bool enabled)
    {
        foreach (var button in ProfileList.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Button>()))
            button.IsEnabled = enabled;
    }

    private async void DeleteProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || sender is not Button { Tag: Guid id }) return;
        try
        {
            await _profiles.DeleteAsync(id, _lifetime.Token);
            await ReloadProfilesAsync();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (DisplayProfileException exception)
        {
            if (!_closed) ShowMessage("Unable to delete profile", exception.Message, InfoBarSeverity.Error);
        }
    }

    private void RenderProfilePreview()
    {
        ProfilePreviewSurface.Show(null);
        var item = _profilePresentation?.Profiles.SingleOrDefault(profile =>
            profile.Preview.Profile.Id == _profilePresentation.SelectedProfileId);
        if (item is null)
        {
            ProfilePreviewTitle.Text = "Select a profile";
            ProfilePreviewSummary.Text = string.Empty;
            ProfileDisabledDisplays.Text = string.Empty;
            return;
        }
        var preview = item.Preview;
        ProfilePreviewTitle.Text = preview.Profile.Name;
        ProfilePreviewSummary.Text = $"{preview.EnabledCount} enabled display{(preview.EnabledCount == 1 ? "" : "s")}" +
            (preview.PrimaryName is null ? string.Empty : $" · Primary: {preview.PrimaryName}");
        var disabled = preview.Displays.Where(display => !display.Enabled).Select(display => display.Name).ToArray();
        ProfileDisabledDisplays.Text = disabled.Length == 0 ? "No disabled displays."
            : "Disabled: " + string.Join(", ", disabled);
        ProfilePreviewSurface.Show(preview);
    }

    private async void StartupToggleChanged(object sender, RoutedEventArgs args)
    {
        if (_updatingStartup || _backgroundSettings is null) return;
        StartupToggle.IsEnabled = false;
        try
        {
            var result = await _backgroundSettings.SetStartupEnabledAsync(StartupToggle.IsOn, _lifetime.Token);
            _updatingStartup = true;
            StartupToggle.IsOn = result.Enabled;
            _updatingStartup = false;
            if (!result.Succeeded)
                ShowMessage("Unable to change startup setting", result.Error ?? "The startup setting was not changed.",
                    InfoBarSeverity.Error);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { if (!_closed) StartupToggle.IsEnabled = true; }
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
        ReallyClosed?.Invoke(this, EventArgs.Empty);
    }

    private void OnClosing(Microsoft.UI.Windowing.AppWindow sender,
        Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (!_allowClose && _closeRequested?.Invoke() == true) args.Cancel = true;
    }

    public void ShowAndActivate()
    {
        if (_closed) return;
        AppWindow.Show();
        Activate();
    }

    public void Hide()
    {
        if (!_closed) AppWindow.Hide();
    }

    public void CloseForExit()
    {
        if (_closed) return;
        _allowClose = true;
        Close();
    }
}
