using DisplayCore.Application.Background;
using DisplayCore.Application.Appearance;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Tray;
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
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Windowing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.UI.ViewManagement;

namespace DisplayCore.App;

public sealed partial class MainWindow : Window, IBackgroundWindow
{
    private readonly DisplayTopologyViewModel _topology = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DashboardRecencyPresentation _dashboardRecency = new();
    private readonly RefreshInteractionState _refreshState = new();
    private readonly DispatcherTimer _relativeTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _displaySettingsConfirmationTimer = new()
        { Interval = TimeSpan.FromSeconds(1) };
    private readonly DisplaySettingsConfirmationState _displaySettingsConfirmation = new();
    private readonly List<DisplaySettingsConfirmationWindow> _displaySettingsConfirmationWindows = [];
    private readonly SemaphoreSlim _themeGate = new(1, 1);
    private readonly WindowsWindowSizeGuard _windowSizeGuard;
    private DisplayDiscoveryService? _discovery;
    private IDisplayProfileService? _profiles;
    private ProfileCommandService? _commands;
    private IDisplayRecoveryService? _displayRecovery;
    private IReadOnlyList<ConnectedInactiveDisplay> _connectedInactiveDisplays = [];
    private IDisplayLayoutService? _displayLayout;
    private IDisplaySettingsService? _displaySettings;
    private IDisplaySettingsTransactionService? _displaySettingsTransaction;
    private IDisplayBrightnessService? _displayBrightness;
    private DisplaySettingsCandidate? _displaySettingsCandidate;
    private DisplaySettingsCandidate? _provisionalDisplaySettingsCandidate;
    private readonly DisplaySettingsNotificationGate _displaySettingsNotifications = new();
    private DisplayMutationCoordinator _mutations = new();
    private IDisposable? _displaySettingsMutation;
    private DisplayIdentity? _loadedDisplaySettingsIdentity;
    private readonly DisplaySettingsLoadState _displaySettingsLoad = new();
    private CancellationTokenSource? _brightnessCommitDelay;
    private bool _updatingDisplaySettingsUi, _applyingDisplaySettings, _updatingBrightnessUi,
        _applyingBrightness, _brightnessUserChanged;
    private ILogger<MainWindow> _logger = NullLogger<MainWindow>.Instance;
    private ProfilesViewModel? _profilePresentation;
    private IBackgroundSettings? _backgroundSettings;
    private IDiagnosticLoggingSettings? _diagnosticLogging;
    private AppearanceSettings? _appearanceSettings;
    private DisplayAliases? _aliases;
    private HotkeyService? _hotkeys;
    private WallpaperLibraryService? _wallpaperLibrary;
    private WallpaperApplyService? _wallpaperApply;
    private IWallpaperImageCatalog? _wallpaperImages;
    private DisplaySnapshot? _lastSnapshot;
    private DisplayIdentity? _editingAlias;
    private int? _editingAliasNumberOverride;
    private Func<bool>? _closeRequested;
    private string? _notificationWarning;
    private bool _ready, _pendingRefresh, _pendingDisplaySettingsInvalidation, _closed, _allowClose, _updatingStartup, _updatingDiagnostics, _updatingAppearance,
        _updatingWallpaperUi, _applyingWallpaper, _applyingProfileRecovery, _applyingDisplayLayout;
    private Storyboard? _refreshAnimation;
    private readonly LatestAppearanceRequest _appearanceRequests = new();
    private ThemeToggleInteraction _themeToggleInteraction;
    private int _themeToggleVersion;
    private readonly Stopwatch _themeToggleClock = new();
    private ThemeToggleAnimation? _themeToggleAnimation;
    private bool _hasPresentedSnapshot;
    private int _toastVersion;
    private int _pageTransitionVersion;
    private Task _pageTransitionTask = Task.CompletedTask;
    private string? _currentPage;
    private int _navigationChromeVersion;

