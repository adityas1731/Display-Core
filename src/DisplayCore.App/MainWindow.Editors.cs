using DisplayCore.Application.Hotkeys;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using DisplayCore.App.Controls;

namespace DisplayCore.App;

public sealed partial class MainWindow
{
    private readonly ProfileCreationState _creation = new();
    private Guid? _editingHotkeyId;
    private ProfileHotkeyBinding? _capturedHotkey;
    private bool _hotkeyEditorOpen, _creatingProfile;
    private bool _dashboardProfilesOpen;
    private readonly Dictionary<Border, int> _drawerVersions = [];
    private readonly List<ProfileTopologyPreviewSurface> _dashboardProfilePreviews = [];
    private readonly List<ProfileTopologyPreviewSurface> _profilePreviews = [];
    private async void DashboardProfilesClicked(object sender, RoutedEventArgs args)
    {
        await SetDashboardProfilesAsync(true);
    }
    private async void CloseDashboardProfilesClicked(object sender, RoutedEventArgs args) =>
        await SetDashboardProfilesAsync(false);
    private void DashboardBodySizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_dashboardProfilesOpen) _ = SetDashboardProfilesAsync(true, animate: false);
    }
    private async Task SetDashboardProfilesAsync(bool open, bool animate = true)
    {
        _dashboardProfilesOpen = open;
        var version = _drawerVersions.GetValueOrDefault(DashboardProfileDrawer) + 1;
        _drawerVersions[DashboardProfileDrawer] = version;
        var available = Math.Max(1, DashboardBody.ActualWidth);
        var overlay = ContextPanelPresentation.DashboardUsesOverlay(available);
        var target = ContextPanelPresentation.DashboardWidth(available);
        DashboardProfileDrawer.Visibility = Visibility.Visible;
        DashboardProfileDrawer.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        DashboardProfileDrawer.Width = overlay ? target : double.NaN;
        Grid.SetColumn(DashboardProfileDrawer, overlay ? 0 : 1);
        Grid.SetColumnSpan(DashboardProfileDrawer, overlay ? 2 : 1);
        var startWidth = DashboardDrawerColumn.Width.IsAbsolute ? DashboardDrawerColumn.Width.Value : 0;
        var endWidth = open && !overlay ? target : 0;
        var transform = DashboardProfileDrawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        DashboardProfileDrawer.RenderTransform = transform;
        var useMotion = animate && new UISettings().AnimationsEnabled;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_closed || _drawerVersions[DashboardProfileDrawer] != version) return;
            var progress = useMotion ? Math.Min(1, timer.Elapsed.TotalMilliseconds / 220) : 1;
            var eased = 1 - Math.Pow(1 - progress, 3);
            DashboardDrawerColumn.Width = new GridLength(startWidth + (endWidth - startWidth) * eased);
            DashboardProfileDrawer.Opacity = open ? eased : 1 - eased;
            transform.X = open ? (1 - eased) * 28 : eased * 28;
            if (progress >= 1) break;
            await Task.Delay(16);
        } while (true);
        DashboardProfileDrawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        DashboardProfileDrawer.Opacity = 1;
        transform.X = 0;
        if (!open) DashboardProfileDrawer.Width = double.NaN;
        if (open)
        {
            var width = ProfilePreviewPresentation.DashboardWidth(DashboardProfileScroll.ActualWidth);
            foreach (var preview in _dashboardProfilePreviews) preview.Width = width;
        }
    }
    private void EditAliasClicked(object sender, RoutedEventArgs args)
    {
        if (_topology.SelectedDisplay is not { Identity: { } id } display) return;
        _editingAlias = id; AliasName.Text = display.Name; AliasEditor.Visibility = Visibility.Visible;
        AliasName.Focus(FocusState.Programmatic); AliasName.SelectAll();
    }
    private void CancelAliasClicked(object sender, RoutedEventArgs args) { AliasEditor.Visibility = Visibility.Collapsed; _editingAlias = null; }
    private async void SaveAliasClicked(object sender, RoutedEventArgs args) => await SaveAliasAsync(AliasName.Text);
    private async void ResetAliasClicked(object sender, RoutedEventArgs args) => await SaveAliasAsync(null);
    private async Task SaveAliasAsync(string? name)
    {
        if (_aliases is null || _editingAlias is not { } id) return;
        try
        {
            await _aliases.SetAsync(id, name, _lifetime.Token);
            AliasEditor.Visibility = Visibility.Collapsed; _editingAlias = null;
            if (_lastSnapshot is not null) { _topology.Update(_lastSnapshot, _aliases); RenderDisplays(); await ReloadProfilesAsync(); }
        }
        catch (Exception ex) { if (!_closed) ShowMessage("Unable to save display name", ex.Message, InfoBarSeverity.Error); }
    }
    private void RenderProfiles()
    {
        if (!_ready || _profilePresentation is null) return;
        ProfileList.Children.Clear(); DashboardProfileList.Children.Clear();
        _profilePreviews.Clear(); _dashboardProfilePreviews.Clear();
        foreach (var item in DashboardPresentation.OrderedProfiles(_profilePresentation.Profiles))
        {
            var profile = item.Preview.Profile;
            var summary = new StackPanel { Spacing = 4 };
            summary.Children.Add(Text(profile.Name, "DisplayCoreBodyStrongTextStyle"));
            summary.Children.Add(Text(item.Preview.EnabledCount + (item.Preview.EnabledCount == 1 ? " display" : " displays"), "DisplayCoreMetadataTextStyle"));
            if (item.MatchesCurrent) summary.Children.Add(Text("Current", "DisplayCoreMetadataTextStyle"));
            if (item.IsLastApplied && item.MatchesCurrent) summary.Children.Add(Text("Verified", "DisplayCoreMetadataTextStyle"));
            var row = new Grid { ColumnSpacing = 14, MinHeight = ProfilePreviewPresentation.ProfilesHeight };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var preview = new ProfileTopologyPreviewSurface
            {
                Width = ProfilePreviewPresentation.ProfilesWidth(ProfileListHost.ActualWidth),
                Height = ProfilePreviewPresentation.ProfilesHeight,
                ShowCaptions = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            _profilePreviews.Add(preview);
            preview.Show(item.Preview, _topology.Displays); row.Children.Add(preview);
            summary.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(summary, 1); row.Children.Add(summary);
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!item.MatchesCurrent)
            {
                var apply = ProfileButton("Apply", profile.Id);
                apply.Click += ApplyProfileClicked;
                actions.Children.Add(apply);
            }
            var rename = IconButton("\uE70F", "Rename profile", profile.Id, RenameProfileClicked);
            actions.Children.Add(rename);
            var delete = IconButton("\uE74D", "Delete profile", profile.Id, DeleteProfileClicked);
            delete.Foreground = ResourceBrush("DisplayCoreDangerBrush");
            actions.Children.Add(delete);
            Grid.SetColumn(actions, 3); row.Children.Add(actions);
            var profileRow = new Border { Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSurfaceStyle"], Padding = new Thickness(14), Child = row };
            ProfileList.Children.Add(profileRow);

            var quick = new Grid { ColumnSpacing = 10, MinHeight = ProfilePreviewPresentation.DashboardHeight };
            quick.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            quick.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            quick.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var quickPreview = new ProfileTopologyPreviewSurface
            {
                Width = ProfilePreviewPresentation.DashboardWidth(DashboardProfileScroll.ActualWidth),
                Height = ProfilePreviewPresentation.DashboardHeight,
                ShowCaptions = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            _dashboardProfilePreviews.Add(quickPreview);
            quickPreview.Show(item.Preview, _topology.Displays); quick.Children.Add(quickPreview);
            var quickSummary = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            quickSummary.Children.Add(Text(profile.Name, "DisplayCoreBodyStrongTextStyle"));
            quickSummary.Children.Add(Text(item.Preview.EnabledCount + (item.Preview.EnabledCount == 1 ? " display" : " displays"), "DisplayCoreMetadataTextStyle"));
            if (item.MatchesCurrent) quickSummary.Children.Add(Text("Current", "DisplayCoreMetadataTextStyle"));
            Grid.SetColumn(quickSummary, 1); quick.Children.Add(quickSummary);
            if (!item.MatchesCurrent)
            {
                var button = ProfileButton("Apply", profile.Id);
                button.Click += ApplyProfileClicked; Grid.SetColumn(button, 2); quick.Children.Add(button);
            }
            var dashboardRow = new Border { Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSurfaceStyle"], Padding = new Thickness(8), Child = quick };
            DashboardProfileList.Children.Add(dashboardRow);
        }
        if (ProfileList.Children.Count == 0) ProfileList.Children.Add(Text("No saved profiles."));
        if (DashboardProfileList.Children.Count == 0) DashboardProfileList.Children.Add(Text("No saved profiles."));
    }
    private void ProfilePreviewHostSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var previews = ReferenceEquals(sender, DashboardProfileScroll)
            ? _dashboardProfilePreviews
            : _profilePreviews;
        var width = ReferenceEquals(sender, DashboardProfileScroll)
            ? ProfilePreviewPresentation.DashboardWidth(args.NewSize.Width)
            : ProfilePreviewPresentation.ProfilesWidth(args.NewSize.Width);
        foreach (var preview in previews) preview.Width = width;
    }
    private static Button ProfileButton(string label, Guid id)
    {
        var button = new Button
        {
            Content = label, Tag = id,
            VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        return button;
    }
    private static Button IconButton(string glyph, string name, Guid id, RoutedEventHandler handler)
    {
        var button = new Button { Width = 34, Height = 34, Padding = new Thickness(0), Tag = id,
            VerticalAlignment = VerticalAlignment.Center, Content = new FontIcon { Glyph = glyph, FontSize = 13 } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += handler;
        return button;
    }
    private async void NewProfileClicked(object sender, RoutedEventArgs args)
    {
        _creation.Open(_topology.Displays.Where(d => d.Identity is not null).Select(d => d.Identity!.Value));
        ProfileName.Text = ""; ProfileEditorError.Text = ""; ProfileDisplayChoices.Children.Clear();
        foreach (var display in _topology.Displays.Where(d => d.Identity is not null))
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var portrait = display.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
            content.Children.Add(new Border { Width = portrait ? 27 : 48, Height = portrait ? 48 : 27,
                Background = ResourceBrush("DisplayCoreDisplaySurfaceBrush"), BorderBrush = ResourceBrush("DisplayCoreBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) });
            content.Children.Add(Text(display.Name));
            var check = new CheckBox { Content = content, IsChecked = true, Tag = display.Identity };
            check.Checked += ProfileDisplayChecked; check.Unchecked += ProfileDisplayChecked;
            ProfileDisplayChoices.Children.Add(check);
        }
        await SetDrawerAsync(ProfileDrawer, ProfileListHost, ProfileBody, ProfileListColumn, ProfileDrawerColumn, true);
        ProfileName.Focus(FocusState.Programmatic);
    }
    private void ProfileDisplayChecked(object sender, RoutedEventArgs args)
    { if (sender is CheckBox { Tag: DisplayIdentity id } check) _creation.Select(id, check.IsChecked == true); }
    private async void CancelProfileClicked(object sender, RoutedEventArgs args) { if (!_creatingProfile) await CloseProfileEditorAsync(); }
    private async Task CloseProfileEditorAsync()
    {
        _creation.Close();
        await SetDrawerAsync(ProfileDrawer, ProfileListHost, ProfileBody, ProfileListColumn, ProfileDrawerColumn, false);
        NewProfileButton.Focus(FocusState.Programmatic);
    }
    private async void SaveProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || _creatingProfile) return;
        _creatingProfile = true; CreateProfileButton.IsEnabled = false;
        try
        {
            _creation.Name = ProfileName.Text;
            await _profiles.CaptureSelectedAsync(_creation.Name, _creation.Selected.ToHashSet(), _lifetime.Token);
            ProfilesChanged?.Invoke(this, EventArgs.Empty); await ReloadProfilesAsync(); await CloseProfileEditorAsync();
        }
        catch (DuplicateDisplayProfileException duplicate)
        {
            if (!_closed) ShowMessage("Profile already exists", duplicate.Message, InfoBarSeverity.Informational);
        }
        catch (Exception ex) { if (!_closed) ProfileEditorError.Text = ex.Message; }
        finally { _creatingProfile = false; if (!_closed) CreateProfileButton.IsEnabled = true; }
    }
    private async Task SetDrawerAsync(Border drawer, FrameworkElement list, Grid body,
        ColumnDefinition listColumn, ColumnDefinition drawerColumn, bool open)
    {
        var version = _drawerVersions.GetValueOrDefault(drawer) + 1; _drawerVersions[drawer] = version;
        var availableWidth = body.ActualWidth > 0 ? body.ActualWidth : ShellContent.ActualWidth;
        var narrow = DrawerPresentation.UsesOverlay(availableWidth);
        drawer.Visibility = Visibility.Visible;
        Grid.SetColumn(drawer, narrow ? 0 : 1);
        list.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        var transform = new TranslateTransform(); drawer.RenderTransform = transform;
        var from = drawerColumn.Width.IsStar ? drawerColumn.Width.Value : 0;
        var to = open && !narrow ? .4 : 0;
        var start = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_closed || _drawerVersions[drawer] != version) return;
            var progress = !new UISettings().AnimationsEnabled ? 1 : Math.Min(1, start.Elapsed.TotalMilliseconds / 240);
            var eased = 1 - Math.Pow(1 - progress, 3);
            var fraction = from + (to - from) * eased;
            drawerColumn.Width = fraction <= 0 ? new GridLength(0) : new GridLength(fraction, GridUnitType.Star);
            listColumn.Width = new GridLength(1 - fraction, GridUnitType.Star);
            transform.X = open ? (1 - eased) * 24 : eased * 24;
            drawer.Opacity = open ? eased : 1 - eased;
            if (progress >= 1) break;
            await Task.Delay(16);
        } while (true);
        drawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = narrow && open ? Visibility.Collapsed : Visibility.Visible;
        drawer.Opacity = 1; transform.X = 0;
    }
    private void DrawerSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_ready) return;
        if (ReferenceEquals(sender, ProfileBody)) _ = SetDrawerAsync(ProfileDrawer, ProfileListHost, ProfileBody, ProfileListColumn, ProfileDrawerColumn, _creation.IsOpen);
        else _ = SetDrawerAsync(HotkeyDrawer, HotkeyListHost, HotkeyBody, HotkeyListColumn, HotkeyDrawerColumn, _hotkeyEditorOpen);
    }
    private void RenderHotkeys()
    {
        if (!_ready || _hotkeys is null) return;
        HotkeyList.Children.Clear();
        var heading = new Grid(); heading.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) }); heading.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) }); heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        heading.Children.Add(Text("Action", "DisplayCoreMetadataTextStyle"));
        var keyHeader = Text("Hotkey", "DisplayCoreMetadataTextStyle"); Grid.SetColumn(keyHeader, 1); heading.Children.Add(keyHeader);
        var statusHeader = Text("Status", "DisplayCoreMetadataTextStyle"); Grid.SetColumn(statusHeader, 2); heading.Children.Add(statusHeader); HotkeyList.Children.Add(heading);
        foreach (var binding in _hotkeys.Bindings)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var name = HotkeyNavigation.ActionName(binding.Action);
            if (binding.Action == HotkeyAction.ApplyProfile) name += ": " + (_profilePresentation?.Profiles.FirstOrDefault(p => p.Preview.Profile.Id == binding.ProfileId)?.Preview.Profile.Name ?? "Unavailable profile");
            row.Children.Add(Text(name));
            var tokens = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
            foreach (var key in HotkeyNavigation.Gesture(binding).Split(" + "))
                tokens.Children.Add(new Border { Background = ResourceBrush("DisplayCoreSurfaceSecondaryBrush"), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 2, 4, 2), Child = Text(key, "DisplayCoreMetadataTextStyle") });
            Grid.SetColumn(tokens, 1); row.Children.Add(tokens);
            var status = Text(_hotkeys.Status(binding.Id).ToString(), "DisplayCoreMetadataTextStyle"); Grid.SetColumn(status, 2); row.Children.Add(status);
            var edit = new MenuFlyoutItem { Text = "Edit", Tag = binding }; edit.Click += EditHotkeyClicked;
            var delete = new MenuFlyoutItem { Text = "Delete", Tag = binding.Id }; delete.Click += DeleteHotkeyClicked;
            var menu = new Button { Content = "…", Flyout = new MenuFlyout { Items = { edit, delete } } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menu, "Actions for " + name);
            Grid.SetColumn(menu, 3); row.Children.Add(menu);
            var hotkeyRow = new Border { Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSurfaceStyle"], Padding = new Thickness(12), Child = row };
            HotkeyList.Children.Add(hotkeyRow);
        }
        if (_hotkeys.Bindings.Count == 0) HotkeyList.Children.Add(Text("No hotkeys configured."));
    }
    private async void NewHotkeyClicked(object sender, RoutedEventArgs args) => await OpenHotkeyEditorAsync(null);
    private async void EditHotkeyClicked(object sender, RoutedEventArgs args)
    { if (sender is MenuFlyoutItem { Tag: ProfileHotkeyBinding binding }) await OpenHotkeyEditorAsync(binding); }
    private async Task OpenHotkeyEditorAsync(ProfileHotkeyBinding? binding)
    {
        _editingHotkeyId = binding?.Id; _capturedHotkey = binding; _hotkeyEditorOpen = true;
        HotkeyEditorError.Text = ""; HotkeyCapture.Text = binding is null ? "" : HotkeyNavigation.Gesture(binding);
        HotkeyEditorTitle.Text = binding is null ? "Add Hotkey" : "Edit Hotkey";
        HotkeyProfileSelector.Items.Clear();
        foreach (var profile in _profilePresentation?.Profiles ?? [])
        {
            var option = new ComboBoxItem { Content = profile.Preview.Profile.Name, Tag = profile.Preview.Profile.Id };
            HotkeyProfileSelector.Items.Add(option);
            if (profile.Preview.Profile.Id == binding?.ProfileId) HotkeyProfileSelector.SelectedItem = option;
        }
        if (HotkeyProfileSelector.SelectedItem is null && HotkeyProfileSelector.Items.Count > 0)
            HotkeyProfileSelector.SelectedIndex = 0;
        HotkeyActionSelector.SelectedIndex = (int)(binding?.Action ?? HotkeyAction.ApplyProfile);
        HotkeyProfileSelector.Visibility = HotkeyActionSelector.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        await SetDrawerAsync(HotkeyDrawer, HotkeyListHost, HotkeyBody, HotkeyListColumn, HotkeyDrawerColumn, true);
        HotkeyActionSelector.Focus(FocusState.Programmatic);
    }
    private void HotkeyActionChanged(object sender, SelectionChangedEventArgs args)
    { if (_ready) HotkeyProfileSelector.Visibility = HotkeyActionSelector.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed; }
    private void HotkeyCaptureFocused(object sender, RoutedEventArgs args)
    { HotkeyCapture.PlaceholderText = "Press shortcut…"; if (_hotkeys is not null) _hotkeys.IsCapturing = true; }
    private void HotkeyCaptureBlurred(object sender, RoutedEventArgs args) { if (_hotkeys is not null) _hotkeys.IsCapturing = false; }
    private void HotkeyCaptureKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Tab or VirtualKey.Escape) return;
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        var modifiers = HotkeyModifiers.None;
        if (Down(VirtualKey.Control)) modifiers |= HotkeyModifiers.Control;
        if (Down(VirtualKey.Menu)) modifiers |= HotkeyModifiers.Alt;
        if (Down(VirtualKey.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) modifiers |= HotkeyModifiers.Windows;
        args.Handled = true;
        var gesture = new ProfileHotkeyBinding(Guid.Empty, modifiers, (uint)args.Key) { Id = _editingHotkeyId ?? Guid.NewGuid(), Action = HotkeyAction.OpenDisplayCore };
        try { HotkeyService.Validate(gesture); _capturedHotkey = gesture; HotkeyCapture.Text = HotkeyNavigation.Gesture(gesture); HotkeyEditorError.Text = ""; }
        catch (HotkeyConfigurationException) { HotkeyCapture.PlaceholderText = "Press a modifier and a key…"; }
    }
    private void ClearHotkeyClicked(object sender, RoutedEventArgs args) { _capturedHotkey = null; HotkeyCapture.Text = ""; HotkeyCapture.Focus(FocusState.Programmatic); }
    private async void CancelHotkeyClicked(object sender, RoutedEventArgs args) => await CloseHotkeyEditorAsync();
    private async Task CloseHotkeyEditorAsync()
    { _hotkeyEditorOpen = false; _capturedHotkey = null; await SetDrawerAsync(HotkeyDrawer, HotkeyListHost, HotkeyBody, HotkeyListColumn, HotkeyDrawerColumn, false); NewHotkeyButton.Focus(FocusState.Programmatic); }
    private async void SaveHotkeyClicked(object sender, RoutedEventArgs args)
    {
        if (_hotkeys is null || _capturedHotkey is null) { HotkeyEditorError.Text = "Record a shortcut first."; return; }
        SaveHotkeyButton.IsEnabled = false;
        try
        {
            var action = (HotkeyAction)HotkeyActionSelector.SelectedIndex;
            var profile = HotkeyProfileSelector.SelectedItem is ComboBoxItem { Tag: Guid id } ? id : Guid.Empty;
            var binding = _capturedHotkey with { Action = action, ProfileId = action == HotkeyAction.ApplyProfile ? profile : Guid.Empty };
            var result = await _hotkeys.SetBindingAsync(binding, _lifetime.Token);
            if (!result.Succeeded) { HotkeyEditorError.Text = string.Join(" ", result.Warnings); return; }
            RenderHotkeys(); await CloseHotkeyEditorAsync();
        }
        catch (Exception ex) { if (!_closed) HotkeyEditorError.Text = ex.Message; }
        finally { if (!_closed) SaveHotkeyButton.IsEnabled = true; }
    }
    private async void DeleteHotkeyClicked(object sender, RoutedEventArgs args)
    {
        if (_hotkeys is null || sender is not MenuFlyoutItem { Tag: Guid id }) return;
        if (!await ConfirmAsync("Delete hotkey?", "This shortcut will be unregistered.", "Delete")) return;
        try { await _hotkeys.ClearBindingAsync(id, _lifetime.Token); RenderHotkeys(); }
        catch (Exception ex) { ShowMessage("Unable to delete hotkey", ex.Message, InfoBarSeverity.Error); }
    }
}
