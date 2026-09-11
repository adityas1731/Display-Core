using DisplayCore.Application.Background;
using DisplayCore.Application.Appearance;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Application.Hotkeys;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
using DisplayCore.Platform.Windows;
using DisplayCore.App.Controls;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Windowing;
using Windows.UI.ViewManagement;

namespace DisplayCore.App;

public sealed partial class MainWindow : Window, IBackgroundWindow
{
    private readonly DisplayTopologyViewModel _topology = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ManualRefreshPresentation _manualRefresh = new();
    private readonly RefreshInteractionState _refreshState = new();
    private readonly DispatcherTimer _relativeTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly SemaphoreSlim _themeGate = new(1, 1);
    private readonly WindowsWindowSizeGuard _windowSizeGuard;
    private DisplayDiscoveryService? _discovery;
    private IDisplayProfileService? _profiles;
    private ProfileCommandService? _commands;
    private ProfilesViewModel? _profilePresentation;
    private IBackgroundSettings? _backgroundSettings;
    private AppearanceSettings? _appearanceSettings;
    private DisplayAliases? _aliases;
    private HotkeyService? _hotkeys;
    private WallpaperLibraryService? _wallpaperLibrary;
    private WallpaperApplyService? _wallpaperApply;
    private IWallpaperImageCatalog? _wallpaperImages;
    private DisplaySnapshot? _lastSnapshot;
    private Guid? _selectedWallpaperId;
    private DisplayIdentity? _selectedWallpaperTarget, _editingAlias;
    private Func<bool>? _closeRequested;
    private string? _notificationWarning;
    private bool _ready, _pendingRefresh, _closed, _allowClose, _updatingStartup, _updatingAppearance,
        _updatingWallpaperUi, _applyingWallpaper;
    private Storyboard? _refreshAnimation;
    private Storyboard? _globalAppearanceAnimation, _settingsAppearanceAnimation;
    private DisplayIdentity? _renderedWallpaperIdentity;
    private string? _renderedWallpaperPath;
    private bool _renderedWallpaperAvailable;
    private bool _hasPresentedSnapshot;
    private int _toastVersion;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        _ready = true;
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _windowSizeGuard = new WindowsWindowSizeGuard(windowHandle);
        AttachWheelRouting();
        var initialSize = WindowsWindowSizeGuard.RecommendedInitialSize(windowHandle);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(initialSize.Width, initialSize.Height));
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
        PrimaryNavigation.ActualThemeChanged += OnActualThemeChanged;
        PrimaryNavigation.DisplayModeChanged += (_, _) =>
            RunningStatusText.Visibility = PrimaryNavigation.DisplayMode == NavigationViewDisplayMode.Expanded
                ? Visibility.Visible
                : Visibility.Collapsed;
        _relativeTimer.Tick += (_, _) => UpdatedText.Text = _manualRefresh.Text;
        ApplicationVersion.Text = "Version " + (typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "Unavailable");
        foreach (var action in Enum.GetValues<HotkeyAction>())
            HotkeyActionSelector.Items.Add(new ComboBoxItem { Content = HotkeyNavigation.ActionName(action), Tag = action });
        HotkeyActionSelector.SelectedIndex = 0;
        Navigate("Dashboard");
    }

    public event EventHandler? ProfilesChanged;
    public event EventHandler? ReallyClosed;
    public void ConfigureCloseRequest(Func<bool> closeRequested) => _closeRequested = closeRequested;
    public void ConfigureAppearance(AppearanceSettings settings) { _appearanceSettings = settings; SyncAppearance(settings.Current); }
    public void ConfigureBackground(IBackgroundSettings settings) { _backgroundSettings = settings; SyncStartup(); }
    public void ConfigureInterface(DisplayAliases aliases, HotkeyService hotkeys, IWallpaperImageCatalog images, bool loggingAvailable)
    { _aliases = aliases; _hotkeys = hotkeys; _wallpaperImages = images; LoggingStatus.Text = loggingAvailable ? "Local diagnostic logging is active." : "File logging is unavailable.";
        if (_lastSnapshot is not null) { _topology.Update(_lastSnapshot, _aliases); RenderDisplays(); _ = ReloadProfilesAsync(); } RenderHotkeys(); }
    public void ConfigureWallpapers(WallpaperLibraryService library, WallpaperApplyService apply)
    { _wallpaperLibrary = library; _wallpaperApply = apply; _ = LoadWallpaperLibraryAsync(); }
    public void StartDiscovery(DisplayDiscoveryService discovery, IDisplayProfileService profiles,
        ProfileCommandService profileCommands, string? notificationWarning)
    {
        _discovery = discovery; _profiles = profiles; _commands = profileCommands;
        _profilePresentation = new(profiles, profileCommands); _notificationWarning = notificationWarning;
        discovery.DisplaysChanged += OnDisplaysChanged;
        _ = RefreshAsync();
    }
    private void Navigate(string page)
    {
        var item = PrimaryNavigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => Equals(i.Tag, page));
        PrimaryNavigation.SelectedItem = item;
        ShowPage(page);
    }
    private void NavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    { if (_ready) ShowPage(args.SelectedItemContainer?.Tag as string ?? "Dashboard"); }
    private void ShowPage(string page)
    {
        if (page != "Dashboard" && _dashboardProfilesOpen) _ = SetDashboardProfilesAsync(false);
        if (page != "Wallpapers" && _wallpaperPanelOpen) _ = SetWallpaperPanelAsync(false);
        foreach (var pair in new (FrameworkElement Element, string Page)[] { (DashboardPage, "Dashboard"), (DisplaysPage, "Displays"),
            (ProfilesPage, "Profiles"), (WallpapersPage, "Wallpapers"), (HotkeysPage, "Hotkeys"), (SettingsPage, "Settings") })
            pair.Element.Visibility = pair.Page == page ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Profiles")
        {
            _ = ReloadProfilesAsync();
        }
        if (page == "Wallpapers") RenderWallpapers();
        if (page == "Hotkeys") RenderHotkeys();
        if (page == "Settings") SyncStartup();
        if (page == "Dashboard") UpdatedText.Text = _manualRefresh.Text;
    }
    public void OpenWallpapers() { Navigate("Wallpapers"); ShowAndActivate(); }
    private void OnDisplaysChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());
    private async void RefreshClicked(object sender, RoutedEventArgs args)
    {
        if (_refreshState.IsRefreshing) return;
        if (await RefreshAsync(manual: true))
        { _manualRefresh.Completed(); UpdatedText.Text = _manualRefresh.Text; _relativeTimer.Start(); }
    }
    private async Task<bool> RefreshAsync(bool manual = false)
    {
        if (_closed || _discovery is null) return false;
        if (!_refreshState.TryBegin()) { _pendingRefresh = true; return false; }
        var animationsEnabled = manual && new UISettings().AnimationsEnabled;
        var started = Stopwatch.GetTimestamp();
        if (manual) BeginManualRefresh(animationsEnabled);
        try
        {
            do
            {
                _pendingRefresh = false;
                var snapshot = await _discovery.RefreshAsync(_lifetime.Token);
                if (_closed) return false;
                _lastSnapshot = snapshot;
                RenderPageWarnings(snapshot);
                if (_topology.Update(snapshot, _aliases) || !_hasPresentedSnapshot)
                {
                    _hasPresentedSnapshot = true;
                    RenderDisplays();
                    await ReloadProfilesAsync();
                }
            } while (_pendingRefresh && !_closed);
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return false; }
        catch (Exception exception) { if (!_closed) ShowMessage("Unable to discover displays", exception.Message, InfoBarSeverity.Error); return false; }
        finally
        {
            _refreshState.End();
            if (manual && animationsEnabled)
            {
                var remaining = RefreshPresentation.RemainingToRotationBoundary(
                    Stopwatch.GetElapsedTime(started));
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
            }
            if (manual && !_closed) EndManualRefresh();
        }
    }
    private void BeginManualRefresh(bool animationsEnabled)
    {
        RefreshButton.IsEnabled = false;
        RefreshIcon.Opacity = animationsEnabled ? 1 : RefreshPresentation.ReducedMotionBusyOpacity;
        if (!RefreshPresentation.UsesRotation(animationsEnabled)) return;
        if (_refreshAnimation is null)
        {
            var animation = new DoubleAnimation { From = 0, To = 360,
                Duration = RefreshPresentation.RotationDuration, RepeatBehavior = RepeatBehavior.Forever,
                EnableDependentAnimation = true };
            _refreshAnimation = new();
            _refreshAnimation.Children.Add(animation);
            Storyboard.SetTarget(animation, RefreshRotation);
            Storyboard.SetTargetProperty(animation, "Angle");
        }
        _refreshAnimation.Begin();
    }
    private void EndManualRefresh()
    {
        _refreshAnimation?.Stop();
        RefreshRotation.Angle = 0;
        RefreshIcon.Opacity = 1;
        RefreshButton.IsEnabled = true;
    }
    private void RenderDisplays()
    {
        StatusText.Text = DashboardPresentation.ActiveCount(_topology.Displays.Count);
        TopologySurface.Show(_topology); DisplaysTopology.Show(_topology);
        RenderSelectedDisplay(); RenderKnownDisplays(); RenderWallpapers();
    }
    private Brush ResourceBrush(string key) => Controls.ThemePalette.Brush(PrimaryNavigation, key);
    private static TextBlock Text(string value, string style = "DisplayCoreBodyTextStyle") => new()
    { Text = value, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[style], TextWrapping = TextWrapping.Wrap };
    private static void Property(StackPanel parent, string label, string value)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1.6, GridUnitType.Star) });
        row.Children.Add(Text(label, "DisplayCoreMetadataTextStyle"));
        var detail = Text(value); Grid.SetColumn(detail, 1); row.Children.Add(detail); parent.Children.Add(row);
    }
    private void RenderSelectedDisplay()
    {
        var details = _topology.SelectedDetails;
        var display = _topology.SelectedDisplay;
        SelectedDisplayName.Text = DetailDisplayName.Text = display is null ? "Select a display" : display.Name + (display.IsPrimary ? " · Primary" : "");
        DashboardPropertiesLeft.Children.Clear(); DashboardPropertiesRight.Children.Clear(); DisplayDetails.Children.Clear();
        if (display is null || details is null) return;
        Property(DashboardPropertiesLeft, "Resolution", details.Resolution);
        Property(DashboardPropertiesLeft, "Refresh rate", details.RefreshRate);
        Property(DashboardPropertiesLeft, "Orientation", details.Orientation);
        Property(DashboardPropertiesRight, "Connection", details.Connection);
        Property(DashboardPropertiesRight, "Status", "● Active");
        Property(DashboardPropertiesRight, "Wallpaper", display.CurrentWallpaperPath is { } path ? Path.GetFileName(path) : "Unavailable");
        Property(DisplayDetails, "Detected device", display.DetectedName);
        Property(DisplayDetails, "Resolution", details.Resolution); Property(DisplayDetails, "Refresh rate", details.RefreshRate);
        Property(DisplayDetails, "Orientation", details.Orientation); Property(DisplayDetails, "Connection", details.Connection);
        Property(DisplayDetails, "Status", display.IsPrimary ? "Active · Primary" : "Active");
        Property(DisplayDetails, "DisplayCore ID", details.PersistentIdentity);
        if (_editingAlias != display.Identity) { AliasEditor.Visibility = Visibility.Collapsed; _editingAlias = null; }
        _ = RenderDisplayWallpaperAsync(display);
    }
    private async Task RenderDisplayWallpaperAsync(DisplayPresentation display)
    {
        var path = display.CurrentWallpaperPath;
        var images = _wallpaperImages;
        var available = display.CurrentWallpaperAvailable && images?.FileExists(path!) == true;
        if (_renderedWallpaperIdentity == display.Identity
            && string.Equals(_renderedWallpaperPath, path, StringComparison.OrdinalIgnoreCase)
            && _renderedWallpaperAvailable == available) return;
        _renderedWallpaperIdentity = display.Identity;
        _renderedWallpaperPath = path;
        _renderedWallpaperAvailable = available;
        DisplayWallpaperName.Text = path is null ? "Unavailable" : Path.GetFileName(path);
        DisplayWallpaperSize.Text = "";
        if (!available || path is null)
        {
            DisplayWallpaperImage.Source = null;
            return;
        }
        try
        {
            var metadata = await images!.InspectAsync(path, _lifetime.Token);
            if (_closed || _topology.SelectedDisplay?.Identity != display.Identity || _topology.SelectedDisplay?.CurrentWallpaperPath != path) return;
            DisplayWallpaperSize.Text = metadata.Width + " × " + metadata.Height;
            DisplayWallpaperImage.Source = WallpaperImageSourceCache.Get(path, 180);
        }
        catch (Exception) { /* Read-only preview failure does not change wallpaper state. */ }
    }
    private void RenderKnownDisplays()
    {
        KnownDisplaysList.Children.Clear();
        foreach (var display in _topology.KnownDisplays.Where(d => !d.IsAvailable)) KnownDisplaysList.Children.Add(Text(display.Name));
        DisconnectedDisplaysSection.Visibility = KnownDisplaysList.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private void TopologySelectionChanged(object sender, EventArgs args)
    { TopologySurface.Show(_topology); DisplaysTopology.Show(_topology); RenderSelectedDisplay(); }
    private void RenderPageWarnings(DisplaySnapshot snapshot)
    {
        var warnings = PageWarningPresenter.Create(snapshot);
        SetWarning(DisplayWarningBar, "Display information", warnings.Displays.Concat(_notificationWarning is null ? [] : new[] { _notificationWarning }));
        SetWarning(ProfileWarningBar, "Profile information", warnings.Profiles);
        SetWarning(WallpaperWarningBar, "Wallpaper information", warnings.Wallpapers);
    }
    private static void SetWarning(InfoBar bar, string title, IEnumerable<string> warnings)
    { var messages = warnings.Distinct().ToArray(); bar.Title = title; bar.Message = string.Join(Environment.NewLine, messages); bar.IsOpen = messages.Length > 0; }
    private async Task ReloadProfilesAsync()
    {
        if (_profilePresentation is null || _closed) return;
        try
        {
            var changed = await _profilePresentation.LoadAsync(_topology.KnownDisplays,
                _topology.DiscoveredDisplays, _lifetime.Token);
            if (!_closed)
            {
                _commands!.ObservedProfileId = _profilePresentation.Profiles.FirstOrDefault(p => p.MatchesCurrent)?.Preview.Profile.Id;
                if (changed) { RenderProfiles(); RenderHotkeys(); }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { if (!_closed) ShowMessage("Profiles unavailable", ex.Message, InfoBarSeverity.Warning); }
    }
    private async void ApplyProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profilePresentation is null || sender is not Button { Tag: Guid id }) return;
        var profile = _profilePresentation.Profiles.SingleOrDefault(p => p.Preview.Profile.Id == id); if (profile is null) return;
        try
        {
            var outcome = await _profilePresentation.ApplyAsync(id, _lifetime.Token);
            if (_closed) return;
            if (outcome.Result?.Succeeded == true) ShowMessage("Profile applied: " + profile.Preview.Profile.Name, "", InfoBarSeverity.Success);
            else if (outcome.Feedback is { } feedback) ShowMessage(feedback.Title, feedback.Message, InfoBarSeverity.Warning);
            await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { if (!_closed) ShowMessage("Unable to apply profile", ex.Message, InfoBarSeverity.Error); }
    }
    private async void DeleteProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || sender is not FrameworkElement { Tag: Guid id }) return;
        var name = _profilePresentation?.Profiles.FirstOrDefault(p => p.Preview.Profile.Id == id)?.Preview.Profile.Name;
        ProfileDeletionImpact impact;
        try { impact = await _profiles.GetDeleteImpactAsync(id, _lifetime.Token); }
        catch (Exception ex) { ShowMessage("Unable to delete profile", ex.Message, InfoBarSeverity.Error); return; }
        var dependency = impact.DependentHotkeyCount == 0
            ? "This profile will be removed."
            : $"{impact.DependentHotkeyCount} hotkey{(impact.DependentHotkeyCount == 1 ? " uses" : "s use")} this profile and will also be removed.";
        if (!await ConfirmAsync($"Delete “{name ?? "profile"}”?", dependency, "Delete")) return;
        try { await _profiles.DeleteAsync(id, _lifetime.Token); ProfilesChanged?.Invoke(this, EventArgs.Empty); await ReloadProfilesAsync(); }
        catch (Exception ex) { if (!_closed) ShowMessage("Unable to delete profile", ex.Message, InfoBarSeverity.Error); }
    }
    private async void RenameProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || sender is not FrameworkElement { Tag: Guid id }) return;
        var profile = _profilePresentation?.Profiles.FirstOrDefault(item => item.Preview.Profile.Id == id)?.Preview.Profile;
        if (profile is null) return;
        var name = new TextBox { Text = profile.Name, Header = "Profile name", MaxLength = 100 };
        var dialog = new ContentDialog
        {
            XamlRoot = ShellContent.XamlRoot, RequestedTheme = PrimaryNavigation.ActualTheme,
            Title = "Rename profile", Content = name, PrimaryButtonText = "Rename", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await _profiles.RenameAsync(id, name.Text, _lifetime.Token);
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            await ReloadProfilesAsync();
        }
        catch (Exception ex) { if (!_closed) ShowMessage("Unable to rename profile", ex.Message, InfoBarSeverity.Error); }
    }
    private async Task<bool> ConfirmAsync(string title, string content, string action)
    {
        var dialog = new ContentDialog { XamlRoot = ShellContent.XamlRoot, RequestedTheme = PrimaryNavigation.ActualTheme, Title = title,
            Content = content, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    private void ManageProfilesClicked(object sender, RoutedEventArgs args) => Navigate("Profiles");
    private async void ChangeWallpaperClicked(object sender, RoutedEventArgs args)
    { _selectedWallpaperTarget = _topology.SelectedIdentity; Navigate("Wallpapers"); await SetWallpaperPanelAsync(true); }
    private async void WindowsSettingsClicked(object sender, RoutedEventArgs args) => await ShellActionAsync(WindowsShell.OpenDisplaySettingsAsync);
    private async void OpenLogsClicked(object sender, RoutedEventArgs args) => await ShellActionAsync(WindowsShell.OpenLogsAsync);
    private async Task ShellActionAsync(Func<Task> action)
    { try { await action(); } catch (Exception ex) { ShowMessage("Unable to open location", ex.Message, InfoBarSeverity.Warning); } }
    private void SyncStartup()
    { if (_backgroundSettings is null) return; _updatingStartup = true; StartupToggle.IsOn = _backgroundSettings.StartupEnabled; _updatingStartup = false; }
    private async void StartupToggleChanged(object sender, RoutedEventArgs args)
    {
        if (_updatingStartup || _backgroundSettings is null) return; StartupToggle.IsEnabled = false;
        try
        {
            var result = await _backgroundSettings.SetStartupEnabledAsync(StartupToggle.IsOn, _lifetime.Token);
            SyncStartup(); if (!result.Succeeded) ShowMessage("Unable to change startup setting", result.Error ?? "", InfoBarSeverity.Error);
        }
        finally { if (!_closed) StartupToggle.IsEnabled = true; }
    }
    private void SettingsCategoryChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready) return;
        var panels = new[] { GeneralSettings, StartupSettings, AppearanceSettingsPanel, DiagnosticsSettings, AboutSettings };
        for (var i = 0; i < panels.Length; i++) panels[i].Visibility = i == SettingsCategory.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
    }
    private async void GlobalAppearanceChanged(object sender, RoutedEventArgs args)
    {
        var dark = sender is FrameworkElement { Tag: "Dark" };
        MoveSegmentIndicator(GlobalAppearanceIndicatorTransform,
            dark ? 58 : 0,
            ref _globalAppearanceAnimation);
        if (_ready && !_updatingAppearance)
            await SetAppearancePreferenceAsync(dark ? AppearancePreference.Dark : AppearancePreference.Light);
    }
    private async void AppearanceSelectionChanged(object sender, RoutedEventArgs args)
    {
        var index = sender is FrameworkElement { Tag: string value } && int.TryParse(value, out var parsed)
            ? parsed : 0;
        MoveSegmentIndicator(AppearanceIndicatorTransform,
            index * 116,
            ref _settingsAppearanceAnimation);
        if (_ready && !_updatingAppearance) await SetAppearanceAsync(index);
    }
    private async Task SetAppearanceAsync(int index)
        => await SetAppearancePreferenceAsync(AppearancePresentation.FromIndex(index));
    private async Task SetAppearancePreferenceAsync(AppearancePreference preference)
    {
        if (_appearanceSettings is null) return;
        await _themeGate.WaitAsync();
        try { await _appearanceSettings.SetAsync(preference, _lifetime.Token); SyncAppearance(_appearanceSettings.Current); }
        catch (Exception ex) { if (!_closed) { SyncAppearance(_appearanceSettings.Current); ShowMessage("Unable to save appearance", ex.Message, InfoBarSeverity.Error); } }
        finally { _themeGate.Release(); }
    }
    private void SyncAppearance(AppearancePreference preference)
    {
        _updatingAppearance = true;
        var index = AppearancePresentation.ToIndex(preference);
        SystemTheme.IsChecked = index == 0;
        LightTheme.IsChecked = index == 1;
        DarkTheme.IsChecked = index == 2;
        PrimaryNavigation.RequestedTheme = preference switch { AppearancePreference.Light => ElementTheme.Light, AppearancePreference.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        var globalIndex = preference == AppearancePreference.Light ? 0
            : preference == AppearancePreference.Dark ? 1
            : PrimaryNavigation.ActualTheme == ElementTheme.Light ? 0 : 1;
        GlobalLightTheme.IsChecked = globalIndex == 0;
        GlobalDarkTheme.IsChecked = globalIndex == 1;
        MoveSegmentIndicator(AppearanceIndicatorTransform,
            index * 116,
            ref _settingsAppearanceAnimation);
        MoveSegmentIndicator(GlobalAppearanceIndicatorTransform,
            globalIndex * 58,
            ref _globalAppearanceAnimation);
        _updatingAppearance = false; UpdateTitleBar();
    }
    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_ready) return;
        if (_appearanceSettings?.Current == AppearancePreference.System)
        {
            _updatingAppearance = true;
            var globalIndex = PrimaryNavigation.ActualTheme == ElementTheme.Light ? 0 : 1;
            GlobalLightTheme.IsChecked = globalIndex == 0;
            GlobalDarkTheme.IsChecked = globalIndex == 1;
            MoveSegmentIndicator(GlobalAppearanceIndicatorTransform,
                globalIndex * 58,
                ref _globalAppearanceAnimation);
            _updatingAppearance = false;
        }
        UpdateTitleBar(); RenderDisplays(); RenderProfiles(); RenderHotkeys();
    }
    private static void MoveSegmentIndicator(TranslateTransform transform, double destination,
        ref Storyboard? storyboard)
    {
        storyboard?.Stop();
        if (!new UISettings().AnimationsEnabled)
        {
            transform.X = destination;
            return;
        }
        if (Math.Abs(transform.X - destination) < .1) return;
        var origin = transform.X;
        transform.X = destination;
        var animation = new DoubleAnimation
        {
            From = origin,
            To = destination,
            Duration = TimeSpan.FromMilliseconds(210),
            EnableDependentAnimation = true,
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, "X");
        storyboard.Begin();
    }
    private void UpdateTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var background = (ResourceBrush("DisplayCoreNavigationBackgroundBrush") as SolidColorBrush)?.Color;
        var foreground = (ResourceBrush("DisplayCoreTextPrimaryBrush") as SolidColorBrush)?.Color;
        AppWindow.TitleBar.BackgroundColor = AppWindow.TitleBar.ButtonBackgroundColor = AppWindow.TitleBar.InactiveBackgroundColor = background;
        AppWindow.TitleBar.ForegroundColor = AppWindow.TitleBar.ButtonForegroundColor = foreground;
    }
    private void ShowMessage(string title, string message, InfoBarSeverity severity)
    {
        if (severity is InfoBarSeverity.Success or InfoBarSeverity.Informational)
        {
            _ = ShowTransientToastAsync(TransientToastPresentation.Message(title, message));
            return;
        }

        _toastVersion++;
        ToastHost.Visibility = Visibility.Collapsed;
        MessageBar.Title = title;
        MessageBar.Message = message;
        MessageBar.Severity = severity;
        MessageBar.IsOpen = true;
    }

    private async Task ShowTransientToastAsync(string message)
    {
        var version = ++_toastVersion;
        ToastText.Text = message;
        AutomationProperties.SetName(ToastHost, message);
        ToastHost.Visibility = Visibility.Visible;
        var animationsEnabled = new UISettings().AnimationsEnabled;
        ToastHost.Opacity = animationsEnabled ? 0 : 1;
        ToastTransform.Y = animationsEnabled ? 8 : 0;
        try
        {
            if (animationsEnabled && !await AnimateToastAsync(version, 0, 1, 8, 0,
                    TransientToastPresentation.FadeInDuration)) return;
            await Task.Delay(animationsEnabled
                ? TransientToastPresentation.HoldDuration
                : TransientToastPresentation.TotalDuration, _lifetime.Token);
            if (_closed || version != _toastVersion) return;
            if (animationsEnabled && !await AnimateToastAsync(version, 1, 0, 0, 0,
                    TransientToastPresentation.FadeOutDuration)) return;
            if (version == _toastVersion) ToastHost.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private async Task<bool> AnimateToastAsync(int version, double fromOpacity, double toOpacity,
        double fromY, double toY, TimeSpan duration)
    {
        var timer = Stopwatch.StartNew();
        while (!_closed && version == _toastVersion)
        {
            var progress = Math.Min(1, timer.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
            var eased = 1 - Math.Pow(1 - progress, 3);
            ToastHost.Opacity = fromOpacity + (toOpacity - fromOpacity) * eased;
            ToastTransform.Y = fromY + (toY - fromY) * eased;
            if (progress >= 1) return true;
            await Task.Delay(16, _lifetime.Token);
        }
        return false;
    }
    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true; _toastVersion++; _relativeTimer.Stop(); _lifetime.Cancel();
        DetachWheelRouting();
        _windowSizeGuard.Dispose();
        if (_discovery is not null) { _discovery.DisplaysChanged -= OnDisplaysChanged; _discovery.Dispose(); }
        ReallyClosed?.Invoke(this, EventArgs.Empty);
    }
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    { if (!_allowClose && _closeRequested?.Invoke() == true) args.Cancel = true; }
    public void ShowAndActivate() { if (!_closed) { AppWindow.Show(); Activate(); } }
    public void Hide() { if (!_closed) AppWindow.Hide(); }
    public void CloseForExit() { if (!_closed) { _allowClose = true; Close(); } }
}
