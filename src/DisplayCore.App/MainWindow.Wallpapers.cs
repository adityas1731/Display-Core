using DisplayCore.Application.Wallpapers;
using DisplayCore.Application.Presentation;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
using DisplayCore.Platform.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using DisplayCore.App.Controls;
using Windows.Storage.Pickers;

namespace DisplayCore.App;

public sealed partial class MainWindow
{
    private bool _wallpaperPanelOpen;
    private double _wallpaperTileWidth = 210;
    private readonly WallpaperInteractionState _wallpaperInteraction = new();
    private bool _removingWallpapers;
    private double _wallpaperLayoutWidth = double.NaN;
    private readonly Dictionary<Guid, (WallpaperLibraryEntry Entry, FrameworkElement Card)> _wallpaperCards = [];

    private async void CloseWallpaperPanelClicked(object sender, RoutedEventArgs args)
    {
        _wallpaperInteraction.ClearApply();
        UpdateWallpaperCardSelection();
        await SetWallpaperPanelAsync(false);
    }

    private async Task SetWallpaperPanelAsync(bool open, bool animate = true)
    {
        _wallpaperPanelOpen = open;
        var version = _drawerVersions.GetValueOrDefault(WallpaperAssignmentPanel) + 1;
        _drawerVersions[WallpaperAssignmentPanel] = version;
        var available = Math.Max(1, WallpaperBody.ActualWidth);
        var overlay = ContextPanelPresentation.WallpaperUsesOverlay(available);
        var target = ContextPanelPresentation.WallpaperWidth(available);
        WallpaperAssignmentPanel.Margin = new Thickness(14, ContextPanelPresentation.TopInset, 0,
            ContextPanelPresentation.BottomInset(WallpaperBody.ActualHeight));
        WallpaperAssignmentPanel.Visibility = Visibility.Visible;
        var startWidth = WallpaperAssignmentColumn.Width.IsAbsolute ? WallpaperAssignmentColumn.Width.Value : 0;
        var endWidth = open && !overlay ? target : 0;
        var transform = WallpaperAssignmentPanel.RenderTransform as TranslateTransform ?? new TranslateTransform();
        WallpaperAssignmentPanel.RenderTransform = transform;
        var useMotion = animate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        var duration = open ? MotionPresentation.EnterDuration : MotionPresentation.ExitDuration;
        if (useMotion && open)
        {
            // Pre-measure the cold panel invisibly at its real width without moving the gallery.
            // Measuring it in the zero-width split column leaves image/layout realization inside
            // the timed transition and makes the first opening jump toward its final state.
            WallpaperAssignmentColumn.Width = new GridLength(startWidth);
            WallpaperAssignmentPanel.HorizontalAlignment = HorizontalAlignment.Right;
            WallpaperAssignmentPanel.Width = target;
            Grid.SetColumn(WallpaperAssignmentPanel, 0);
            Grid.SetColumnSpan(WallpaperAssignmentPanel, 2);
            WallpaperAssignmentPanel.Opacity = 0;
            transform.X = 28;
            await UiMotion.NextFrameAsync();
            if (_closed || _drawerVersions[WallpaperAssignmentPanel] != version) return;
        }
        WallpaperAssignmentPanel.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        WallpaperAssignmentPanel.Width = overlay ? target : double.NaN;
        Grid.SetColumn(WallpaperAssignmentPanel, overlay ? 0 : 1);
        Grid.SetColumnSpan(WallpaperAssignmentPanel, overlay ? 2 : 1);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_closed || _drawerVersions[WallpaperAssignmentPanel] != version) return;
            var progress = useMotion ? Math.Min(1, timer.Elapsed.TotalMilliseconds / duration.TotalMilliseconds) : 1;
            var eased = MotionPresentation.EaseInOut(progress);
            WallpaperAssignmentColumn.Width = new GridLength(startWidth + (endWidth - startWidth) * eased);
            WallpaperAssignmentPanel.Opacity = open ? eased : 1 - eased;
            transform.X = open ? (1 - eased) * 28 : eased * 28;
            if (progress >= 1) break;
            await UiMotion.NextFrameAsync();
        } while (true);
        WallpaperAssignmentPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        WallpaperAssignmentPanel.Opacity = 1;
        transform.X = 0;
        if (!open) WallpaperAssignmentPanel.Width = double.NaN;
        UpdateWallpaperGalleryLayout(WallpaperGalleryAvailableWidth());
    }
    private void RenderWallpapers()
    {
        RenderWallpaperLibrary();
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
        catch (WallpaperLibraryException)
        {
            if (!_closed) ShowMessage("Wallpaper library unavailable",
                "Your saved wallpaper library couldn't be loaded right now.", InfoBarSeverity.Warning);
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
        var libraryIds = _wallpaperLibrary.Items.Select(item => item.Item.Id).ToHashSet();
        foreach (var removed in _wallpaperInteraction.Removal.Selected.Where(id => !libraryIds.Contains(id)).ToArray())
            _wallpaperInteraction.Removal.Toggle(removed);
        if (_wallpaperInteraction.ApplySelection is { } selected && !libraryIds.Contains(selected))
        {
            _wallpaperInteraction.ClearApply();
            if (_wallpaperPanelOpen) _ = SetWallpaperPanelAsync(false);
        }
        var cards = new List<object>();
        foreach (var entry in items)
        {
            if (!_wallpaperCards.TryGetValue(entry.Item.Id, out var cached) || cached.Entry != entry)
            {
                cached = (entry, CreateWallpaperCard(entry));
                _wallpaperCards[entry.Item.Id] = cached;
            }
            if (cached.Card is Grid card && card.Children[0] is Button { Content: Grid content }
                && content.Children[0] is Border { Child: Image image } && entry.IsAvailable
                && WallpaperImageSourceCache.Get(entry.Item.Path, 512) is { } source
                && !ReferenceEquals(image.Source, source))
                image.Source = source;
            cards.Add(cached.Card);
        }
        RetainedCollection.Synchronize(WallpaperGallery.Items, cards);
        foreach (var stale in _wallpaperCards.Keys.Where(id => !libraryIds.Contains(id)).ToArray())
            _wallpaperCards.Remove(stale);
        UpdateWallpaperCardSelection();
        WallpaperEmptyText.Text = _wallpaperLibrary.Items.Count == 0
            ? "Import wallpaper files to build your local library."
            : "No imported wallpapers match this search.";
        WallpaperEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateWallpaperRemovalPresentation();
        RenderWallpaperTargets();
        RenderSelectedWallpaper();
        ScheduleWallpaperGalleryLayout();
    }

    private FrameworkElement CreateWallpaperCard(WallpaperLibraryEntry entry)
    {
        var selectedForRemoval = _wallpaperInteraction.Removal.Selected.Contains(entry.Item.Id);
        // The card button owns the entire tile hit target. Its visual children are display-only,
        // while the selector remains a separate sibling layered in the top-right corner.
        var content = new Grid
        {
            RowSpacing = 7,
            Margin = new Thickness(2),
            IsHitTestVisible = false
        };
        var cardWidth = WallpaperGalleryLayout.CardWidth(_wallpaperTileWidth);
        var previewHeight = WallpaperGalleryLayout.PreviewHeight(_wallpaperTileWidth);
        content.RowDefinitions.Add(new() { Height = new GridLength(previewHeight) });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        FrameworkElement preview;
        if (entry.IsAvailable)
        {
            preview = new Image
            {
                Source = WallpaperImageSourceCache.Get(entry.Item.Path, 512),
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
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
                            AppIcon("DisplayCoreUnavailableIconSource", 24),
                            new TextBlock { Text = "Unavailable", FontSize = 12 }
                        }
                    }
                }
            };
        }
        content.Children.Add(new Border
        {
            Tag = "WallpaperPreviewSurface",
            CornerRadius = new CornerRadius(6),
            Background = ResourceBrush("DisplayCoreDisplaySurfaceBrush"),
            Child = preview
        });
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
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
                entry.Item.Id == _wallpaperInteraction.ApplySelection
                    ? "DisplayCoreWallpaperTileSelectedButtonStyle"
                    : "DisplayCoreWallpaperTileButtonStyle"],
            Content = content
        };
        content.Padding = new Thickness(8);
        button.Click += WallpaperSelectedClicked;
        ToolTipService.SetToolTip(button, "Choose this wallpaper for the selected displays");
        AutomationProperties.SetName(button, $"{entry.Item.FileName}, {entry.Item.Width} by {entry.Item.Height}, "
            + (entry.IsAvailable ? "available" : "unavailable"));
        var selector = new Button
        {
            Tag = entry.Item.Id,
            Width = WallpaperSelectionPresentation.SelectorSize,
            Height = WallpaperSelectionPresentation.SelectorSize,
            MinWidth = WallpaperSelectionPresentation.SelectorSize,
            MinHeight = WallpaperSelectionPresentation.SelectorSize,
            CornerRadius = new CornerRadius(WallpaperSelectionPresentation.SelectorCornerRadius),
            Padding = new Thickness(0),
            Margin = new Thickness(0, WallpaperSelectionPresentation.SelectorInset,
                WallpaperSelectionPresentation.SelectorInset, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[selectedForRemoval
                ? "DisplayCoreWallpaperSelectionCheckedButtonStyle"
                : "DisplayCoreWallpaperSelectionButtonStyle"],
            Content = selectedForRemoval ? AppIcon("DisplayCoreCheckIconSource", 10) : null
        };
        selector.Click += WallpaperSelectionClicked;
        AutomationProperties.SetName(selector, selectedForRemoval
            ? $"Deselect {entry.Item.FileName}" : $"Select {entry.Item.FileName} for removal");
        ToolTipService.SetToolTip(selector, selectedForRemoval
            ? "Deselect this wallpaper for removal" : "Select this wallpaper for removal");
        return new Grid
        {
            Tag = entry.Item.Id,
            Width = cardWidth,
            Height = WallpaperGalleryLayout.CardHeight(_wallpaperTileWidth),
            Margin = new Thickness(0, 0, WallpaperGalleryLayout.ItemSpacing,
                WallpaperGalleryLayout.ItemSpacing),
            Children = { button, selector }
        };
    }

    private void RenderWallpaperTargets()
    {
        var connected = _topology.Displays
            .Where(display => display.Identity is not null && display.IsActive)
            .OrderByDescending(display => display.IsPrimary)
            .ThenBy(display => display.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _wallpaperInteraction.RetainApplyTargets(
            connected.Select(display => display.Identity!.Value));
        _updatingWallpaperUi = true;
        WallpaperTargetList.Children.Clear();
        foreach (var display in connected)
        {
            var identity = display.Identity!.Value;
            var target = new CheckBox
            {
                Content = display.Name + (display.IsPrimary ? " (Primary)" : string.Empty),
                Tag = identity,
                IsChecked = _wallpaperInteraction.ApplyTargets.Contains(identity)
            };
            target.Checked += WallpaperTargetChanged;
            target.Unchecked += WallpaperTargetChanged;
            WallpaperTargetList.Children.Add(target);
        }
        _updatingWallpaperUi = false;
    }

    private void RenderSelectedWallpaper()
    {
        var entry = _wallpaperInteraction.ApplySelection is { } id ? _wallpaperLibrary?.Find(id) : null;
        var available = entry is not null
            && _wallpaperLibrary?.Items.SingleOrDefault(item => item.Item.Id == entry.Id)?.IsAvailable == true;
        var source = available ? WallpaperImageSourceCache.Get(entry!.Path, 512) : null;
        if (!ReferenceEquals(SelectedWallpaperPreview.Source, source))
            SelectedWallpaperPreview.Source = source;
        SelectedWallpaperName.Text = entry?.FileName ?? string.Empty;
        var fileSize = available ? TryGetWallpaperFileSize(entry!.Path) : null;
        SelectedWallpaperDetails.Text = entry is null ? string.Empty
            : $"{entry.Width} × {entry.Height} · {entry.Orientation} · {FormatWallpaperFileSize(fileSize)}";
        WallpaperInfoResolution.Text = entry is null ? "—" : $"{entry.Width} × {entry.Height}";
        WallpaperInfoOrientation.Text = entry?.Orientation.ToString() ?? "—";
        WallpaperInfoFileSize.Text = FormatWallpaperFileSize(fileSize);
        WallpaperInfoImported.Text = entry?.ImportedAt.ToLocalTime().ToString("g") ?? "—";
        ApplyWallpaperButton.IsEnabled = !_applyingWallpaper && entry is not null
            && available && _wallpaperInteraction.ApplyTargets.Count > 0
            && _wallpaperInteraction.ApplyTargets.All(target => _lastSnapshot?.Displays.Any(display =>
                display.Identity?.Id == target && WallpaperReconciliationService.IsEligible(display)) == true);
    }

    private async void WallpaperSelectedClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: Guid id }) return;
        _wallpaperInteraction.SelectForApply(id);
        RenderWallpaperTargets();
        UpdateWallpaperCardSelection();
        UpdateWallpaperRemovalPresentation();
        RenderSelectedWallpaper();
        if (!_wallpaperPanelOpen)
        {
            // Do not nest the cold panel entrance inside the page entrance. The first selection
            // also expands the removal toolbar, so give that layout one frame to settle before
            // preparing and animating the panel.
            await _pageTransitionTask;
            if (_closed || _currentPage != "Wallpapers" || _wallpaperInteraction.ApplySelection != id) return;
            if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                await UiMotion.NextFrameAsync();
            if (!_closed && !_wallpaperPanelOpen) await SetWallpaperPanelAsync(true);
        }
    }

    private void WallpaperSelectionClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: Guid id }) return;
        if (!_wallpaperInteraction.Removal.IsActive) _wallpaperInteraction.Removal.Begin();
        _wallpaperInteraction.Removal.Toggle(id);
        UpdateWallpaperRemovalPresentation();
    }

    private void CancelWallpaperSelectionClicked(object sender, RoutedEventArgs args)
    {
        _wallpaperInteraction.Removal.Cancel();
        UpdateWallpaperRemovalPresentation();
    }

    private void SelectAllWallpapersClicked(object sender, RoutedEventArgs args)
    {
        var visibleIds = WallpaperGallery.Items.OfType<Grid>()
            .Select(card => card.Tag)
            .OfType<Guid>()
            .ToArray();
        if (visibleIds.Length == 0) return;

        _wallpaperInteraction.Removal.Select(visibleIds);

        UpdateWallpaperRemovalPresentation();
    }

    private void UpdateWallpaperCardSelection()
    {
        foreach (var card in WallpaperGallery.Items.OfType<Grid>())
        {
            if (card.Children.FirstOrDefault() is not Button body || card.Tag is not Guid id) continue;
            body.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
                id == _wallpaperInteraction.ApplySelection
                    ? "DisplayCoreWallpaperTileSelectedButtonStyle"
                    : "DisplayCoreWallpaperTileButtonStyle"];
        }
    }

    private void RefreshWallpaperThemes()
    {
        foreach (var card in WallpaperGallery.Items.OfType<Grid>())
        {
            if (card.Children.FirstOrDefault() is not Button { Content: Grid content } body)
                continue;
            body.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
                card.Tag is Guid id && id == _wallpaperInteraction.ApplySelection
                    ? "DisplayCoreWallpaperTileSelectedButtonStyle"
                    : "DisplayCoreWallpaperTileButtonStyle"];
            if (content.Children.FirstOrDefault() is Border { Tag: "WallpaperPreviewSurface" } preview)
            {
                preview.Background = ResourceBrush("DisplayCoreDisplaySurfaceBrush");
                if (preview.Child is Grid unavailable)
                    unavailable.Background = ResourceBrush("DisplayCoreSurfaceSecondaryBrush");
            }
        }
        UpdateWallpaperRemovalPresentation();
    }

    private void UpdateWallpaperRemovalPresentation()
    {
        var count = _wallpaperInteraction.Removal.Selected.Count;
        var visibleIds = WallpaperGallery.Items.OfType<Grid>()
            .Select(card => card.Tag)
            .OfType<Guid>()
            .ToArray();
        var hasVisibleWallpapers = visibleIds.Length > 0;
        var allVisibleSelected = hasVisibleWallpapers
            && visibleIds.All(_wallpaperInteraction.Removal.Selected.Contains);
        WallpaperRemovalToolbar.Visibility = hasVisibleWallpapers ? Visibility.Visible : Visibility.Collapsed;
        SelectAllWallpapersButton.Content = "Select all";
        SelectAllWallpapersButton.IsEnabled = !allVisibleSelected;
        DeleteSelectedWallpapersButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WallpaperSelectionCount.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CancelWallpaperSelectionButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WallpaperSelectionCount.Text = count == 1 ? "1 selected" : $"{count} selected";
        DeleteSelectedWallpapersButton.IsEnabled = !_removingWallpapers && count > 0;
        foreach (var card in WallpaperGallery.Items.OfType<Grid>())
        {
            if (card.Children.Count < 2 || card.Children[1] is not Button selector
                || card.Tag is not Guid id) continue;
            var selected = _wallpaperInteraction.Removal.Selected.Contains(id);
            selector.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[selected
                ? "DisplayCoreWallpaperSelectionCheckedButtonStyle"
                : "DisplayCoreWallpaperSelectionButtonStyle"];
            selector.Content = selected ? AppIcon("DisplayCoreCheckIconSource", 11) : null;
            AutomationProperties.SetName(selector, selected
                ? "Deselect wallpaper" : "Select wallpaper for removal");
            ToolTipService.SetToolTip(selector, selected
                ? "Deselect this wallpaper for removal" : "Select this wallpaper for removal");
        }
    }

    private async void DeleteSelectedWallpapersClicked(object sender, RoutedEventArgs args)
    {
        if (_wallpaperLibrary is null || _removingWallpapers) return;
        var ids = _wallpaperInteraction.Removal.Selected.ToArray();
        if (ids.Length == 0) return;
        var title = ids.Length == 1 ? "Remove wallpaper?" : $"Remove {ids.Length} wallpapers?";
        if (!await ConfirmWallpaperRemovalAsync(title, ids.Length)) return;
        var removedItems = ids.Select(_wallpaperLibrary.Find).Where(item => item is not null).ToArray();
        _removingWallpapers = true;
        RenderWallpaperLibrary();
        try
        {
            await AnimateWallpaperRemovalAsync(ids);
            await _wallpaperLibrary.RemoveAsync(ids, _lifetime.Token);
            foreach (var item in removedItems) WallpaperImageSourceCache.Invalidate(item!.Path);
            if (_wallpaperInteraction.ApplySelection is { } selected && ids.Contains(selected))
            {
                _wallpaperInteraction.ClearApply();
                await SetWallpaperPanelAsync(false);
            }
            _wallpaperInteraction.Removal.Cancel();
            RenderWallpapers();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (WallpaperLibraryException)
        {
            if (!_closed) ShowMessage("Couldn't remove wallpapers",
                "DisplayCore couldn't update the wallpaper library.", InfoBarSeverity.Error);
        }
        finally
        {
            _removingWallpapers = false;
            // A failed removal leaves the original cards in the library. Restore the retained
            // visuals rather than relying on a full gallery reconstruction to undo the animation.
            foreach (var id in ids)
                if (_wallpaperCards.TryGetValue(id, out var retained))
                {
                    retained.Card.Opacity = 1;
                    if (retained.Card.RenderTransform is ScaleTransform scale)
                        scale.ScaleX = scale.ScaleY = 1;
                }
            if (!_closed) RenderWallpaperLibrary();
        }
    }

    private async Task<bool> ConfirmWallpaperRemovalAsync(string title, int count)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = ShellContent.XamlRoot,
            RequestedTheme = PrimaryNavigation.ActualTheme,
            Title = title,
            Content = count == 1
                ? "This removes it from DisplayCore. The original file will stay on your PC."
                : "This removes them from DisplayCore. The original files will stay on your PC.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDangerButtonStyle"]
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task AnimateWallpaperRemovalAsync(IReadOnlyCollection<Guid> ids)
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var cards = WallpaperGallery.Items.OfType<FrameworkElement>()
            .Where(card => card.Tag is Guid id && ids.Contains(id)).ToArray();
        if (cards.Length == 0) return;
        foreach (var card in cards)
        {
            card.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
            card.RenderTransform = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            var progress = Math.Min(1, timer.Elapsed.TotalMilliseconds / 190);
            var eased = progress * progress;
            foreach (var card in cards)
            {
                card.Opacity = 1 - eased;
                if (card.RenderTransform is ScaleTransform scale)
                    scale.ScaleX = scale.ScaleY = 1 - .04 * eased;
            }
            if (progress >= 1) break;
            await UiMotion.NextFrameAsync();
        } while (!_closed);
    }

    private void WallpaperSearchChanged(object sender, TextChangedEventArgs args) => RenderWallpaperLibrary();
    private void WallpaperOrientationChanged(object sender, SelectionChangedEventArgs args) => RenderWallpaperLibrary();

    private void WallpaperTargetChanged(object sender, RoutedEventArgs args)
    {
        if (_updatingWallpaperUi || sender is not CheckBox { Tag: DisplayIdentity id } target) return;
        _wallpaperInteraction.SetApplyTarget(id, target.IsChecked == true);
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
        catch (Exception)
        { if (!_closed) ShowMessage("Couldn't import wallpapers", "The selected images couldn't be added.", InfoBarSeverity.Error); }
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
        catch (WallpaperLibraryException)
        { if (!_closed) ShowMessage("Couldn't import that folder", "No wallpaper files were added.", InfoBarSeverity.Error); }
        catch (Exception)
        { if (!_closed) ShowMessage("Couldn't import that folder", "No wallpaper files were added.", InfoBarSeverity.Error); }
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
        catch (WallpaperLibraryException)
        { if (!_closed) ShowMessage("Couldn't import wallpapers", "The selected images couldn't be added.", InfoBarSeverity.Error); }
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
        if (!EnsureBackgroundActivity()) return;
        if (_wallpaperApply is null || _wallpaperLibrary is null || _lastSnapshot is null
            || _wallpaperInteraction.ApplySelection is not { } imageId
            || _wallpaperInteraction.ApplyTargets.Count == 0) return;
        var image = _wallpaperLibrary.Find(imageId);
        if (image is null) return;
        _applyingWallpaper = true;
        RenderSelectedWallpaper();
        try
        {
            var targets = _wallpaperInteraction.ApplyTargets.ToArray();
            var result = await _wallpaperApply.ApplyManyAsync(targets, image, _lastSnapshot, _lifetime.Token);
            if (_closed) return;
            var failed = result.Results.Where(item => !item.Succeeded).ToArray();
            var message = result.Succeeded
                ? result.Results.Count == 1 ? result.Results[0].Message
                    : $"Wallpaper applied to {result.SucceededCount} displays."
                : result.SucceededCount > 0
                    ? $"Wallpaper applied to {result.SucceededCount} display{(result.SucceededCount == 1 ? "" : "s")}, but {failed.Length} could not be updated. {failed[0].Message}"
                    : failed.FirstOrDefault()?.Message ?? "Windows couldn't complete that change.";
            ShowMessage(result.Succeeded ? "Wallpaper applied"
                    : result.SucceededCount > 0 ? "Wallpaper partly applied" : "Couldn't apply wallpaper",
                message, result.Succeeded ? InfoBarSeverity.Success
                    : result.SucceededCount > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
            _wallpaperInteraction.CompleteApply(result.Results);
            RenderWallpaperTargets();
            if (result.SucceededCount > 0) await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        { if (!_closed) ShowMessage("Couldn't apply wallpaper", "Windows couldn't complete that change.", InfoBarSeverity.Error); }
        finally
        {
            _applyingWallpaper = false;
            if (!_closed) RenderSelectedWallpaper();
        }
    }

    private async void WallpaperWindowsSettingsClicked(object sender, RoutedEventArgs args) =>
        await ShellActionAsync(WindowsShell.OpenWallpaperSettingsAsync);

    private async void WallpaperWarningActionClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not HyperlinkButton { Tag: string action }) return;
        if (action == "settings")
        {
            await ShellActionAsync(WindowsShell.OpenWallpaperSettingsAsync);
            return;
        }
        if (action != "restore") return;
        if (!EnsureBackgroundActivity() || _wallpaperApply is null || _applyingWallpaper) return;
        _applyingWallpaper = true;
        WallpaperWarningActionLink.IsEnabled = false;
        try
        {
            var result = await _wallpaperApply.RestoreSavedAsync(_lifetime.Token);
            if (_closed) return;
            var failed = result.Results.Where(item => !item.Succeeded).ToArray();
            var title = result.Results.Count == 0 ? "No saved wallpapers to restore"
                : result.Succeeded ? "Saved wallpapers restored"
                : result.SucceededCount > 0 ? "Wallpapers partly restored" : "Couldn't restore wallpapers";
            var message = result.Results.Count == 0
                ? "No connected display has a saved wallpaper assignment."
                : result.Succeeded
                    ? $"Restored {result.SucceededCount} saved wallpaper{(result.SucceededCount == 1 ? "" : "s")}."
                    : result.SucceededCount > 0
                        ? $"Restored {result.SucceededCount}; {failed.Length} could not be restored. {failed[0].Message}"
                        : failed.FirstOrDefault()?.Message ?? "Windows couldn't complete that change.";
            ShowMessage(title, message, result.Succeeded ? InfoBarSeverity.Success
                : result.SucceededCount > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
            if (result.SucceededCount > 0) await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_closed) ShowMessage("Couldn't restore wallpapers",
                "Windows couldn't complete that change.", InfoBarSeverity.Error);
        }
        finally
        {
            _applyingWallpaper = false;
            if (!_closed) WallpaperWarningActionLink.IsEnabled = true;
        }
    }

    private static long? TryGetWallpaperFileSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : null; }
        catch (Exception) { return null; }
    }

    private static string FormatWallpaperFileSize(long? bytes)
    {
        if (bytes is null || bytes < 0) return "Unavailable";
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KB";
        return $"{bytes / (1024d * 1024d):0.#} MB";
    }


    private void WallpaperBodySizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_wallpaperPanelOpen) _ = SetWallpaperPanelAsync(true, animate: false);
        else UpdateWallpaperGalleryLayout(WallpaperGalleryHost.ActualWidth);
    }

    private void WallpaperGalleryLoaded(object sender, RoutedEventArgs args) =>
        ScheduleWallpaperGalleryLayout();

    private void WallpaperGalleryLayoutUpdated(object? sender, object args)
    {
        var width = WallpaperGalleryAvailableWidth();
        if (width <= 0 || Math.Abs(width - _wallpaperLayoutWidth) < .5) return;
        UpdateWallpaperGalleryLayout(width);
    }

    private void WallpaperGallerySizeChanged(object sender, SizeChangedEventArgs args) =>
        UpdateWallpaperGalleryLayout(args.NewSize.Width);

    private void ScheduleWallpaperGalleryLayout()
    {
        DispatcherQueue.TryEnqueue(() =>
            UpdateWallpaperGalleryLayout(WallpaperGalleryAvailableWidth()));
    }

    private double WallpaperGalleryAvailableWidth() => WallpaperGalleryHost.ActualWidth > 0
        ? WallpaperGalleryHost.ActualWidth
        : WallpaperGallery.ActualWidth;

    private void UpdateWallpaperGalleryLayout(double availableWidth)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0) return;
        var layout = WallpaperGalleryLayout.Measure(availableWidth);
        _wallpaperLayoutWidth = availableWidth;
        _wallpaperTileWidth = layout.ItemWidth;
        if (WallpaperGallery.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            panel.ItemWidth = layout.ItemWidth;
            panel.ItemHeight = WallpaperGalleryLayout.ItemHeight(layout.ItemWidth);
            panel.MaximumRowsOrColumns = layout.Columns;
        }
        foreach (var item in WallpaperGallery.Items.OfType<Grid>())
        {
            item.Width = WallpaperGalleryLayout.CardWidth(layout.ItemWidth);
            item.Height = WallpaperGalleryLayout.CardHeight(layout.ItemWidth);
            if (item.Children.FirstOrDefault() is Button { Content: Grid content }
                && content.RowDefinitions.Count > 0)
                content.RowDefinitions[0].Height = new GridLength(
                    WallpaperGalleryLayout.PreviewHeight(layout.ItemWidth));
        }
    }
}