    public MainWindow()
    {
        InitializeComponent();
        InitializeProfileReordering();
        DisplayBrightnessSlider.ValueChanged += DisplayBrightnessChanged;
        DisplayBrightnessSlider.PointerCaptureLost += DisplayBrightnessCommitted;
        DisplayBrightnessSlider.KeyUp += DisplayBrightnessKeyCommitted;
        ConfigureHotkeyDisclosure(NewProfileHotkeyExpander, NewProfileHotkeyContent);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        _ready = true;
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _windowSizeGuard = new WindowsWindowSizeGuard(windowHandle);
        if (File.Exists(DisplayCoreIconAssets.IconPath)) AppWindow.SetIcon(DisplayCoreIconAssets.IconPath);
        AttachWheelRouting();
        var initialSize = WindowsWindowSizeGuard.RecommendedInitialSize(windowHandle);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(initialSize.Width, initialSize.Height));
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
        Activated += (_, args) =>
        {
            // Catch settings changed while Windows Settings (or another app) had focus,
            // including drivers that don't reliably send WM_DISPLAYCHANGE.
            if (args.WindowActivationState != WindowActivationState.Deactivated && _hasPresentedSnapshot)
                _ = RefreshAsync(invalidateDisplaySettings: true);
        };
        PrimaryNavigation.ActualThemeChanged += OnActualThemeChanged;
        PrimaryNavigation.DisplayModeChanged += (_, _) => UpdatePaneFooter();
        RootLayout.Loaded += (_, _) => ConfigureNavigationToggle();
        _relativeTimer.Tick += (_, _) => UpdatedText.Text = _dashboardRecency.Text;
        _displaySettingsConfirmationTimer.Tick += DisplaySettingsConfirmationTick;
        ApplicationVersion.Text = "Version " + ProductVersionPresentation.Resolve(typeof(MainWindow).Assembly);
        Navigate("Dashboard");
    }

    public event EventHandler? ProfilesChanged;
    public event EventHandler? ReallyClosed;
    public void RefreshDisplays() => _ = RefreshAsync();
    public void ConfigureMutationCoordinator(DisplayMutationCoordinator mutations) => _mutations = mutations;
    private IDisposable? AcquireDisplayMutation()
    {
        var lease = _mutations.TryAcquire();
        if (lease is null) ShowMessage("Display change already running",
            "Wait for the current display operation or confirmation to finish.", InfoBarSeverity.Informational);
        return lease;
    }
    public void ConfigureCloseRequest(Func<bool> closeRequested) => _closeRequested = closeRequested;
    public void ConfigureLogging(ILogger<MainWindow> logger) =>
        _logger = logger ?? NullLogger<MainWindow>.Instance;
    public void ConfigureAppearance(AppearanceSettings settings) { _appearanceSettings = settings; SyncAppearance(settings.Current); }
    public void ConfigureBackground(IBackgroundSettings settings)
    {
        _backgroundSettings = settings;
        SyncStartup();
        SyncBackgroundActivity();
    }
    public void ConfigureInterface(DisplayAliases aliases, HotkeyService hotkeys, IWallpaperImageCatalog images,
        IDiagnosticLoggingSettings diagnosticLogging)
    { _aliases = aliases; _hotkeys = hotkeys; _wallpaperImages = images; _diagnosticLogging = diagnosticLogging;
        SyncDiagnosticLogging();
        if (_lastSnapshot is not null)
        {
            _topology.Update(_lastSnapshot, _aliases);
            RenderDisplays();
            RecordDashboardPresentationUpdate();
            _ = ReloadProfilesAsync();
        }
        RefreshProfileHotkeyHosts(); }
    public void ConfigureWallpapers(WallpaperLibraryService library, WallpaperApplyService apply)
    { _wallpaperLibrary = library; _wallpaperApply = apply; _ = LoadWallpaperLibraryAsync(); }
    public void ConfigureDisplayRecovery(IDisplayRecoveryService displayRecovery) =>
        _displayRecovery = displayRecovery;
    public void ConfigureDisplayLayout(IDisplayLayoutService displayLayout) =>
        _displayLayout = displayLayout;
    public void ConfigureDisplaySettings(IDisplaySettingsService settings,
        IDisplaySettingsTransactionService transaction, IDisplayBrightnessService? brightness = null)
    {
        _displaySettings = settings;
        _displaySettingsTransaction = transaction;
        _displayBrightness = brightness;
        RenderSelectedDisplay();
    }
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
        if (ReferenceEquals(PrimaryNavigation.SelectedItem, item)) ShowPage(page);
        else PrimaryNavigation.SelectedItem = item;
    }
    private void NavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!_ready) return;
        ShowPage(args.SelectedItemContainer?.Tag as string ?? "Dashboard");
        if (sender.DisplayMode != NavigationViewDisplayMode.Expanded) sender.IsPaneOpen = false;
    }
    private void ShowPage(string page)
    {
        if (page != "Profiles") CancelProfileDrag();
        if (page != "Dashboard" && _dashboardProfilesOpen) _ = SetDashboardProfilesAsync(false);
        if (page != "Wallpapers" && _wallpaperPanelOpen)
        {
            _wallpaperInteraction.ClearApply();
            _ = SetWallpaperPanelAsync(false);
        }
        var pages = new (FrameworkElement Element, string Page)[] { (DashboardPage, "Dashboard"), (DisplaysPage, "Displays"),
            (ProfilesPage, "Profiles"), (WallpapersPage, "Wallpapers"), (RemoteControlPage, "RemoteControl"), (SettingsPage, "Settings") };
        var target = pages.First(pair => pair.Page == page).Element;
        var changedPage = !string.Equals(_currentPage, page, StringComparison.Ordinal);
        foreach (var pair in pages) pair.Element.Visibility = pair.Element == target
            ? Visibility.Visible : Visibility.Collapsed;
        _currentPage = page;
        if (changedPage) _pageTransitionTask = AnimatePageEnterAsync(target, ++_pageTransitionVersion);
        if (!changedPage) return;
        if (page == "Displays") _ = RefreshAsync(invalidateDisplaySettings: true);
        if (page == "Profiles")
        {
            _ = ReloadProfilesAsync();
        }
        if (page == "Wallpapers")
        {
            _wallpaperInteraction.EnterPage();
            RenderWallpapers();
            ScheduleWallpaperGalleryLayout();
        }
        if (page == "Settings") SyncStartup();
        if (page == "Dashboard") UpdatedText.Text = _dashboardRecency.Text;
    }

    private async Task AnimatePageEnterAsync(FrameworkElement page, int version)
    {
        var transform = page.RenderTransform as TranslateTransform ?? new TranslateTransform();
        page.RenderTransform = transform;
        if (!new UISettings().AnimationsEnabled)
        {
            page.Opacity = 1;
            transform.Y = 0;
            return;
        }
        page.Opacity = 0;
        transform.Y = MotionPresentation.PageOffset;
        var timer = Stopwatch.StartNew();
        while (!_closed && version == _pageTransitionVersion && page.Visibility == Visibility.Visible)
        {
            var progress = Math.Min(1, timer.Elapsed.TotalMilliseconds /
                MotionPresentation.PageDuration.TotalMilliseconds);
            var eased = MotionPresentation.EaseOut(progress);
            page.Opacity = eased;
            transform.Y = MotionPresentation.PageOffset * (1 - eased);
            if (progress >= 1) return;
            await UiMotion.NextFrameAsync();
        }
    }

    private async void NavigationPaneOpening(NavigationView sender, object args)
    {
        NavigationPaneTitle.Visibility = Visibility.Visible;
        UpdatePaneFooter(paneOpen: true);
        _ = AnimateNavigationChromeAsync(open: true);
        if (!new UISettings().AnimationsEnabled || RunningStatusText.Visibility != Visibility.Visible)
        {
            RunningStatusText.Opacity = 1;
            return;
        }
        RunningStatusText.Opacity = 0;
        var timer = Stopwatch.StartNew();
        while (!_closed && sender.IsPaneOpen)
        {
            var progress = Math.Min(1, timer.Elapsed.TotalMilliseconds /
                MotionPresentation.StateDuration.TotalMilliseconds);
            RunningStatusText.Opacity = MotionPresentation.EaseOut(progress);
            if (progress >= 1) return;
            await UiMotion.NextFrameAsync();
        }
    }

    private void NavigationPaneClosing(NavigationView sender, NavigationViewPaneClosingEventArgs args)
    {
        NavigationPaneTitle.Visibility = Visibility.Collapsed;
        _ = AnimateNavigationChromeAsync(open: false);
        UpdatePaneFooter(paneOpen: false);
        RunningStatusText.Opacity = 0;
    }

    private void ConfigureNavigationToggle()
    {
        NavigationPaneTitle.Visibility = PrimaryNavigation.IsPaneOpen
            ? Visibility.Visible : Visibility.Collapsed;
        SetNavigationChromeProgress(PrimaryNavigation.IsPaneOpen ? 1 : 0);
    }

    private void NavigationPaneToggleClicked(object sender, RoutedEventArgs args) =>
        PrimaryNavigation.IsPaneOpen = !PrimaryNavigation.IsPaneOpen;

    private void SetNavigationChromeProgress(double openProgress)
    {
        HamburgerTopTransform.Rotation = 45 * openProgress;
        HamburgerTopTransform.TranslateY = 5.25 * openProgress;
        HamburgerBottomTransform.Rotation = -45 * openProgress;
        HamburgerBottomTransform.TranslateY = -5.25 * openProgress;
        HamburgerMiddle.Opacity = 1 - openProgress;
        HamburgerMiddle.Width = 18 - (8 * openProgress);
    }

    private async Task AnimateNavigationChromeAsync(bool open)
    {
        ConfigureNavigationToggle();
        var version = ++_navigationChromeVersion;
        ToolTipService.SetToolTip(NavigationPaneToggle, open ? "Close navigation" : "Open navigation");
        AutomationProperties.SetName(NavigationPaneToggle, open ? "Close navigation" : "Open navigation");
        if (!new UISettings().AnimationsEnabled)
        {
            SetNavigationChromeProgress(open ? 1 : 0);
            return;
        }

        var from = open ? 0d : 1d;
        var to = open ? 1d : 0d;
        var timer = Stopwatch.StartNew();
        while (!_closed && version == _navigationChromeVersion)
        {
            var progress = Math.Min(1, timer.Elapsed.TotalMilliseconds /
                MotionPresentation.StateDuration.TotalMilliseconds);
            var eased = MotionPresentation.EaseInOut(progress);
            SetNavigationChromeProgress(from + ((to - from) * eased));
            if (progress >= 1) return;
            await UiMotion.NextFrameAsync();
        }
    }

    private void UpdatePaneFooter(bool? paneOpen = null)
    {
        var expanded = paneOpen ?? PrimaryNavigation.IsPaneOpen;
        RunningStatus.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        CompactBackgroundControls.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        RunningStatusText.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        BackgroundActivityButton.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        BackgroundStatusDivider.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (expanded) RunningStatusText.Opacity = 1;
    }
    public void OpenWallpapers() { Navigate("Wallpapers"); ShowAndActivate(); }
    private void OnDisplaysChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        _displaySettingsConfirmation.ObserveTopologyNotification();
        if (!_displaySettingsNotifications.ShouldRefreshNow())
        {
            _logger.LogInformation(
                "SCALE notification received during a DisplayCore-owned display-settings transaction; refresh deferred until verification and baseline promotion complete.");
            return;
        }
        _logger.LogInformation(
            "Display/topology notification received outside an owned settings transaction; normal stale-state invalidation remains active.");
        _ = RefreshAsync(invalidateDisplaySettings: true);
    });
    private async void RefreshClicked(object sender, RoutedEventArgs args)
    {
        if (_refreshState.IsRefreshing) return;
        await RefreshAsync(manual: true);
    }
    private async Task<bool> RefreshAsync(bool manual = false,
        bool invalidateDisplaySettings = false)
    {
        if (_provisionalDisplaySettingsCandidate is not null) return false;
        if (_closed || _discovery is null) return false;
        if (!_refreshState.TryBegin())
        {
            _pendingRefresh = true;
            _pendingDisplaySettingsInvalidation |= invalidateDisplaySettings;
            return false;
        }
        var animationsEnabled = manual && new UISettings().AnimationsEnabled;
        var started = Stopwatch.GetTimestamp();
        if (manual) BeginManualRefresh(animationsEnabled);
        try
        {
            do
            {
                var invalidateSettingsThisPass = invalidateDisplaySettings
                    || _pendingDisplaySettingsInvalidation;
                invalidateDisplaySettings = false;
                _pendingDisplaySettingsInvalidation = false;
                _pendingRefresh = false;
                var snapshot = await _discovery.RefreshAsync(_lifetime.Token);
                if (_closed) return false;
                _lastSnapshot = snapshot;
                RenderPageWarnings(snapshot);
                var discardedPendingLayout = _topology.HasPendingChanges;
                var settingsTopologyBefore = _topology.DiscoveredDisplays.ToArray();
                var presentationChanged = _topology.Update(snapshot, _aliases) || !_hasPresentedSnapshot;
                var settingsTopologyChanged = !SettingsTopologyEquivalent(
                    settingsTopologyBefore, _topology.DiscoveredDisplays);
                if (presentationChanged)
                {
                    _hasPresentedSnapshot = true;
                    RenderDisplays();
                    if (discardedPendingLayout)
                        SetDisplayLayoutNotice("Layout reset",
                            "The connected displays changed, so the pending arrangement was discarded.",
                            InfoBarSeverity.Informational);
                }
                else if (manual) RenderSelectedDisplay();
                if (manual || settingsTopologyChanged || invalidateSettingsThisPass)
                    await ReconcileDisplaySettingsAsync();
                // Startup, native notifications and manual refresh all publish recency here,
                // including equivalent snapshots. Profile loading must not delay this label.
                RecordDashboardPresentationUpdate(manual);
                await RefreshInactiveDisplaysAsync();
                if (presentationChanged) await ReloadProfilesAsync();
            } while (_pendingRefresh && !_closed);
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return false; }
        catch (Exception) { if (!_closed) ShowMessage("Display information unavailable",
            "DisplayCore couldn't refresh the connected displays right now.", InfoBarSeverity.Error); return false; }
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

    private static bool SettingsTopologyEquivalent(
        IReadOnlyList<DisplayPresentation> left,
        IReadOnlyList<DisplayPresentation> right)
    {
        if (left.Count != right.Count) return false;
        for (var index = 0; index < left.Count; index++)
        {
            var current = left[index];
            var next = right[index];
            if (current.Identity != next.Identity
                || current.IsActive != next.IsActive
                || current.IsPrimary != next.IsPrimary
                || current.Resolution != next.Resolution
                || current.RefreshRate != next.RefreshRate
                || current.Position != next.Position
                || current.Orientation != next.Orientation
                || current.Connection != next.Connection)
                return false;
        }
        return true;
    }
    private void BeginManualRefresh(bool animationsEnabled)
    {
        RefreshButton.IsEnabled = false;
        DisplaysRefreshButton.IsEnabled = false;
        RefreshIcon.Opacity = animationsEnabled ? 1 : RefreshPresentation.ReducedMotionBusyOpacity;
        DisplaysRefreshIcon.Opacity = animationsEnabled ? 1 : RefreshPresentation.ReducedMotionBusyOpacity;
        if (!RefreshPresentation.UsesRotation(animationsEnabled)) return;
        if (_refreshAnimation is null)
        {
            var animation = new DoubleAnimation { From = 0, To = 360,
                Duration = RefreshPresentation.RotationDuration, RepeatBehavior = RepeatBehavior.Forever,
                EnableDependentAnimation = true };
            var displaysAnimation = new DoubleAnimation { From = 0, To = 360,
                Duration = RefreshPresentation.RotationDuration, RepeatBehavior = RepeatBehavior.Forever,
                EnableDependentAnimation = true };
            _refreshAnimation = new();
            _refreshAnimation.Children.Add(animation);
            _refreshAnimation.Children.Add(displaysAnimation);
            Storyboard.SetTarget(animation, RefreshRotation);
            Storyboard.SetTargetProperty(animation, "Angle");
            Storyboard.SetTarget(displaysAnimation, DisplaysRefreshRotation);
            Storyboard.SetTargetProperty(displaysAnimation, "Angle");
        }
        _refreshAnimation.Begin();
    }
    private void EndManualRefresh()
    {
        _refreshAnimation?.Stop();
        RefreshRotation.Angle = 0;
        DisplaysRefreshRotation.Angle = 0;
        RefreshIcon.Opacity = 1;
        DisplaysRefreshIcon.Opacity = 1;
        RefreshButton.IsEnabled = true;
        DisplaysRefreshButton.IsEnabled = true;
    }
    private void RenderDisplays()
    {
        StatusText.Text = DashboardPresentation.ActiveCount(_topology.Displays.Count);
        TopologySurface.Show(_topology); DisplaysTopology.Show(_topology);
        UpdateDisplayLayoutActions();
        RenderSelectedDisplay(); RenderInactiveDisplays(); RenderWallpapers();
    }
    private void RecordDashboardPresentationUpdate(bool manual = false)
    {
        if (manual) _dashboardRecency.ManualRefreshCompleted();
        else _dashboardRecency.PresentationUpdated();
        UpdatedText.Text = _dashboardRecency.Text;
        _relativeTimer.Start();
    }
    private Brush ResourceBrush(string key) => Controls.ThemePalette.Brush(PrimaryNavigation, key);
    private static Style ButtonStyleWithHelp(string key, string description)
    {
        var style = new Style
        {
            TargetType = typeof(Button),
            BasedOn = (Style)Microsoft.UI.Xaml.Application.Current.Resources[key]
        };
        style.Setters.Add(new Setter(ToolTipService.ToolTipProperty, description));
        return style;
    }
    private static FrameworkElement AppIcon(string resourceKey, double size)
    {
        var data = resourceKey switch
        {
            "DisplayCoreCheckIconSource" => "M6.4,13.2 1.8,8.6 3.35,7.05 6.4,10.1 12.65,3.85 14.2,5.4 Z",
            "DisplayCoreEditIconSource" => "M3,17.25 3,21 6.75,21 17.81,9.94 14.06,6.19 Z M20.71,7.04 C21.1,6.65 21.1,6 20.71,5.63 L18.37,3.29 C18,2.9 17.35,2.9 16.96,3.29 L15.12,5.13 18.87,8.88 Z",
            "DisplayCoreDeleteIconSource" => "M5,1.5 11,1.5 11,3 14,3 14,4.5 2,4.5 2,3 5,3 Z M3.5,5.5 12.5,5.5 11.75,14.5 4.25,14.5 Z M6,7 6.5,13 7.5,13 7.5,7 Z M8.5,7 8.5,13 9.5,13 10,7 Z",
            "DisplayCoreCloseIconSource" => "M3.15,2.1 8,6.95 12.85,2.1 13.9,3.15 9.05,8 13.9,12.85 12.85,13.9 8,9.05 3.15,13.9 2.1,12.85 6.95,8 2.1,3.15 Z",
            "DisplayCoreUnavailableIconSource" => "M2,2 14,14 12.95,15.05 10.9,13 1,13 1,3.1 0.95,3.05 Z M3.25,4.25 2.5,4.25 2.5,11.5 9.4,11.5 Z M4.1,2 15,2 15,12.9 13.5,11.4 13.5,3.5 5.6,3.5 Z",
            "DisplayCoreKeyboardIconSource" => "M1,3 15,3 15,13 1,13 Z M2.5,4.5 2.5,11.5 13.5,11.5 13.5,4.5 Z M3.5,5.5 5,5.5 5,7 3.5,7 Z M5.75,5.5 7.25,5.5 7.25,7 5.75,7 Z M8,5.5 9.5,5.5 9.5,7 8,7 Z M10.25,5.5 12.5,5.5 12.5,7 10.25,7 Z M3.5,7.75 5,7.75 5,9.25 3.5,9.25 Z M5.75,7.75 7.25,7.75 7.25,9.25 5.75,9.25 Z M8,7.75 9.5,7.75 9.5,9.25 8,9.25 Z M10.25,7.75 12.5,7.75 12.5,9.25 10.25,9.25 Z M4.5,10 11.5,10 11.5,11 4.5,11 Z",
            "DisplayCoreErrorIconSource" => "M8,1 A7,7 0 1 0 8,15 A7,7 0 1 0 8,1 Z M7.25,4 8.75,4 8.75,9.5 7.25,9.5 Z M7.25,11 8.75,11 8.75,12.5 7.25,12.5 Z",
            "DisplayCorePauseIconSource" => "M3,2 6.25,2 6.25,14 3,14 Z M9.75,2 13,2 13,14 9.75,14 Z",
            "DisplayCoreResumeIconSource" => "M4,2 14,8 4,14 Z",
            "DisplayCoreReorderIconSource" => "M2,3 H14 V4.5 H2 Z M2,7 H14 V8.5 H2 Z M2,11 H14 V12.5 H2 Z",
            _ => throw new ArgumentOutOfRangeException(nameof(resourceKey), resourceKey, "Unknown app icon.")
        };
        var sourceSize = resourceKey == "DisplayCoreEditIconSource" ? 24 : 16;
        var icon = (Viewbox)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            $"<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Stretch='Uniform'>"
            + $"<PathIcon Width='{sourceSize}' Height='{sourceSize}' Data='{data}' /></Viewbox>");
        icon.Width = size;
        icon.Height = size;
        return icon;
    }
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
        SelectedDisplayName.Text = display is null ? "Select a display" : display.Name + (display.IsPrimary ? " · Primary" : "");
        DashboardPropertiesLeft.Children.Clear(); DashboardPropertiesRight.Children.Clear();
        MakePrimaryDisplayButton.Visibility = display is { IsPrimary: false }
            ? Visibility.Visible : Visibility.Collapsed;
        if (display is null || details is null)
        {
            InvalidateDisplaySettings();
            return;
        }
        Property(DashboardPropertiesLeft, "Resolution", details.Resolution);
        Property(DashboardPropertiesLeft, "Refresh rate", details.RefreshRate);
        Property(DashboardPropertiesLeft, "Orientation", details.Orientation);
        Property(DashboardPropertiesRight, "Connection", details.Connection);
        Property(DashboardPropertiesRight, "Status", "● Active");
        Property(DashboardPropertiesRight, "Wallpaper", display.CurrentWallpaperPath is { } path ? Path.GetFileName(path) : "Unavailable");
        var primaryPending = display.Identity is { } displayId
            && _topology.PendingPrimaryIdentity == displayId;
        MakePrimaryDisplayButton.IsEnabled = !_applyingDisplayLayout && !primaryPending;
        if (_editingAlias != display.Identity)
        {
            _ = SetAliasEditorOpenAsync(false);
            _editingAlias = null;
            _editingAliasNumberOverride = null;
        }
        EnsureDisplaySettingsLoaded(display);
    }

    private void InvalidateDisplaySettings()
    {
        _displaySettingsCandidate = null;
        _loadedDisplaySettingsIdentity = null;
        _displaySettingsLoad.Invalidate();
        DisplaySettingsPanel.Visibility = Visibility.Collapsed;
        DisplaySettingsLoadStatus.Visibility = Visibility.Collapsed;
    }

    private void EnsureDisplaySettingsLoaded(DisplayPresentation display)
    {
        if (_displaySettings is null || display.Identity is not { } identity) return;
        if (_loadedDisplaySettingsIdentity == identity && _displaySettingsCandidate is not null) return;
        if (_displaySettingsLoad.TryBegin(identity) is not { } version) return;
        _displaySettingsCandidate = null;
        _loadedDisplaySettingsIdentity = identity;
        DisplaySettingsPanel.Visibility = Visibility.Collapsed;
        DisplaySettingsLoadStatus.Text = "Loading display settings…";
        DisplaySettingsLoadStatus.Visibility = Visibility.Visible;
        _ = LoadDisplaySettingsAsync(identity, version);
    }

    private async Task LoadDisplaySettingsAsync(DisplayIdentity identity, int version)
    {
        try
        {
            var snapshot = await _displaySettings!.GetAsync(identity, _lifetime.Token);
            if (_closed || !_displaySettingsLoad.IsCurrent(identity, version)
                || _topology.SelectedIdentity != identity) return;
            _displaySettingsCandidate = new(snapshot);
            RenderDisplaySettings();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_closed && _displaySettingsLoad.IsCurrent(identity, version))
            {
                _logger.LogWarning(exception, "Display settings could not be loaded or rendered for {DisplayId}.", identity);
                _displaySettingsCandidate = null;
                _loadedDisplaySettingsIdentity = null;
                DisplaySettingsPanel.Visibility = Visibility.Collapsed;
                DisplaySettingsLoadStatus.Text = "Couldn't load display settings. Refresh to try again.";
                DisplaySettingsLoadStatus.Visibility = Visibility.Visible;
            }
        }
        finally { _displaySettingsLoad.Complete(version); }
    }

    private void RenderDisplaySettings()
    {
        var candidate = _displaySettingsCandidate;
        DisplaySettingsPanel.Visibility = candidate is null ? Visibility.Collapsed : Visibility.Visible;
        if (candidate is null) return;
        DisplaySettingsLoadStatus.Visibility = Visibility.Collapsed;
        _updatingDisplaySettingsUi = true;
        try
        {
            DisplayResolutionSelector.Items.Clear();
            // A current Windows mode may be absent from a later catalog read during a
            // transition. Display the observed value without treating it as applyable:
            // the transaction still validates against a fresh native mode catalog.
            foreach (var resolution in candidate.Resolutions.Append(candidate.Resolution).Distinct())
                DisplayResolutionSelector.Items.Add(new ResolutionChoice(resolution));
            DisplayResolutionSelector.SelectedItem = DisplayResolutionSelector.Items
                .OfType<ResolutionChoice>().Single(item => item.Value == candidate.Resolution);
            RenderRefreshChoices(candidate);
            DisplayOrientationSelector.Items.Clear();
            var orientations = new[] { DisplayOrientation.Landscape, DisplayOrientation.Portrait,
                DisplayOrientation.LandscapeFlipped, DisplayOrientation.PortraitFlipped }.ToList();
            if (!orientations.Contains(candidate.Orientation)) orientations.Insert(0, candidate.Orientation);
            foreach (var orientation in orientations)
                DisplayOrientationSelector.Items.Add(new OrientationChoice(orientation));
            DisplayOrientationSelector.SelectedItem = DisplayOrientationSelector.Items
                .OfType<OrientationChoice>().Single(item => item.Value == candidate.Orientation);
            if (candidate.HasEditableScale && candidate.ScalePercent is { } editableScale)
            {
                DisplayScaleSelector.Items.Clear();
                foreach (var option in candidate.SupportedScalePercents.Append(editableScale).Distinct())
                    DisplayScaleSelector.Items.Add(new ScaleChoice(option,
                        option == candidate.RecommendedScalePercent));
                DisplayScaleSelector.SelectedItem = DisplayScaleSelector.Items
                    .OfType<ScaleChoice>().Single(item => item.Value == editableScale);
                DisplayScaleSelector.Visibility = Visibility.Visible;
                DisplayScaleFallback.Visibility = Visibility.Collapsed;
                DisplayScaleDetails.Visibility = Visibility.Visible;
            }
            else if (candidate.Advanced.ScalePercent is { } scale)
            {
                DisplayScaleValue.Text = $"{scale}%";
                DisplayScaleSelector.Visibility = Visibility.Collapsed;
                DisplayScaleFallback.Visibility = Visibility.Visible;
                DisplayScaleDetails.Visibility = Visibility.Visible;
            }
            else DisplayScaleDetails.Visibility = Visibility.Collapsed;
            RenderBrightness(candidate.Brightness);
            DisplayAdvancedDetails.Children.Clear();
            SettingsProperty(DisplayAdvancedDetails, "DisplayCore ID", candidate.DisplayId.Value.ToString());
            if (_topology.SelectedDisplay is { } selected)
                SettingsProperty(DisplayAdvancedDetails, "Detected device", selected.DetectedName);
            var info = candidate.Advanced;
            if (info.DesktopResolution is { } desktop)
                SettingsProperty(DisplayAdvancedDetails, "Desktop resolution", Format(desktop));
            if (info.ActiveSignalResolution is { } signal)
                SettingsProperty(DisplayAdvancedDetails, "Active signal resolution", Format(signal));
            if (!string.IsNullOrWhiteSpace(info.AdapterName))
                SettingsProperty(DisplayAdvancedDetails, "GPU", info.AdapterName!);
            if (!string.IsNullOrWhiteSpace(info.Connector))
                SettingsProperty(DisplayAdvancedDetails, "Connector", info.Connector!);
            if (!string.IsNullOrWhiteSpace(info.DynamicRefreshState))
                SettingsProperty(DisplayAdvancedDetails, "Dynamic refresh", info.DynamicRefreshState!);
            DisplayColorDetails.Children.Clear();
            var color = candidate.AdvancedColor;
            var hdr = !color.IsKnown ? "Unknown" : color.HdrSupported switch
            {
                true when color.HdrEnabled == true => "Supported · On",
                true => "Supported · Off",
                false => "Unsupported",
                _ => "Unknown"
            };
            SettingsProperty(DisplayColorDetails, "HDR", hdr);
            if (color.WideColorSupported)
                SettingsProperty(DisplayColorDetails, "Wide color",
                    color.WideColorEnabled == true ? "Supported · On" : "Supported · Off");
            if (color.SdrWhiteLevelNits is { } white)
                SettingsProperty(DisplayColorDetails, "SDR white level", $"{white} nits");
            var colorBits = color.BitsPerColorChannel ?? info.BitsPerColorChannel;
            if (colorBits is { } bits)
                SettingsProperty(DisplayColorDetails, "Bit depth", $"{bits}-bit");
            var encoding = color.ColorEncoding ?? info.ColorEncoding;
            if (!string.IsNullOrWhiteSpace(encoding))
                SettingsProperty(DisplayColorDetails, "Color format", encoding!);
            var colorSpace = color.ColorSpace ?? info.ColorSpace;
            if (!string.IsNullOrWhiteSpace(colorSpace))
                SettingsProperty(DisplayColorDetails, "Color space", colorSpace!);
            var profiles = candidate.ColorProfiles;
            if (!string.IsNullOrWhiteSpace(profiles.DefaultStandardProfile))
                SettingsProperty(DisplayColorDetails, "Color profile",
                    Path.GetFileName(profiles.DefaultStandardProfile));
            if (!string.IsNullOrWhiteSpace(profiles.DefaultExtendedProfile))
                SettingsProperty(DisplayColorDetails, "HDR profile",
                    Path.GetFileName(profiles.DefaultExtendedProfile));
            if (profiles.IsSupported && profiles.AssociatedProfiles.Count == 0)
                SettingsProperty(DisplayColorDetails, "Color profile", "None associated");
            UpdateDisplaySettingsActions();
        }
        finally { _updatingDisplaySettingsUi = false; }
    }

    private void RenderRefreshChoices(DisplaySettingsCandidate candidate)
    {
        DisplayRefreshSelector.Items.Clear();
        foreach (var refresh in candidate.RefreshRates.Append(candidate.RefreshRate).Distinct())
            DisplayRefreshSelector.Items.Add(new RefreshChoice(refresh));
        DisplayRefreshSelector.SelectedItem = DisplayRefreshSelector.Items.OfType<RefreshChoice>()
            .Single(item => item.Value == candidate.RefreshRate);
    }

    private static string Format(DisplayResolution resolution) =>
        $"{resolution.Width} × {resolution.Height}";

    private static void SettingsProperty(StackPanel parent, string label, string value)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(160) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var caption = Text(label, "DisplayCoreMetadataTextStyle");
        caption.FontSize = 15;
        caption.LineHeight = 22;
        caption.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(caption);
        var detail = Text(value);
        detail.TextWrapping = TextWrapping.Wrap;
        detail.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(detail, 1); row.Children.Add(detail);
        row.SizeChanged += InspectorPropertySizeChanged;
        parent.Children.Add(row);
    }

    private void DisplayResolutionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingDisplaySettingsUi || _displaySettingsCandidate is not { } candidate
            || DisplayResolutionSelector.SelectedItem is not ResolutionChoice choice) return;
        if (!candidate.SetResolution(choice.Value)) return;
        _updatingDisplaySettingsUi = true;
        try { RenderRefreshChoices(candidate); }
        finally { _updatingDisplaySettingsUi = false; }
        UpdateDisplaySettingsActions();
    }

    private void DisplayRefreshChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingDisplaySettingsUi || _displaySettingsCandidate is not { } candidate
            || DisplayRefreshSelector.SelectedItem is not RefreshChoice choice) return;
        if (candidate.SetRefreshRate(choice.Value)) UpdateDisplaySettingsActions();
    }

    private void DisplayOrientationChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingDisplaySettingsUi || _displaySettingsCandidate is not { } candidate
            || DisplayOrientationSelector.SelectedItem is not OrientationChoice choice) return;
        if (candidate.SetOrientation(choice.Value)) RenderDisplaySettings();
    }

    private void DisplayScaleChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingDisplaySettingsUi || _displaySettingsCandidate is not { } candidate
            || DisplayScaleSelector.SelectedItem is not ScaleChoice choice) return;
        if (candidate.SetScale(choice.Value)) UpdateDisplaySettingsActions();
    }

    private void DisplayBrightnessChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_updatingBrightnessUi) return;
        _brightnessUserChanged = true;
        DisplayBrightnessValue.Text = $"{Math.Round(args.NewValue)}%";
    }

    private void DisplayBrightnessCommitted(object sender, PointerRoutedEventArgs args) =>
        _ = CommitBrightnessAsync();

    private void DisplayBrightnessKeyCommitted(object sender, KeyRoutedEventArgs args) =>
        ScheduleBrightnessCommit();

    private void ScheduleBrightnessCommit()
    {
        _brightnessCommitDelay?.Cancel();
        _brightnessCommitDelay?.Dispose();
        _brightnessCommitDelay = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _brightnessCommitDelay.Token;
        _ = DelayedCommitAsync(token);
    }

    private async Task DelayedCommitAsync(CancellationToken token)
    {
        try { await Task.Delay(150, token); await CommitBrightnessAsync(); }
        catch (OperationCanceledException) { }
    }

    private void RenderBrightness(BrightnessCapability brightness)
    {
        _updatingBrightnessUi = true;
        try
        {
            var available = brightness.State == BrightnessCapabilityState.Supported
                && brightness.CurrentPercent is not null;
            DisplayBrightnessEditor.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            DisplayBrightnessUnavailable.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
            if (brightness.CurrentPercent is not { } value) return;
            DisplayBrightnessSlider.Value = value;
            DisplayBrightnessSlider.IsEnabled = brightness.CanWrite;
            DisplayBrightnessValue.Text = $"{value}%";
        }
        finally { _updatingBrightnessUi = false; }
    }

    private async Task CommitBrightnessAsync()
    {
        if (!_brightnessUserChanged || _updatingBrightnessUi || _applyingBrightness
            || _displayBrightness is null
            || _displaySettingsCandidate is not { } candidate || !candidate.Brightness.CanWrite)
            return;
        using var mutation = AcquireDisplayMutation();
        if (mutation is null) return;
        _applyingBrightness = true;
        _brightnessUserChanged = false;
        DisplayBrightnessSlider.IsEnabled = false;
        try
        {
            var requested = (uint)Math.Round(DisplayBrightnessSlider.Value);
            var result = await _displayBrightness.SetAsync(candidate.DisplayId, requested,
                _lifetime.Token);
            if (result.Succeeded && result.ObservedPercent is { } observed)
            {
                candidate.RefreshBrightness(candidate.Brightness with { CurrentPercent = observed });
                RenderBrightness(candidate.Brightness);
            }
            else
            {
                _updatingBrightnessUi = true;
                DisplayBrightnessSlider.Value = candidate.Brightness.CurrentPercent ?? 0;
                DisplayBrightnessValue.Text = $"{candidate.Brightness.CurrentPercent ?? 0}%";
                _updatingBrightnessUi = false;
                ShowMessage("Brightness unchanged", result.Error ??
                    "Windows could not verify the requested brightness.", InfoBarSeverity.Warning);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Brightness update failed for {DisplayId}.",
                candidate.DisplayId);
            ShowMessage("Brightness unavailable", "Windows could not update this display.",
                InfoBarSeverity.Warning);
        }
        finally
        {
            _applyingBrightness = false;
            DisplayBrightnessSlider.IsEnabled = candidate.Brightness.CanWrite;
        }
    }

    private void ResetDisplaySettingsClicked(object sender, RoutedEventArgs args)
    {
        // Reset is intentionally local and immediate: it returns every pending field to the
        // latest authoritative baseline loaded from Windows (or promoted after a verified apply).
        _displaySettingsCandidate?.Reset();
        RenderDisplaySettings();
    }

    private async Task ReconcileDisplaySettingsAsync()
    {
        if (_displaySettings is null || _topology.SelectedIdentity is not { } identity
            || _displaySettingsCandidate is not { } candidate
            || candidate.DisplayId != identity) return;
        try
        {
            var snapshot = await _displaySettings.GetAsync(identity, _lifetime.Token);
            if (_closed || _topology.SelectedIdentity != identity
                || _displaySettingsCandidate != candidate) return;
            if (candidate.RefreshBrightness(snapshot.Brightness))
            {
                RenderBrightness(candidate.Brightness);
                _logger.LogInformation(
                    "BRIGHTNESS external_refresh display={DisplayId}; observed={Observed}.",
                    identity, candidate.Brightness.CurrentPercent);
            }
            if (candidate.HasAuthoritativeBaseline(snapshot))
            {
                _logger.LogDebug(
                    "Display settings reconciliation found no authoritative change for {DisplayId}; preserving the current candidate without redrawing the panel.",
                    identity);
                return;
            }
            _displaySettingsCandidate = new(snapshot);
            _loadedDisplaySettingsIdentity = identity;
            RenderDisplaySettings();
            _logger.LogInformation(
                "Display settings changed outside DisplayCore for {DisplayId}; the stale candidate was replaced from the new authoritative baseline.",
                identity);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.LogWarning(exception,
                "Display settings reconciliation failed for {DisplayId}; preserving the last visible state until the next refresh.",
                identity);
        }
    }

    private async void ApplyDisplaySettingsClicked(object sender, RoutedEventArgs args)
    {
        if (_applyingDisplaySettings || _displaySettingsTransaction is null
            || _displaySettingsCandidate is not { IsDirty: true } candidate) return;
        var mutation = AcquireDisplayMutation();
        if (mutation is null) return;
        _displaySettingsMutation = mutation;
        _applyingDisplaySettings = true;
        _displaySettingsNotifications.Begin();
        var provisionalStarted = false;
        UpdateDisplaySettingsActions();
        try
        {
            var requiresConfirmation = candidate.ModeIsDirty || candidate.ScaleIsDirty;
            var result = await _displaySettingsTransaction.ApplyAsync(candidate, _lifetime.Token);
            if (_closed) return;
            if (result.Succeeded && requiresConfirmation)
            {
                provisionalStarted = true;
                _provisionalDisplaySettingsCandidate = candidate;
                try
                {
                    if (_displaySettings is null)
                        throw new InvalidOperationException("Display settings discovery is unavailable.");
                    var provisional = await _displaySettings.GetAsync(candidate.DisplayId, _lifetime.Token);
                    candidate.CaptureVerifiedProvisional(provisional);
                    StartDisplaySettingsConfirmation(candidate);
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception,
                        "DISPLAY_CONFIRM manual_revert reason=confirmation_surface_unavailable.");
                    await RevertProvisionalDisplaySettingsAsync();
                }
                return;
            }
            var baselinePromoted = !result.Succeeded
                || await PromoteDisplaySettingsBaselineAsync(candidate, _lifetime.Token);
            ShowMessage(result.Succeeded ? "Display settings applied" : "Display settings weren't applied",
                result.Succeeded && baselinePromoted ? "Windows confirmed the selected display settings."
                    : result.Succeeded ? "Windows applied the settings, but DisplayCore needs a Refresh before another change."
                    : DisplayLayoutFailureMessage(result.ApplyResult),
                result.Succeeded && baselinePromoted ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            if (!result.Succeeded || !baselinePromoted) await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_closed) ShowMessage("Display settings weren't applied",
                "DisplayCore couldn't safely change this display mode.", InfoBarSeverity.Error);
        }
        finally
        {
            _applyingDisplaySettings = false;
            if (!provisionalStarted) await CompleteOwnedDisplaySettingsTransactionAsync();
            if (!_closed) UpdateDisplaySettingsActions();
        }
    }

    private void StartDisplaySettingsConfirmation(DisplaySettingsCandidate candidate)
    {
        _provisionalDisplaySettingsCandidate = candidate;
        _displaySettingsConfirmation.Start(15);
        _displaySettingsConfirmationTimer.Start();
        _logger.LogInformation(
            "DISPLAY_CONFIRM started display={DisplayId}; seconds=15; modeDirty={ModeDirty}; scaleDirty={ScaleDirty}.",
            candidate.DisplayId, candidate.ModeIsDirty, candidate.ScaleIsDirty);
        CloseDisplaySettingsConfirmationWindows();
        var window = new DisplaySettingsConfirmationWindow(PrimaryNavigation.ActualTheme,
            KeepProvisionalDisplaySettings, RevertProvisionalDisplaySettings);
        _displaySettingsConfirmationWindows.Add(window);
        window.UpdateCountdown(_displaySettingsConfirmation.RemainingSeconds);
        window.Activate();
        window.Place(DisplayArea.Primary.WorkArea);
        UpdateDisplaySettingsActions();
    }

    private async void DisplaySettingsConfirmationTick(object? sender, object args)
    {
        if (!_displaySettingsConfirmation.Tick())
        {
            UpdateDisplaySettingsConfirmationWindows();
            return;
        }
        _logger.LogWarning("DISPLAY_CONFIRM timeout_revert.");
        await RevertProvisionalDisplaySettingsAsync();
    }

    private async void KeepProvisionalDisplaySettings()
    {
        if (!_displaySettingsConfirmation.Keep()
            || _provisionalDisplaySettingsCandidate is not { } candidate) return;
        _logger.LogInformation("DISPLAY_CONFIRM keep display={DisplayId}.", candidate.DisplayId);
        _displaySettingsConfirmationTimer.Stop();
        CloseDisplaySettingsConfirmationWindows();
        _applyingDisplaySettings = true;
        UpdateDisplaySettingsActions();
        var promoted = await PromoteDisplaySettingsBaselineAsync(candidate, _lifetime.Token);
        if (!promoted)
        {
            _logger.LogWarning(
                "DISPLAY_CONFIRM keep verification did not match the provisional candidate; restoring the rollback baseline.");
            await RevertProvisionalDisplaySettingsAsync();
            return;
        }
        _provisionalDisplaySettingsCandidate = null;
        _applyingDisplaySettings = false;
        ShowMessage("Display settings kept", "The verified display setup is now the new baseline.",
            InfoBarSeverity.Success);
        await CompleteOwnedDisplaySettingsTransactionAsync();
        UpdateDisplaySettingsActions();
    }

    private async void RevertProvisionalDisplaySettings()
    {
        if (!_displaySettingsConfirmation.Revert()) return;
        _logger.LogWarning("DISPLAY_CONFIRM manual_revert.");
        await RevertProvisionalDisplaySettingsAsync();
    }

    private async Task RevertProvisionalDisplaySettingsAsync()
    {
        if (_provisionalDisplaySettingsCandidate is not { } candidate
            || _displaySettingsTransaction is null) return;
        _displaySettingsConfirmationTimer.Stop();
        CloseDisplaySettingsConfirmationWindows();
        _applyingDisplaySettings = true;
        UpdateDisplaySettingsActions();
        DisplaySettingsApplyResult result;
        DisplaySettingsSnapshot? observed = null;
        try
        {
            result = await _displaySettingsTransaction.RevertAsync(candidate, _lifetime.Token);
            if (_displaySettings is not null)
                observed = await _displaySettings.GetAsync(candidate.DisplayId, _lifetime.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception,
                "DISPLAY_CONFIRM rollback_failure display={DisplayId}; restoration threw.",
                candidate.DisplayId);
            result = new(new(ProfileApplyStatus.RollbackFailed,
                ["The safety restoration failed unexpectedly."], NativeMutationAttempted: true,
                RollbackAttempted: true));
        }
        var restored = result.Succeeded && observed is not null
            && candidate.HasAuthoritativeBaseline(observed);
        if (restored)
        {
            candidate.PromoteVerified(observed!);
            if (_topology.SelectedIdentity == candidate.DisplayId)
            {
                _displaySettingsCandidate = candidate;
                _loadedDisplaySettingsIdentity = candidate.DisplayId;
                RenderDisplaySettings();
            }
            _logger.LogInformation("DISPLAY_CONFIRM rollback_success display={DisplayId}.",
                candidate.DisplayId);
            ShowMessage("Previous display settings restored",
                "DisplayCore verified the original display setup.", InfoBarSeverity.Success);
        }
        else
        {
            if (observed is not null && _topology.SelectedIdentity == candidate.DisplayId)
            {
                _displaySettingsCandidate = new(observed);
                _loadedDisplaySettingsIdentity = candidate.DisplayId;
                RenderDisplaySettings();
            }
            _logger.LogError(
                "DISPLAY_CONFIRM rollback_failure display={DisplayId}; diagnostics={Diagnostics}.",
                candidate.DisplayId, string.Join(" | ", result.ApplyResult.Diagnostics));
            ShowMessage("Display settings restoration needs attention",
                DisplayLayoutFailureMessage(result.ApplyResult)
                + " Open Display Settings to review the current configuration.",
                InfoBarSeverity.Error);
        }
        _provisionalDisplaySettingsCandidate = null;
        _applyingDisplaySettings = false;
        await CompleteOwnedDisplaySettingsTransactionAsync();
        UpdateDisplaySettingsActions();
    }

    private void UpdateDisplaySettingsConfirmationWindows()
    {
        foreach (var window in _displaySettingsConfirmationWindows)
            window.UpdateCountdown(_displaySettingsConfirmation.RemainingSeconds);
    }

    private void CloseDisplaySettingsConfirmationWindows()
    {
        foreach (var window in _displaySettingsConfirmationWindows.ToArray())
            window.CloseSafely();
        _displaySettingsConfirmationWindows.Clear();
    }

    private async Task CompleteOwnedDisplaySettingsTransactionAsync()
    {
        try
        {
            var hadDeferredNotification = _displaySettingsNotifications.Complete();
            if (!_closed)
            {
                _logger.LogInformation(
                    "DisplayCore-owned settings transaction completed; refreshing monitor captions from Windows. Deferred notification={DeferredNotification}.",
                    hadDeferredNotification);
                await RefreshAsync(invalidateDisplaySettings: true);
            }
        }
        finally { _displaySettingsMutation?.Dispose(); _displaySettingsMutation = null; }
    }

    private async Task<bool> PromoteDisplaySettingsBaselineAsync(DisplaySettingsCandidate candidate,
        CancellationToken cancellationToken)
    {
        if (_displaySettings is null) return false;
        try
        {
            var requestedScale = candidate.ScaleIsDirty ? candidate.ScalePercent : null;
            var verified = await _displaySettings.GetAsync(candidate.DisplayId, cancellationToken);
            var requestedModeMatches = !candidate.ModeIsDirty
                || verified.Resolution == candidate.Resolution
                && verified.RefreshRate == candidate.RefreshRate
                && verified.Orientation == candidate.Orientation;
            if (_closed || !requestedModeMatches
                || requestedScale is not null && verified.Scale?.CurrentPercent != requestedScale)
                return false;
            candidate.PromoteVerified(verified);
            if (_topology.SelectedIdentity == candidate.DisplayId)
            {
                _displaySettingsCandidate = candidate;
                _loadedDisplaySettingsIdentity = candidate.DisplayId;
                RenderDisplaySettings();
            }
            _logger.LogInformation(
                "SCALE state refresh display={DisplayId}; authoritativeBaseline={ScalePercent}; candidateReset=true; dirty={Dirty}.",
                candidate.DisplayId, candidate.ScalePercent, candidate.IsDirty);
            return !candidate.IsDirty;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception,
                "SCALE state refresh display={DisplayId}; candidateReset=false.", candidate.DisplayId);
            InvalidateDisplaySettings();
            return false;
        }
    }

    private void UpdateDisplaySettingsActions()
    {
        var dirty = _displaySettingsCandidate?.IsDirty == true;
        var provisional = _provisionalDisplaySettingsCandidate is not null;
        ResetDisplaySettingsButton.IsEnabled = dirty && !_applyingDisplaySettings && !provisional;
        ApplyDisplaySettingsButton.IsEnabled = dirty && !_applyingDisplaySettings && !provisional;
        DisplayResolutionSelector.IsEnabled = !_applyingDisplaySettings && !provisional;
        DisplayRefreshSelector.IsEnabled = !_applyingDisplaySettings && !provisional;
        DisplayOrientationSelector.IsEnabled = !_applyingDisplaySettings && !provisional;
        DisplayScaleSelector.IsEnabled = !_applyingDisplaySettings && !provisional;
    }

    private async void RefreshDisplaysClicked(object sender, RoutedEventArgs args) =>
        await RefreshAsync(manual: true);

    private sealed record ResolutionChoice(DisplayResolution Value)
    {
        public override string ToString() => Format(Value);
    }
    private sealed record RefreshChoice(RefreshRate Value)
    {
        public override string ToString() => Value.Hertz is { } hz ? $"{hz:0.##} Hz" : "Unavailable";
    }
    private sealed record OrientationChoice(DisplayOrientation Value)
    {
        public override string ToString() => Value switch
        {
            DisplayOrientation.LandscapeFlipped => "Landscape (flipped)",
            DisplayOrientation.PortraitFlipped => "Portrait (flipped)",
            _ => Value.ToString()
        };
    }
    private sealed record ScaleChoice(uint Value, bool IsRecommended)
    {
        public override string ToString() => IsRecommended
            ? $"{Value}% (Recommended)" : $"{Value}%";
    }
    private async Task RefreshInactiveDisplaysAsync()
    {
        if (_displayRecovery is null) return;
        try
        {
            var current = await _displayRecovery.GetConnectedInactiveDisplaysAsync(_lifetime.Token);
            if (_closed || _connectedInactiveDisplays.SequenceEqual(current)) return;
            _connectedInactiveDisplays = current;
            RenderInactiveDisplays();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Connected inactive display discovery failed.");
            // Do not present stale entries or fall back to historical monitors.
            _connectedInactiveDisplays = [];
            if (!_closed) RenderInactiveDisplays();
        }
    }

    private void RenderInactiveDisplays()
    {
        InactiveDisplaysList.Children.Clear();
        foreach (var display in _connectedInactiveDisplays)
        {
            var name = display.Name;
            if (!string.IsNullOrWhiteSpace(display.MonitorDevicePath))
            {
                // Historical records may supply a label only for an endpoint present in
                // the fresh native result. They never decide whether it is connected.
                var matches = _lastSnapshot?.KnownDisplays.Where(item => string.Equals(
                    item.Display.LastConnection?.MonitorDevicePath, display.MonitorDevicePath,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches is { Length: 1 })
                    name = _aliases?.Resolve(matches[0].Display.Id, name) ?? name;
            }
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(Text(name));
            row.Children.Add(Text("Connected · Disabled", "DisplayCoreMetadataTextStyle"));
            InactiveDisplaysList.Children.Add(row);
        }
        InactiveDisplaysSection.Visibility = InactiveDisplaysList.Children.Count == 0
            ? Visibility.Collapsed : Visibility.Visible;
    }
    private void TopologySelectionChanged(object sender, EventArgs args)
    { TopologySurface.Show(_topology); DisplaysTopology.Show(_topology); UpdateDisplayLayoutActions(); RenderSelectedDisplay(); }

    private void DisplayLayoutChanged(object sender, EventArgs args)
    {
        TopologySurface.Show(_topology);
        UpdateDisplayLayoutActions();
        RenderSelectedDisplay();
    }

    private void InvalidDisplayLayoutRejected(object sender, EventArgs args) =>
        SetDisplayLayoutNotice("That position can't be used",
            "Displays can't overlap or be separated. Place this display against another display and try again.",
            InfoBarSeverity.Warning);

    private void ResetDisplayLayoutClicked(object sender, RoutedEventArgs args)
    {
        if (!_topology.CancelPending()) return;
        DisplaysTopology.RefreshLayout();
        TopologySurface.Show(_topology);
        UpdateDisplayLayoutActions();
        RenderSelectedDisplay();
        SetDisplayLayoutNotice("Layout reset", "No display changes were applied.",
            InfoBarSeverity.Informational);
    }

    private void MakePrimaryDisplayClicked(object sender, RoutedEventArgs args)
    {
        if (_applyingDisplayLayout || _topology.SelectedIdentity is not { } identity
            || !_topology.SetPendingPrimary(identity)) return;
        DisplaysTopology.Show(_topology);
        UpdateDisplayLayoutActions();
        RenderSelectedDisplay();
        SetDisplayLayoutNotice("Primary display change ready",
            "Review the layout, then choose Apply layout. Nothing has changed in Windows yet.",
            InfoBarSeverity.Informational);
    }

    private async void ApplyDisplayLayoutClicked(object sender, RoutedEventArgs args)
    {
        if (!EnsureBackgroundActivity() || _displayLayout is null || _applyingDisplayLayout
            || !_topology.CanApplyPendingLayout) return;
        using var mutation = AcquireDisplayMutation();
        if (mutation is null) return;
        DisplayLayoutRequest request;
        try { request = _topology.CreateLayoutRequest(); }
        catch (InvalidOperationException exception)
        {
            SetDisplayLayoutNotice("Layout isn't ready", exception.Message, InfoBarSeverity.Warning);
            return;
        }
        _applyingDisplayLayout = true;
        UpdateDisplayLayoutActions();
        SetDisplayLayoutNotice("Applying layout", "Windows is validating the arrangement.",
            InfoBarSeverity.Informational);
        try
        {
            var result = await _displayLayout.ApplyAsync(request, _lifetime.Token);
            if (_closed) return;
            if (result.Succeeded)
            {
                _topology.CancelPending();
                SetDisplayLayoutNotice("Layout applied",
                    "Windows confirmed the new display arrangement.", InfoBarSeverity.Success);
            }
            else
            {
                SetDisplayLayoutNotice("DisplayCore couldn't apply this arrangement",
                    DisplayLayoutFailureMessage(result.ApplyResult),
                    result.ApplyResult.Status == ProfileApplyStatus.RollbackFailed
                        ? InfoBarSeverity.Error : InfoBarSeverity.Warning);
            }
            await RefreshAsync();
            await ReloadProfilesAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_closed) SetDisplayLayoutNotice("Layout wasn't applied",
                "DisplayCore couldn't safely change the display arrangement.", InfoBarSeverity.Error);
        }
        finally
        {
            _applyingDisplayLayout = false;
            if (!_closed) UpdateDisplayLayoutActions();
        }
    }

    private void UpdateDisplayLayoutActions()
    {
        var identitiesAvailable = _topology.Displays.Count > 0
            && _topology.Displays.All(display => display.Identity is not null);
        DisplaysTopology.IsInteractive = identitiesAvailable && !_applyingDisplayLayout;
        RenameDisplayButton.IsEnabled = !_applyingDisplayLayout && _topology.SelectedIdentity is not null;
        ResetDisplayLayoutButton.IsEnabled = !_applyingDisplayLayout && _topology.HasPendingChanges;
        var layoutReady = _topology.CanApplyPendingLayout;
        ApplyDisplayLayoutButton.IsEnabled = !_applyingDisplayLayout && layoutReady;
        ApplyDisplayLayoutButton.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
            layoutReady || _applyingDisplayLayout
                ? "AccentButtonStyle"
                : "DisplayCorePendingApplyButtonStyle"];
        if (_topology.SelectedDisplay is { } selected)
        {
            var primaryPending = selected.Identity is { } selectedId
                && _topology.PendingPrimaryIdentity == selectedId;
            MakePrimaryDisplayButton.IsEnabled = !_applyingDisplayLayout && !selected.IsPrimary && !primaryPending;
        }
    }

    private void SetDisplayLayoutNotice(string title, string message, InfoBarSeverity severity)
    {
        ShowMessage(title, message, severity);
    }

    private static string DisplayLayoutFailureMessage(ProfileApplyResult result) => result.Status switch
    {
        ProfileApplyStatus.RolledBack =>
            "Windows couldn't confirm the requested display configuration. Your previous arrangement was restored.",
        ProfileApplyStatus.RollbackFailed =>
            "Windows couldn't confirm the requested display configuration, and the previous arrangement could not be verified. Check Windows Display settings.",
        ProfileApplyStatus.Ambiguous or ProfileApplyStatus.Unavailable =>
            "The connected displays could not be identified safely. Refresh the page and try again.",
        _ when !result.NativeMutationAttempted =>
            "Windows rejected the requested display configuration. No display changes were made.",
        _ => "Windows couldn't confirm the requested display configuration."
    };
    private void RenderPageWarnings(DisplaySnapshot snapshot)
    {
        var warnings = PageWarningPresenter.Create(snapshot);
        SetWarning(DisplayWarningBar, "Display information", warnings.Displays.Concat(_notificationWarning is null ? [] : new[] { _notificationWarning }));
        SetWarning(ProfileWarningBar, "Profile information", warnings.Profiles);
        SetWarning(WallpaperWarningBar, warnings.WallpaperTitle, warnings.Wallpapers);
        var warningAction = warnings.ShowWallpaperSettingsLink ? "settings"
            : warnings.ShowWallpaperRestoreAction ? "restore" : null;
        WallpaperWarningActionLink.Tag = warningAction;
        WallpaperWarningActionLink.Content = warningAction == "settings"
            ? "Open Background settings" : "Restore saved wallpapers";
        WallpaperWarningActionLink.Visibility = warningAction is null
            ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(WallpaperWarningActionLink, warningAction == "settings"
            ? "Open Windows Background settings" : "Restore saved per-display wallpapers");
        ToolTipService.SetToolTip(WallpaperWarningActionLink, warningAction == "settings"
            ? "Open Windows background settings" : "Restore saved per-display wallpapers");
    }
    private static void SetWarning(InfoBar bar, string title, IEnumerable<string> warnings)
    {
        var messages = warnings.Distinct().ToArray();
        var message = string.Join(Environment.NewLine, messages);
        var isOpen = messages.Length > 0;
        // Native display notifications can produce several equivalent observations during
        // a bounded convergence epoch. Reopening an unchanged InfoBar on every observation
        // restarts its visual transition and makes the surrounding page appear to flicker.
        if (!string.Equals(bar.Title, title, StringComparison.Ordinal)) bar.Title = title;
        if (!string.Equals(bar.Message, message, StringComparison.Ordinal)) bar.Message = message;
        if (bar.IsOpen != isOpen) bar.IsOpen = isOpen;
    }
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
                if (changed) RenderProfiles();
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception) { if (!_closed) ShowMessage("Profiles unavailable", "Saved profiles couldn't be loaded right now.", InfoBarSeverity.Warning); }
    }
    private async void ApplyProfileClicked(object sender, RoutedEventArgs args)
    {
        if (!EnsureBackgroundActivity()) return;
        if (_profilePresentation is null || sender is not Button { Tag: Guid id }) return;
        var profile = _profilePresentation.Profiles.SingleOrDefault(p => p.Preview.Profile.Id == id); if (profile is null) return;
        try
        {
            var outcome = await _profilePresentation.ApplyAsync(id, _lifetime.Token);
            if (_closed) return;
            if (outcome.Result?.Succeeded == true) ShowMessage("Profile applied: " + profile.Preview.Profile.Name, "", InfoBarSeverity.Success);
            else if (outcome.Result is { } result)
            {
                var available = _topology.KnownDisplays.Where(display => display.IsAvailable)
                    .Select(display => display.Identity)
                    .Concat(_topology.Displays.Where(display => display.Identity is not null)
                        .Select(display => display.Identity!.Value))
                    .ToHashSet();
                var missing = profile.Preview.Displays.Where(display => display.Enabled
                        && !available.Contains(display.Identity))
                    .Select(display => display.Name).ToArray();
                var feedback = ProfileCommandFeedbackPresentation.Create(
                    profile.Preview.Profile.Name, result.Status, missing);
                if (feedback is not null) ShowMessage(feedback.Title, feedback.Message,
                    feedback.Severity switch
                    {
                        UserNotificationSeverity.Error => InfoBarSeverity.Error,
                        UserNotificationSeverity.Warning => InfoBarSeverity.Warning,
                        _ => InfoBarSeverity.Informational
                    });
            }
            else if (outcome.Feedback is { } feedback) ShowMessage(feedback.Title, feedback.Message,
                feedback.Severity == UserNotificationSeverity.Error
                    ? InfoBarSeverity.Error : InfoBarSeverity.Warning);
            await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception) { if (!_closed) ShowMessage($"Couldn't apply “{profile.Preview.Profile.Name}”",
            "The display arrangement couldn't be changed.", InfoBarSeverity.Error); }
    }
    private async void RestoreAllDisplaysClicked(object sender, RoutedEventArgs args)
    {
        if (!EnsureBackgroundActivity() || _displayRecovery is null || _applyingProfileRecovery) return;
        using var mutation = AcquireDisplayMutation();
        if (mutation is null) return;
        _applyingProfileRecovery = true;
        RestoreAllDisplaysButton.IsEnabled = false;
        try
        {
            var result = await _displayRecovery.RestoreAllDisplaysAsync(_lifetime.Token);
            if (_closed) return;
            ShowMessage(result.Succeeded
                    ? result.Changed ? "All displays enabled" : "Displays already enabled"
                    : "Couldn't enable all displays",
                result.Message, result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
            await RefreshAsync();
            await ReloadProfilesAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_closed) ShowMessage("Couldn't enable all displays",
                "DisplayCore couldn't enable the connected displays.", InfoBarSeverity.Error);
        }
        finally
        {
            _applyingProfileRecovery = false;
            if (!_closed) RestoreAllDisplaysButton.IsEnabled = true;
        }
    }
    private async void DeleteProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || sender is not FrameworkElement { Tag: Guid id }) return;
        var name = _profilePresentation?.Profiles.FirstOrDefault(p => p.Preview.Profile.Id == id)?.Preview.Profile.Name;
        ProfileDeletionImpact impact;
        try { impact = await _profiles.GetDeleteImpactAsync(id, _lifetime.Token); }
        catch (Exception) { ShowMessage("Couldn't delete profile", "DisplayCore couldn't prepare that change.", InfoBarSeverity.Error); return; }
        var dependency = impact.DependentHotkeyCount == 0
            ? "This profile will be removed."
            : $"{impact.DependentHotkeyCount} hotkey{(impact.DependentHotkeyCount == 1 ? " uses" : "s use")} this profile and will also be removed.";
        if (!await ConfirmAsync($"Delete “{name ?? "profile"}”?", dependency, "Delete")) return;
        try { await _profiles.DeleteAsync(id, _lifetime.Token); ProfilesChanged?.Invoke(this, EventArgs.Empty); await ReloadProfilesAsync(); }
        catch (Exception) { if (!_closed) ShowMessage("Couldn't delete profile", "The saved profile wasn't changed.", InfoBarSeverity.Error); }
    }
    private async void RenameProfileClicked(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: Guid id }) await NavigateToProfileHotkeyAsync(id);
    }
    private async Task<bool> ConfirmAsync(string title, string content, string action)
    {
        var dialog = new ContentDialog { XamlRoot = ShellContent.XamlRoot, RequestedTheme = PrimaryNavigation.ActualTheme, Title = title,
            Content = content, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    private void ManageProfilesClicked(object sender, RoutedEventArgs args) => Navigate("Profiles");
    private async void WindowsSettingsClicked(object sender, RoutedEventArgs args) => await ShellActionAsync(WindowsShell.OpenDisplaySettingsAsync);
    private async void DisplayTroubleClicked(object sender, RoutedEventArgs args)
    {
        TextBlock HelpText(string copy, string style, string brush) => new()
        {
            Text = copy,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[style],
            Foreground = ResourceBrush(brush)
        };

        Expander Topic(string title, string detail, bool logs = false)
        {
            var copy = new StackPanel { Spacing = 10 };
            copy.Children.Add(HelpText(detail, "DisplayCoreMetadataTextStyle", "DisplayCoreTextSecondaryBrush"));
            if (logs)
            {
                var openLogs = new Button
                {
                    Content = "Open logs folder",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSecondaryButtonStyle"]
                };
                openLogs.Click += OpenLogsClicked;
                ToolTipService.SetToolTip(openLogs, "Open the diagnostic logs folder");
                copy.Children.Add(openLogs);
            }
            return new Expander
            {
                Header = HelpText(title, "DisplayCoreBodyStrongTextStyle", "DisplayCoreTextPrimaryBrush"),
                Content = copy,
                IsExpanded = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0)
            };
        }

        var content = new StackPanel
        {
            Width = Math.Min(430, Math.Max(240, ShellContent.ActualWidth - 100)),
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            RequestedTheme = PrimaryNavigation.ActualTheme
        };
        content.Children.Add(HelpText("Choose the issue you're seeing.",
            "DisplayCoreMetadataTextStyle", "DisplayCoreTextSecondaryBrush"));
        content.Children.Add(Topic("A display is missing",
            "Check the monitor's power, input and cable, then refresh. If it is connected but disabled, use Enable all displays on the Displays page. If Windows cannot detect it either, check the cable or dock connection."));
        content.Children.Add(Topic("Resolution or rotation looks wrong",
            "After applying a change, choose Revert in the confirmation window or let its countdown finish. If restoration needs attention, open Windows Settings to review the current display setup."));
        content.Children.Add(Topic("A wallpaper won't change",
            "Check that you've selected the intended display and a valid picture. If Windows is using a slideshow, switch its background to Picture before retrying."));
        content.Children.Add(Topic("The app is slow or an action fails",
            "Enable Diagnostic logging in Settings if the issue repeats. Share the latest log with a description of what you changed.", logs: true));

        var dialog = new ContentDialog
        {
            XamlRoot = ShellContent.XamlRoot,
            RequestedTheme = PrimaryNavigation.ActualTheme,
            Title = HelpText("Troubleshooting", "DisplayCoreSectionTitleTextStyle", "DisplayCoreTextPrimaryBrush"),
            Background = ResourceBrush("DisplayCoreSurfaceBrush"),
            Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush"),
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = Math.Min(400, Math.Max(160, ShellContent.ActualHeight - 220)),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            PrimaryButtonText = "Refresh now",
            SecondaryButtonText = "Windows Settings",
            CloseButtonText = "Close",
            PrimaryButtonStyle = ButtonStyleWithHelp("AccentButtonStyle", "Refresh connected display information"),
            SecondaryButtonStyle = ButtonStyleWithHelp("DisplayCoreSecondaryButtonStyle", "Open Windows Display Settings"),
            CloseButtonStyle = ButtonStyleWithHelp("DisplayCoreSecondaryButtonStyle", "Close troubleshooting help"),
            DefaultButton = ContentDialogButton.Primary,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileDialogStyle"]
        };
        // ContentDialog's popup is outside the page tree: resolve its chrome from the app theme too.
        dialog.Resources["ContentDialogBackground"] = ResourceBrush("DisplayCoreSurfaceBrush");
        dialog.Resources["ContentDialogTopOverlay"] = ResourceBrush("DisplayCoreSurfaceBrush");
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            await ShellActionAsync(WindowsShell.OpenDisplaySettingsAsync);
            return;
        }
        if (result != ContentDialogResult.Primary) return;

        var refreshed = await RefreshAsync(manual: true);
        if (!refreshed) return;
        var count = _topology.Displays.Count;
        var resultMessage = DisplayTroubleshootingPresentation.RefreshResult(count);
        if (count == 0)
            ShowMessage("No displays found", resultMessage, InfoBarSeverity.Warning);
        else
            ShowMessage("Display check complete", resultMessage, InfoBarSeverity.Success);
    }
    private async void OpenLogsClicked(object sender, RoutedEventArgs args) => await ShellActionAsync(WindowsShell.OpenLogsAsync);
    private async Task ShellActionAsync(Func<Task> action)
    { try { await action(); } catch (Exception) { ShowMessage("Couldn't open that location", "Try again from Windows Explorer.", InfoBarSeverity.Warning); } }
    private void SyncStartup()
    {
        if (_backgroundSettings is null) return;
        _updatingStartup = true;
        var startupEnabled = _backgroundSettings.StartupEnabled;
        StartupToggle.IsOn = startupEnabled;
        StartMinimizedCheckBox.IsChecked = startupEnabled && _backgroundSettings.StartMinimized;
        StartMinimizedCheckBox.IsEnabled = startupEnabled && StartupToggle.IsEnabled;
        _updatingStartup = false;
    }
    private void SyncBackgroundActivity()
    {
        if (_backgroundSettings is null) return;
        var running = _backgroundSettings.IsRunning;
        RunningStatusText.Text = running ? "Running" : "Paused";
        RunningStatusDot.Fill = ResourceBrush(running
            ? "DisplayCoreRunningStatusBrush"
            : "DisplayCorePausedStatusBrush");
        CompactRunningStatusDot.Fill = RunningStatusDot.Fill;
        foreach (var button in new[] { BackgroundActivityButton, CompactBackgroundActivityButton })
        {
            button.Content = AppIcon(running
                ? "DisplayCorePauseIconSource"
                : "DisplayCoreResumeIconSource", 11);
            button.Foreground = ResourceBrush(running
                ? "DisplayCoreDangerBrush"
                : "DisplayCoreAccentBrush");
        }
        var action = running ? "Pause background activity" : "Resume background activity";
        foreach (var button in new[] { BackgroundActivityButton, CompactBackgroundActivityButton })
        {
            AutomationProperties.SetName(button, action);
            ToolTipService.SetToolTip(button, action);
        }
        ToolTipService.SetToolTip(RunningStatus, running ? "Running" : "Paused");
        ToolTipService.SetToolTip(CompactBackgroundControls, running ? "Running" : "Paused");
        AutomationProperties.SetName(RunningStatus,
            running ? "DisplayCore background utility is running" : "DisplayCore background utility is paused");
        AutomationProperties.SetName(CompactBackgroundControls,
            running ? "DisplayCore background utility is running" : "DisplayCore background utility is paused");
    }
    private async void BackgroundActivityClicked(object sender, RoutedEventArgs args)
    {
        if (_backgroundSettings is null) return;
        BackgroundActivityButton.IsEnabled = false;
        CompactBackgroundActivityButton.IsEnabled = false;
        try
        {
            var running = !_backgroundSettings.IsRunning;
            await _backgroundSettings.SetRunningAsync(running, _lifetime.Token);
            SyncBackgroundActivity();
            ShowMessage(running ? "DisplayCore is running" : "Background activity paused",
                running
                    ? "Profiles and hotkeys are active again."
                    : "Profiles, wallpaper application, and hotkeys are paused.",
                InfoBarSeverity.Informational);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally
        {
            if (!_closed)
            {
                BackgroundActivityButton.IsEnabled = true;
                CompactBackgroundActivityButton.IsEnabled = true;
            }
        }
    }
    private bool EnsureBackgroundActivity()
    {
        if (_backgroundSettings?.IsRunning != false) return true;
        ShowMessage("DisplayCore is paused",
            "Select Resume beside the status indicator to use profiles, wallpapers, and hotkeys.",
            InfoBarSeverity.Informational);
        return false;
    }
    private async void StartupToggleChanged(object sender, RoutedEventArgs args)
    {
        if (_updatingStartup || _backgroundSettings is null) return;
        StartupToggle.IsEnabled = false;
        StartMinimizedCheckBox.IsEnabled = false;
        try
        {
            var result = await _backgroundSettings.SetStartupEnabledAsync(StartupToggle.IsOn, _lifetime.Token);
            SyncStartup(); if (!result.Succeeded) ShowMessage("Startup setting wasn't changed",
                "DisplayCore couldn't update Start with Windows.", InfoBarSeverity.Error);
        }
        finally
        {
            if (!_closed)
            {
                StartupToggle.IsEnabled = true;
                SyncStartup();
            }
        }
    }
    private async void StartMinimizedChanged(object sender, RoutedEventArgs args)
    {
        if (_updatingStartup || _backgroundSettings is null) return;
        StartMinimizedCheckBox.IsEnabled = false;
        try
        {
            var result = await _backgroundSettings.SetStartMinimizedAsync(
                StartMinimizedCheckBox.IsChecked == true, _lifetime.Token);
            SyncStartup();
            if (!result.Succeeded) ShowMessage("Startup behavior wasn't changed",
                "DisplayCore couldn't update Start minimized to tray.", InfoBarSeverity.Error);
        }
        finally
        {
            if (!_closed)
                StartMinimizedCheckBox.IsEnabled = _backgroundSettings.StartupEnabled;
        }
    }
    private void SyncDiagnosticLogging()
    {
        if (_diagnosticLogging is null) return;
        var status = _diagnosticLogging.Status;
        _updatingDiagnostics = true;
        DiagnosticLoggingToggle.IsOn = status.Enabled;
        LoggingStatus.Text = status.Error is not null
            ? $"Unavailable: {status.Error}"
            : status.Enabled
                ? "Recording troubleshooting events."
                : "Logging is off.";
        _updatingDiagnostics = false;
    }
    private async void DiagnosticLoggingToggleChanged(object sender, RoutedEventArgs args)
    {
        if (_updatingDiagnostics || _diagnosticLogging is null) return;
        DiagnosticLoggingToggle.IsEnabled = false;
        try
        {
            var requested = DiagnosticLoggingToggle.IsOn;
            var status = await _diagnosticLogging.SetEnabledAsync(requested, _lifetime.Token);
            SyncDiagnosticLogging();
            if (status.Enabled != requested || status.Error is not null)
                ShowMessage("Diagnostic logging wasn't changed",
                    status.Error ?? "DisplayCore could not update the diagnostic logging preference.",
                    InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { if (!_closed) DiagnosticLoggingToggle.IsEnabled = true; }
    }
    private async void GlobalThemeToggleClicked(object sender, RoutedEventArgs args)
    {
        if (!_ready || _updatingAppearance) return;
        var light = sender is ToggleButton { IsChecked: true };
        await SetAppearancePreferenceAsync(AppearancePresentation.FromQuickToggle(light));
    }
    private async void AppearanceSelectionChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready || _updatingAppearance) return;
        var index = sender is FrameworkElement { Tag: string value } && int.TryParse(value, out var parsed)
            ? parsed : 0;
        await SetAppearanceAsync(index);
    }
    private async Task SetAppearanceAsync(int index)
        => await SetAppearancePreferenceAsync(AppearancePresentation.FromIndex(index));
    private async Task SetAppearancePreferenceAsync(AppearancePreference preference)
    {
        if (_appearanceSettings is null) return;
        var version = _appearanceRequests.Begin();
        SyncAppearance(preference);
        await _themeGate.WaitAsync();
        try
        {
            if (!_appearanceRequests.IsCurrent(version)) return;
            await _appearanceSettings.SetAsync(preference, _lifetime.Token);
        }
        catch (Exception)
        {
            if (!_closed && _appearanceRequests.IsCurrent(version))
            {
                SyncAppearance(_appearanceSettings.Current);
                ShowMessage("Appearance wasn't saved", "DisplayCore returned to your previous theme.",
                    InfoBarSeverity.Error);
            }
        }
        finally { _themeGate.Release(); }
    }
    private void SyncAppearance(AppearancePreference preference)
    {
        _updatingAppearance = true;
        var index = AppearancePresentation.ToIndex(preference);
        SystemTheme.IsChecked = index == 0;
        LightTheme.IsChecked = index == 1;
        DarkTheme.IsChecked = index == 2;
        var light = AppearancePresentation.ResolveEffectiveLight(preference,
            PrimaryNavigation.ActualTheme == ElementTheme.Light);
        GlobalThemeToggle.IsChecked = light;
        ToolTipService.SetToolTip(GlobalThemeToggle, light ? "Switch to dark theme" : "Switch to light theme");
        RetargetThemeToggle(light);
        var requestedTheme = preference switch { AppearancePreference.Light => ElementTheme.Light, AppearancePreference.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        RootLayout.RequestedTheme = requestedTheme;
        PrimaryNavigation.RequestedTheme = requestedTheme;
        _updatingAppearance = false; UpdateTitleBar();
    }
    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_ready) return;
        if (_appearanceSettings?.Current == AppearancePreference.System)
        {
            _updatingAppearance = true;
            var light = PrimaryNavigation.ActualTheme == ElementTheme.Light;
            GlobalThemeToggle.IsChecked = light;
            ToolTipService.SetToolTip(GlobalThemeToggle, light ? "Switch to dark theme" : "Switch to light theme");
            RetargetThemeToggle(light);
            _updatingAppearance = false;
        }
        UpdateTitleBar(); RefreshProfilePreviewThemes(); RefreshWallpaperThemes(); SyncBackgroundActivity();
    }
    private void GlobalThemeTogglePointerEntered(object sender, PointerRoutedEventArgs args)
    {
        _themeToggleInteraction = ThemeToggleInteraction.Hover;
        RetargetThemeToggle(GlobalThemeToggle.IsChecked == true);
    }

    private void GlobalThemeTogglePointerExited(object sender, PointerRoutedEventArgs args)
    {
        _themeToggleInteraction = ThemeToggleInteraction.Normal;
        RetargetThemeToggle(GlobalThemeToggle.IsChecked == true);
    }

    private void GlobalThemeTogglePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        _themeToggleInteraction = ThemeToggleInteraction.Pressed;
        RetargetThemeToggle(GlobalThemeToggle.IsChecked == true);
    }

    private void GlobalThemeTogglePointerReleased(object sender, PointerRoutedEventArgs args)
    {
        _themeToggleInteraction = ThemeToggleInteraction.Hover;
        RetargetThemeToggle(GlobalThemeToggle.IsChecked == true);
    }

    private void RetargetThemeToggle(bool light)
    {
        var version = ++_themeToggleVersion;
        var target = ThemeTogglePresentation.State(light, _themeToggleInteraction);
        var fromDiskX = ThemeTogglePresentation.DarkDiskX + GlobalThemeDiskTransform.X;
        var fromMaskSize = GlobalThemeMask.Width;
        var fromMaskY = Canvas.GetTop(GlobalThemeMask);
        var fromTrack = GlobalThemeTrackBrush.Color;
        var fromDisk = GlobalThemeDiskBrush.Color;
        var targetTrack = ColorFromArgb(target.TrackColor);
        var targetDisk = ColorFromArgb(target.DiskColor);
        if (!new UISettings().AnimationsEnabled)
        {
            StopThemeToggleAnimation();
            ApplyThemeToggleFrame(target.DiskX, target.MaskWidth, target.MaskY, targetTrack, targetDisk);
            return;
        }

        _themeToggleAnimation = new(version, fromDiskX, target.DiskX,
            fromMaskSize, target.MaskWidth, fromMaskY, target.MaskY,
            fromTrack, targetTrack, fromDisk, targetDisk);
        _themeToggleClock.Restart();
        CompositionTarget.Rendering -= ThemeToggleRendering;
        CompositionTarget.Rendering += ThemeToggleRendering;
    }

    private void ThemeToggleRendering(object? sender, object args)
    {
        var animation = _themeToggleAnimation;
        if (_closed || animation is null || animation.Version != _themeToggleVersion)
        {
            StopThemeToggleAnimation();
            return;
        }
        var progress = Math.Min(1,
            _themeToggleClock.Elapsed.TotalMilliseconds / ThemeTogglePresentation.Duration.TotalMilliseconds);
        var eased = ThemeTogglePresentation.EaseInOut(progress);
        ApplyThemeToggleFrame(
            animation.FromDiskX + ((animation.ToDiskX - animation.FromDiskX) * eased),
            animation.FromMaskSize + ((animation.ToMaskSize - animation.FromMaskSize) * eased),
            animation.FromMaskY + ((animation.ToMaskY - animation.FromMaskY) * eased),
            LerpColor(animation.FromTrack, animation.ToTrack, eased),
            LerpColor(animation.FromDisk, animation.ToDisk, eased));
        if (progress >= 1) StopThemeToggleAnimation();
    }

    private void StopThemeToggleAnimation()
    {
        CompositionTarget.Rendering -= ThemeToggleRendering;
        _themeToggleClock.Stop();
        _themeToggleAnimation = null;
    }

    private void ApplyThemeToggleFrame(double diskX, double maskSize, double maskY,
        Windows.UI.Color track, Windows.UI.Color disk)
    {
        GlobalThemeDiskTransform.X = diskX - ThemeTogglePresentation.DarkDiskX;
        GlobalThemeMask.Width = GlobalThemeMask.Height = maskSize;
        Canvas.SetLeft(GlobalThemeMask,
            ThemeTogglePresentation.TrackWidth - ThemeTogglePresentation.MaskRight - maskSize);
        Canvas.SetTop(GlobalThemeMask, maskY);
        GlobalThemeTrackBrush.Color = track;
        GlobalThemeMaskBrush.Color = track;
        GlobalThemeDiskBrush.Color = disk;
        // The icon transition follows the existing knob animation, including reduced motion.
        var daylight = Math.Clamp((diskX - ThemeTogglePresentation.DarkDiskX)
            / ThemeTogglePresentation.DiskTravel, 0, 1);
        GlobalThemeSunIcon.Opacity = daylight;
        GlobalThemeMoonIcon.Opacity = 1 - daylight;
        GlobalThemeMoonHint.Opacity = .38 * daylight;
        GlobalThemeSunHint.Opacity = .38 * (1 - daylight);
        GlobalThemeSunRotation.Angle = -45 * (1 - daylight);
    }

    private static Windows.UI.Color ColorFromArgb(uint value) => Windows.UI.Color.FromArgb(
        (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static Windows.UI.Color LerpColor(Windows.UI.Color from, Windows.UI.Color to, double progress) =>
        Windows.UI.Color.FromArgb(
            (byte)Math.Round(from.A + ((to.A - from.A) * progress)),
            (byte)Math.Round(from.R + ((to.R - from.R) * progress)),
            (byte)Math.Round(from.G + ((to.G - from.G) * progress)),
            (byte)Math.Round(from.B + ((to.B - from.B) * progress)));

    private sealed record ThemeToggleAnimation(
        int Version,
        double FromDiskX,
        double ToDiskX,
        double FromMaskSize,
        double ToMaskSize,
        double FromMaskY,
        double ToMaskY,
        Windows.UI.Color FromTrack,
        Windows.UI.Color ToTrack,
        Windows.UI.Color FromDisk,
        Windows.UI.Color ToDisk);
    private void UpdateTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var background = (ResourceBrush("DisplayCoreTitleBarBackgroundBrush") as SolidColorBrush)?.Color;
        var hover = (ResourceBrush("DisplayCoreTitleBarHoverBrush") as SolidColorBrush)?.Color;
        var pressed = (ResourceBrush("DisplayCoreTitleBarPressedBrush") as SolidColorBrush)?.Color;
        var foreground = (ResourceBrush("DisplayCoreTitleBarForegroundBrush") as SolidColorBrush)?.Color;
        var titleBar = AppWindow.TitleBar;
        titleBar.BackgroundColor = titleBar.InactiveBackgroundColor = background;
        titleBar.ForegroundColor = titleBar.InactiveForegroundColor = foreground;
        titleBar.ButtonBackgroundColor = titleBar.ButtonInactiveBackgroundColor = background;
        titleBar.ButtonForegroundColor = titleBar.ButtonInactiveForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonPressedBackgroundColor = pressed;
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = foreground;
    }
    private void ShowMessage(string title, string message, InfoBarSeverity severity)
    {
        // Every completed user action uses the same profile-apply pill. Persistent page
        // warnings remain page-owned because they describe an ongoing system state.
        _ = ShowTransientToastAsync(TransientToastPresentation.Message(title, message), severity);
    }

    private async Task ShowTransientToastAsync(string message, InfoBarSeverity severity)
    {
        var version = ++_toastVersion;
        ToastText.Text = message;
        ConfigureToastSeverity(severity);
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

    private void ConfigureToastSeverity(InfoBarSeverity severity)
    {
        ToastSuccessIcon.Visibility = severity == InfoBarSeverity.Success
            ? Visibility.Visible : Visibility.Collapsed;
        ToastInformationIcon.Visibility = severity == InfoBarSeverity.Informational
            ? Visibility.Visible : Visibility.Collapsed;
        ToastWarningIcon.Visibility = severity == InfoBarSeverity.Warning
            ? Visibility.Visible : Visibility.Collapsed;
        ToastErrorIcon.Visibility = severity == InfoBarSeverity.Error
            ? Visibility.Visible : Visibility.Collapsed;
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
            await UiMotion.NextFrameAsync();
        }
        return false;
    }
    private void OnClosed(object sender, WindowEventArgs args)
    {
        CancelProfileDrag();
        _closed = true; _toastVersion++; _relativeTimer.Stop();
        _displaySettingsConfirmationTimer.Stop();
        CloseDisplaySettingsConfirmationWindows();
        _lifetime.Cancel();
        StopThemeToggleAnimation();
        DetachWheelRouting();
        _windowSizeGuard.Dispose();
        if (_discovery is not null) { _discovery.DisplaysChanged -= OnDisplaysChanged; _discovery.Dispose(); }
        ReallyClosed?.Invoke(this, EventArgs.Empty);
    }
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_provisionalDisplaySettingsCandidate is not null)
        {
            args.Cancel = true;
            if (_displaySettingsConfirmation.IsPending)
            {
                _displaySettingsConfirmation.Revert();
                _logger.LogWarning("DISPLAY_CONFIRM manual_revert triggered by application close.");
                _ = RevertProvisionalDisplaySettingsAsync();
            }
            return;
        }
        if (!_allowClose && _closeRequested?.Invoke() == true) args.Cancel = true;
    }
    public void ShowAndActivate() { if (!_closed) { AppWindow.Show(); Activate(); } }
    public void Hide() { if (!_closed) AppWindow.Hide(); }
    public void CloseForExit() { if (!_closed) { _allowClose = true; Close(); } }
}
