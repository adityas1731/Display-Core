using DisplayCore.Application.Background;
using DisplayCore.Application.Appearance;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Windowing;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace DisplayCore.App;

public sealed partial class MainWindow : Window, IBackgroundWindow
{
    private readonly DisplayTopologyViewModel _topology = new();
    private readonly CancellationTokenSource _lifetime = new();
    private DisplayDiscoveryService? _discovery;
    private IDisplayProfileService? _profiles;
    private ProfilesViewModel? _profilePresentation;
    private IBackgroundSettings? _backgroundSettings;
    private AppearanceSettings? _appearanceSettings;
    private WallpaperLibraryService? _wallpaperLibrary;
    private WallpaperApplyService? _wallpaperApply;
    private DisplaySnapshot? _lastSnapshot;
    private Guid? _selectedWallpaperId;
    private DisplayIdentity? _selectedWallpaperTarget;
    private Func<bool>? _closeRequested;
    private string? _notificationWarning;
    private bool _refreshing, _pendingRefresh, _closed, _allowClose, _updatingStartup, _updatingAppearance,
        _detailsDialogOpen, _updatingWallpaperUi, _applyingWallpaper;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1120, 820));
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
        PrimaryNavigation.ActualThemeChanged += OnActualThemeChanged;
    }

    public event EventHandler? ProfilesChanged;
    public event EventHandler? ReallyClosed;

    public void ConfigureCloseRequest(Func<bool> closeRequested) => _closeRequested = closeRequested;

    public void ConfigureAppearance(AppearanceSettings settings)
    {
        _appearanceSettings = settings;
        _updatingAppearance = true;
        AppearanceSelector.SelectedIndex = AppearancePresentation.ToIndex(settings.Current);
        _updatingAppearance = false;
        ApplyAppearance(settings.Current);
    }

    public void ConfigureBackground(IBackgroundSettings settings)
    {
        _backgroundSettings = settings;
        _updatingStartup = true;
        StartupToggle.IsOn = settings.StartupEnabled;
        _updatingStartup = false;
    }

    public void ConfigureWallpapers(WallpaperLibraryService library, WallpaperApplyService apply)
    {
        _wallpaperLibrary = library;
        _wallpaperApply = apply;
        _ = LoadWallpaperLibraryAsync();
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
                _lastSnapshot = snapshot;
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
            var panel = new StackPanel { Spacing = 3 };
            panel.Children.Add(new TextBlock
            {
                Text = display.Name,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreBodyStrongTextStyle"]
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"Unavailable / disconnected · {display.Identity}",
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataTextStyle"],
                TextWrapping = TextWrapping.Wrap
            });
            KnownDisplaysList.Children.Add(new Border
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSurfaceStyle"],
                Padding = new Thickness(12, 10, 12, 10),
                Child = panel
            });
        }
    }

    private void RenderWallpapers()
    {
        RenderWallpaperLibrary();
        WallpaperStateList.Children.Clear();
        foreach (var display in _topology.Displays)
        {
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 4 };
            text.Children.Add(new TextBlock
            {
                Text = display.Name,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreBodyStrongTextStyle"]
            });
            text.Children.Add(new TextBlock
            {
                Text = display.WallpaperFileName ?? "No confirmed image",
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreBodyTextStyle"]
            });
            row.Children.Add(text);
            var state = new Border
            {
                Background = ResourceBrush("DisplayCoreSurfaceSecondaryBrush"),
                BorderBrush = ResourceBrush("DisplayCoreBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = display.WallpaperState ?? "Unavailable",
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataTextStyle"]
                }
            };
            Grid.SetColumn(state, 1);
            row.Children.Add(state);
            WallpaperStateList.Children.Add(new Border
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSurfaceStyle"],
                Padding = new Thickness(12, 10, 12, 10),
                Child = row
            });
        }
    }

    private async Task LoadWallpaperLibraryAsync()
    {
        if (_wallpaperLibrary is null || _closed) return;
        try
        {
            await _wallpaperLibrary.LoadAsync(_lifetime.Token);
            if (!_closed) RenderWallpapers();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (WallpaperLibraryException exception)
        {
            if (!_closed) ShowMessage("Wallpaper library unavailable", exception.Message, InfoBarSeverity.Warning);
        }
    }

    private void RenderWallpaperLibrary()
    {
        if (_wallpaperLibrary is null) return;
        var filter = WallpaperOrientationSelector.SelectedIndex switch
        {
            1 => WallpaperOrientationFilter.Landscape,
            2 => WallpaperOrientationFilter.Portrait,
            3 => WallpaperOrientationFilter.Square,
            _ => WallpaperOrientationFilter.All
        };
        var items = _wallpaperLibrary.Search(WallpaperSearch.Text, filter);
        if (_selectedWallpaperId is { } selected && items.All(item => item.Item.Id != selected))
            _selectedWallpaperId = null;
        WallpaperGallery.Items.Clear();
        foreach (var entry in items) WallpaperGallery.Items.Add(CreateWallpaperCard(entry));
        WallpaperEmptyText.Text = _wallpaperLibrary.Items.Count == 0
            ? "Import wallpaper files to build your local library."
            : "No imported wallpapers match this search.";
        WallpaperEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderWallpaperTargets();
        RenderSelectedWallpaper();
    }

    private Button CreateWallpaperCard(WallpaperLibraryEntry entry)
    {
        var selected = entry.Item.Id == _selectedWallpaperId;
        var content = new Grid { RowSpacing = 7, Margin = new Thickness(2) };
        content.RowDefinitions.Add(new() { Height = new GridLength(112) });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        FrameworkElement preview;
        if (entry.IsAvailable)
        {
            preview = new Image
            {
                Source = new BitmapImage(new Uri(entry.Item.Path)) { DecodePixelWidth = 180 },
                Stretch = Stretch.UniformToFill
            };
        }
        else
        {
            preview = new Grid
            {
                Background = ResourceBrush("DisplayCoreSurfaceSecondaryBrush"),
                Children =
                {
                    new StackPanel
                    {
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Spacing = 5,
                        Children =
                        {
                            new FontIcon { Glyph = "\uE783", FontSize = 24 },
                            new TextBlock { Text = "Unavailable", FontSize = 12 }
                        }
                    }
                }
            };
        }
        content.Children.Add(new Border { CornerRadius = new CornerRadius(6), Child = preview });
        var name = new TextBlock
        {
            Text = entry.Item.FileName,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreBodyStrongTextStyle"]
        };
        Grid.SetRow(name, 1);
        content.Children.Add(name);
        var details = new TextBlock
        {
            Text = $"{entry.Item.Width} × {entry.Item.Height} · {entry.Item.Orientation}",
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataTextStyle"]
        };
        Grid.SetRow(details, 2);
        content.Children.Add(details);
        var button = new Button
        {
            Tag = entry.Item.Id,
            Width = 180,
            Height = 180,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = ResourceBrush(selected ? "DisplayCoreAccentSoftBrush" : "DisplayCoreSurfaceBrush"),
            BorderBrush = ResourceBrush(selected ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Content = content
        };
        button.Click += WallpaperSelectedClicked;
        AutomationProperties.SetName(button, $"{entry.Item.FileName}, {entry.Item.Width} by {entry.Item.Height}, "
            + (entry.IsAvailable ? "available" : "unavailable") + (selected ? ", selected" : string.Empty));
        return button;
    }

    private void RenderWallpaperTargets()
    {
        var known = _topology.KnownDisplays
            .Select(display => (Identity: display.Identity, Name: display.Name,
                IsAvailable: _topology.Displays.Any(current => current.Identity == display.Identity)))
            .Concat(_topology.Displays.Where(display => display.Identity is not null
                    && _topology.KnownDisplays.All(knownDisplay => knownDisplay.Identity != display.Identity))
                .Select(display => (Identity: display.Identity!.Value, Name: display.Name, IsAvailable: true)))
            .OrderBy(display => display.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (_selectedWallpaperTarget is not { } selected
            || known.All(display => display.Identity != selected))
            _selectedWallpaperTarget = _topology.Displays.FirstOrDefault(display => display.IsPrimary)?.Identity
                ?? (known.FirstOrDefault(display => display.IsAvailable) is var first && first.Identity.Value != Guid.Empty
                    ? first.Identity : null);
        _updatingWallpaperUi = true;
        WallpaperTargetDisplay.Items.Clear();
        foreach (var display in known)
        {
            var item = new ComboBoxItem
            {
                Content = display.Name + (display.IsAvailable ? string.Empty : " — disconnected"),
                Tag = display.Identity
            };
            WallpaperTargetDisplay.Items.Add(item);
            if (display.Identity == _selectedWallpaperTarget) WallpaperTargetDisplay.SelectedItem = item;
        }
        _updatingWallpaperUi = false;
    }

    private void RenderSelectedWallpaper()
    {
        var entry = _selectedWallpaperId is { } id ? _wallpaperLibrary?.Find(id) : null;
        SelectedWallpaperName.Text = entry?.FileName ?? "Select an image";
        SelectedWallpaperDetails.Text = entry is null ? string.Empty
            : $"{entry.Width} × {entry.Height} · {entry.Orientation}";
        ApplyWallpaperButton.IsEnabled = !_applyingWallpaper && entry is not null
            && _wallpaperLibrary?.Items.SingleOrDefault(item => item.Item.Id == entry.Id)?.IsAvailable == true
            && _selectedWallpaperTarget is { } target && _lastSnapshot?.Displays.Any(display =>
                display.Identity?.Id == target && WallpaperReconciliationService.IsEligible(display)) == true;
    }

    private void WallpaperSelectedClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: Guid id }) return;
        _selectedWallpaperId = id;
        RenderWallpapers();
    }

    private void WallpaperSearchChanged(object sender, TextChangedEventArgs args) => RenderWallpaperLibrary();
    private void WallpaperOrientationChanged(object sender, SelectionChangedEventArgs args) => RenderWallpaperLibrary();

    private void WallpaperTargetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingWallpaperUi) return;
        _selectedWallpaperTarget = WallpaperTargetDisplay.SelectedItem is ComboBoxItem { Tag: DisplayIdentity id }
            ? id : null;
        RenderSelectedWallpaper();
    }

    private async void ImportWallpaperFilesClicked(object sender, RoutedEventArgs args)
    {
        if (_wallpaperLibrary is null) return;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (var extension in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" })
                picker.FileTypeFilter.Add(extension);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var selected = await picker.PickMultipleFilesAsync();
            if (selected.Count > 0) await ImportWallpapersAsync(selected.Select(file => file.Path));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        { if (!_closed) ShowMessage("Unable to import wallpapers", exception.Message, InfoBarSeverity.Error); }
    }

    private async void ImportWallpaperFolderClicked(object sender, RoutedEventArgs args)
    {
        if (_wallpaperLibrary is null) return;
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var selected = await picker.PickSingleFolderAsync();
            if (selected is null) return;
            var result = await _wallpaperLibrary.ImportFolderAsync(selected.Path, _lifetime.Token);
            ShowWallpaperImportResult(result);
            RenderWallpapers();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (WallpaperLibraryException exception)
        { if (!_closed) ShowMessage("Unable to import folder", exception.Message, InfoBarSeverity.Error); }
        catch (Exception exception)
        { if (!_closed) ShowMessage("Unable to import folder", exception.Message, InfoBarSeverity.Error); }
    }

    private async Task ImportWallpapersAsync(IEnumerable<string> paths)
    {
        if (_wallpaperLibrary is null) return;
        try
        {
            var result = await _wallpaperLibrary.ImportFilesAsync(paths, _lifetime.Token);
            ShowWallpaperImportResult(result);
            RenderWallpapers();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (WallpaperLibraryException exception)
        { if (!_closed) ShowMessage("Unable to import wallpapers", exception.Message, InfoBarSeverity.Error); }
    }

    private void ShowWallpaperImportResult(WallpaperImportResult result)
    {
        if (_closed) return;
        var skipped = result.AlreadyImported + result.Unsupported + result.Failed.Count;
        var message = skipped == 0 ? string.Empty
            : $"Skipped {skipped}: {result.AlreadyImported} already imported, {result.Unsupported} unsupported, "
              + $"{result.Failed.Count} unreadable.";
        ShowMessage(result.Added == 1 ? "1 wallpaper imported" : $"{result.Added} wallpapers imported",
            message, result.Added > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private async void ApplyWallpaperClicked(object sender, RoutedEventArgs args)
    {
        if (_wallpaperApply is null || _wallpaperLibrary is null || _lastSnapshot is null
            || _selectedWallpaperId is not { } imageId || _selectedWallpaperTarget is not { } target) return;
        var image = _wallpaperLibrary.Find(imageId);
        if (image is null) return;
        _applyingWallpaper = true;
        RenderSelectedWallpaper();
        try
        {
            var result = await _wallpaperApply.ApplyAsync(target, image, _lastSnapshot, _lifetime.Token);
            if (_closed) return;
            ShowMessage(result.Succeeded ? "Wallpaper applied" : "Unable to apply wallpaper", result.Message,
                result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
            if (result.Succeeded) await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        { if (!_closed) ShowMessage("Unable to apply wallpaper", exception.Message, InfoBarSeverity.Error); }
        finally
        {
            _applyingWallpaper = false;
            if (!_closed) RenderSelectedWallpaper();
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
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = PrimaryNavigation.ActualTheme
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
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataLabelStyle"]
        });
        group.Children.Add(new TextBlock
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = selectable
        });
        parent.Children.Add(new Border
        {
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreInfoSurfaceStyle"],
            Child = group
        });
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
            var selected = item.Preview.Profile.Id == _profilePresentation.SelectedProfileId;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var select = new Button
            {
                Tag = item.Preview.Profile.Id,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreQuietButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            var summary = new StackPanel { Spacing = 5 };
            summary.Children.Add(new TextBlock
            {
                Text = item.Preview.Profile.Name,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreBodyStrongTextStyle"]
            });
            var metadata = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            metadata.Children.Add(new TextBlock
            {
                Text = $"{item.Preview.EnabledCount} enabled display{(item.Preview.EnabledCount == 1 ? "" : "s")}",
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataTextStyle"],
                VerticalAlignment = VerticalAlignment.Center
            });
            var state = item.MatchesCurrent ? "Current · verified" : item.IsLastApplied ? "Last applied" : null;
            if (state is not null) metadata.Children.Add(CreateProfileStatusBadge(state, item.MatchesCurrent));
            summary.Children.Add(metadata);
            select.Content = summary;
            select.Click += ProfileSelectedClicked;
            AutomationProperties.SetName(select, $"{item.Preview.Profile.Name}, {item.Preview.EnabledCount} enabled displays"
                + (state is null ? string.Empty : $", {state}") + (selected ? ", selected" : string.Empty));
            var apply = new Button
            {
                Content = "Apply", Tag = item.Preview.Profile.Id, VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"]
            };
            apply.Click += ApplyProfileClicked;
            var delete = new Button
            {
                Content = "Delete", Tag = item.Preview.Profile.Id, VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDangerButtonStyle"]
            };
            delete.Click += DeleteProfileClicked;
            Grid.SetColumn(apply, 1);
            Grid.SetColumn(delete, 2);
            row.Children.Add(select);
            row.Children.Add(apply);
            row.Children.Add(delete);
            ProfileList.Children.Add(new Border
            {
                Background = ResourceBrush(selected ? "DisplayCoreAccentSoftBrush" : "DisplayCoreSurfaceBrush"),
                BorderBrush = ResourceBrush(selected ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
                BorderThickness = new Thickness(selected ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(selected ? 9 : 10, 7, 10, 7),
                Child = row
            });
        }
        RenderProfilePreview();
    }

    private static Border CreateProfileStatusBadge(string text, bool current) => new()
    {
        Background = ResourceBrush(current ? "DisplayCoreAccentSoftBrush" : "DisplayCoreSurfaceSecondaryBrush"),
        BorderBrush = ResourceBrush(current ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(6, 1, 6, 1),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = ResourceBrush(current ? "DisplayCoreAccentBrush" : "DisplayCoreTextSecondaryBrush")
        }
    };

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
        foreach (var button in ProfileList.Children.OfType<Border>()
                     .Select(surface => surface.Child).OfType<Grid>()
                     .SelectMany(row => row.Children.OfType<Button>()))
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

    private async void AppearanceSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingAppearance || _appearanceSettings is null) return;
        var requested = AppearancePresentation.FromIndex(AppearanceSelector.SelectedIndex);
        await ApplyAppearanceWithTransitionAsync(requested);
        try { await _appearanceSettings.SetAsync(requested, _lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (AppearanceSettingsException exception)
        {
            _updatingAppearance = true;
            AppearanceSelector.SelectedIndex = AppearancePresentation.ToIndex(_appearanceSettings.Current);
            _updatingAppearance = false;
            await ApplyAppearanceWithTransitionAsync(_appearanceSettings.Current);
            ShowMessage("Unable to save appearance", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async Task ApplyAppearanceWithTransitionAsync(AppearancePreference preference)
    {
        if (_closed || !new UISettings().AnimationsEnabled)
        {
            ApplyAppearance(preference);
            return;
        }

        await AnimateShellOpacityAsync(0.88, 60);
        ApplyAppearance(preference);
        await AnimateShellOpacityAsync(1, 120);
    }

    private Task AnimateShellOpacityAsync(double opacity, int milliseconds)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var animation = new DoubleAnimation
        {
            To = opacity,
            Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
            EnableDependentAnimation = true
        };
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        Storyboard.SetTarget(animation, PrimaryNavigation);
        Storyboard.SetTargetProperty(animation, "Opacity");
        storyboard.Completed += (_, _) => completion.TrySetResult();
        storyboard.Begin();
        return completion.Task;
    }

    private void ApplyAppearance(AppearancePreference preference)
    {
        PrimaryNavigation.RequestedTheme = preference switch
        {
            AppearancePreference.Light => ElementTheme.Light,
            AppearancePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        UpdateTitleBar();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateTitleBar();
        TopologySurface.RefreshTheme();
        ProfilePreviewSurface.RefreshTheme();
        if (_profilePresentation is not null) RenderProfiles();
        if (_topology.Displays.Count > 0)
        {
            RenderKnownDisplays();
            RenderWallpapers();
        }
    }

    private void UpdateTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var dark = PrimaryNavigation.ActualTheme == ElementTheme.Dark;
        var background = dark ? Color.FromArgb(255, 30, 29, 35) : Color.FromArgb(255, 246, 244, 240);
        var foreground = dark ? Color.FromArgb(255, 242, 240, 246) : Color.FromArgb(255, 37, 35, 40);
        var hover = dark ? Color.FromArgb(255, 52, 49, 61) : Color.FromArgb(255, 230, 226, 235);
        AppWindow.TitleBar.BackgroundColor = background;
        AppWindow.TitleBar.ForegroundColor = foreground;
        AppWindow.TitleBar.InactiveBackgroundColor = background;
        AppWindow.TitleBar.InactiveForegroundColor = dark
            ? Color.FromArgb(255, 174, 170, 182)
            : Color.FromArgb(255, 105, 100, 111);
        AppWindow.TitleBar.ButtonBackgroundColor = background;
        AppWindow.TitleBar.ButtonForegroundColor = foreground;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = hover;
        AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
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
