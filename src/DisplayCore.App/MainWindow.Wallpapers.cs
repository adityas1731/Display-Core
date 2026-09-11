using DisplayCore.Application.Wallpapers;
using DisplayCore.Application.Presentation;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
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
    private readonly WallpaperLibrarySelection _wallpaperLibrarySelection = new();
    private bool _removingWallpapers;

    private async void ChangeWallpaperPanelClicked(object sender, RoutedEventArgs args) =>
        await SetWallpaperPanelAsync(true);

    private async void CloseWallpaperPanelClicked(object sender, RoutedEventArgs args) =>
        await SetWallpaperPanelAsync(false);

    private async Task SetWallpaperPanelAsync(bool open, bool animate = true)
    {
        _wallpaperPanelOpen = open;
        var version = _drawerVersions.GetValueOrDefault(WallpaperAssignmentPanel) + 1;
        _drawerVersions[WallpaperAssignmentPanel] = version;
        var available = Math.Max(1, WallpaperBody.ActualWidth);
        var overlay = ContextPanelPresentation.WallpaperUsesOverlay(available);
        var target = ContextPanelPresentation.WallpaperWidth(available);
        WallpaperAssignmentPanel.Visibility = Visibility.Visible;
        WallpaperAssignmentPanel.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        WallpaperAssignmentPanel.Width = overlay ? target : double.NaN;
        Grid.SetColumn(WallpaperAssignmentPanel, overlay ? 0 : 1);
        Grid.SetColumnSpan(WallpaperAssignmentPanel, overlay ? 2 : 1);
        var startWidth = WallpaperAssignmentColumn.Width.IsAbsolute ? WallpaperAssignmentColumn.Width.Value : 0;
        var endWidth = open && !overlay ? target : 0;
        var transform = WallpaperAssignmentPanel.RenderTransform as TranslateTransform ?? new TranslateTransform();
        WallpaperAssignmentPanel.RenderTransform = transform;
        var useMotion = animate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_closed || _drawerVersions[WallpaperAssignmentPanel] != version) return;
            var progress = useMotion ? Math.Min(1, timer.Elapsed.TotalMilliseconds / 220) : 1;
            var eased = 1 - Math.Pow(1 - progress, 3);
            WallpaperAssignmentColumn.Width = new GridLength(startWidth + (endWidth - startWidth) * eased);
            WallpaperAssignmentPanel.Opacity = open ? eased : 1 - eased;
            transform.X = open ? (1 - eased) * 28 : eased * 28;
            if (progress >= 1) break;
            await Task.Delay(16);
        } while (true);
        WallpaperAssignmentPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        WallpaperAssignmentPanel.Opacity = 1;
        transform.X = 0;
        if (!open) WallpaperAssignmentPanel.Width = double.NaN;
        UpdateWallpaperGalleryLayout(WallpaperGallery.ActualWidth);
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
        var libraryIds = _wallpaperLibrary.Items.Select(item => item.Item.Id).ToHashSet();
        foreach (var removed in _wallpaperLibrarySelection.Selected.Where(id => !libraryIds.Contains(id)).ToArray())
            _wallpaperLibrarySelection.Toggle(removed);
        if (_selectedWallpaperId is { } selected && items.All(item => item.Item.Id != selected))
            _selectedWallpaperId = null;
        WallpaperGallery.Items.Clear();
        foreach (var entry in items) WallpaperGallery.Items.Add(CreateWallpaperCard(entry));
        WallpaperEmptyText.Text = _wallpaperLibrary.Items.Count == 0
            ? "Import wallpaper files to build your local library."
            : "No imported wallpapers match this search.";
        WallpaperEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WallpaperDefaultToolbar.Visibility = _wallpaperLibrarySelection.IsActive
            ? Visibility.Collapsed : Visibility.Visible;
        WallpaperSelectionToolbar.Visibility = _wallpaperLibrarySelection.IsActive
            ? Visibility.Visible : Visibility.Collapsed;
        SelectWallpapersButton.IsEnabled = libraryIds.Count > 0;
        var selectionCount = _wallpaperLibrarySelection.Selected.Count;
        WallpaperSelectionCount.Text = $"{selectionCount} selected";
        DeleteSelectedWallpapersButton.IsEnabled = selectionCount > 0 && !_removingWallpapers;
        RenderWallpaperTargets();
        RenderSelectedWallpaper();
    }

    private Button CreateWallpaperCard(WallpaperLibraryEntry entry)
    {
        var selectedForApply = entry.Item.Id == _selectedWallpaperId;
        var selectedForRemoval = _wallpaperLibrarySelection.Selected.Contains(entry.Item.Id);
        var selected = _wallpaperLibrarySelection.IsActive ? selectedForRemoval : selectedForApply;
        var content = new Grid { RowSpacing = 7, Margin = new Thickness(2) };
        content.RowDefinitions.Add(new() { Height = new GridLength(112) });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        FrameworkElement preview;
        if (entry.IsAvailable)
        {
            preview = new Image
            {
                Source = WallpaperImageSourceCache.Get(entry.Item.Path, 180),
                Stretch = Stretch.Uniform,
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
                            new FontIcon { Glyph = "\uE783", FontSize = 24 },
                            new TextBlock { Text = "Unavailable", FontSize = 12 }
                        }
                    }
                }
            };
        }
        content.Children.Add(new Border
        {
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
        if (_wallpaperLibrarySelection.IsActive)
        {
            var check = new Border
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 6, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(12),
                Background = ResourceBrush(selectedForRemoval
                    ? "DisplayCoreAccentBrush" : "DisplayCoreSurfaceSecondaryBrush"),
                BorderBrush = ResourceBrush(selectedForRemoval
                    ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
                BorderThickness = new Thickness(1),
                Child = new FontIcon
                {
                    Glyph = selectedForRemoval ? "\uE73E" : string.Empty,
                    FontSize = 11,
                    Foreground = ResourceBrush(selectedForRemoval
                        ? "DisplayCoreSegmentSelectedTextBrush" : "DisplayCoreTextSecondaryBrush")
                }
            };
            Grid.SetRowSpan(check, 3);
            content.Children.Add(check);
        }
        var button = new Button
        {
            Tag = entry.Item.Id,
            Width = Math.Max(160, _wallpaperTileWidth - 12),
            Height = 204,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = ResourceBrush(selected ? "DisplayCoreAccentSoftBrush" : "DisplayCoreSurfaceBrush"),
            BorderBrush = ResourceBrush(selected ? "DisplayCoreAccentBorderBrush" : "DisplayCoreBorderBrush"),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Content = content
        };
        content.Padding = new Thickness(8);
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
        SelectedWallpaperPreview.Source = entry is null ? null : WallpaperImageSourceCache.Get(entry.Path, 300);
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
        if (_wallpaperLibrarySelection.IsActive)
        {
            _wallpaperLibrarySelection.Toggle(id);
            RenderWallpaperLibrary();
            return;
        }
        _selectedWallpaperId = id;
        RenderWallpapers();
    }

    private void SelectWallpapersClicked(object sender, RoutedEventArgs args)
    {
        _wallpaperLibrarySelection.Begin();
        RenderWallpaperLibrary();
    }

    private void CancelWallpaperSelectionClicked(object sender, RoutedEventArgs args)
    {
        _wallpaperLibrarySelection.Cancel();
        RenderWallpaperLibrary();
    }

    private async void DeleteSelectedWallpapersClicked(object sender, RoutedEventArgs args)
    {
        if (_wallpaperLibrary is null || _removingWallpapers) return;
        var ids = _wallpaperLibrarySelection.Selected.ToArray();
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
            if (_selectedWallpaperId is { } selected && ids.Contains(selected)) _selectedWallpaperId = null;
            _wallpaperLibrarySelection.Cancel();
            RenderWallpapers();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (WallpaperLibraryException exception)
        {
            if (!_closed) ShowMessage("Unable to remove wallpapers", exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _removingWallpapers = false;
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
        var cards = WallpaperGallery.Items.OfType<Button>()
            .Where(button => button.Tag is Guid id && ids.Contains(id)).ToArray();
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
            await Task.Delay(16, _lifetime.Token);
        } while (!_closed);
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


    private void WallpaperBodySizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_wallpaperPanelOpen) _ = SetWallpaperPanelAsync(true, animate: false);
        else UpdateWallpaperGalleryLayout(WallpaperGallery.ActualWidth);
    }

    private void WallpaperGallerySizeChanged(object sender, SizeChangedEventArgs args) =>
        UpdateWallpaperGalleryLayout(args.NewSize.Width);

    private void UpdateWallpaperGalleryLayout(double availableWidth)
    {
        var layout = WallpaperGalleryLayout.Measure(availableWidth);
        _wallpaperTileWidth = layout.ItemWidth;
        if (WallpaperGallery.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            panel.ItemWidth = layout.ItemWidth;
            panel.ItemHeight = 216;
        }
        foreach (var button in WallpaperGallery.Items.OfType<Button>())
            button.Width = Math.Max(160, layout.ItemWidth - 12);
    }
}
