using DisplayCore.Application.Hotkeys;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
    private ProfileHotkeyBinding? _newProfileHotkey;
    private Guid? _newProfileHotkeyReplacementOwnerId;
    private bool _newProfileHotkeyCaptureArmed;
    private Guid _newProfileDraftId;
    private bool _creatingProfile;
    private bool _dashboardProfilesOpen;
    private readonly Dictionary<Border, int> _drawerVersions = [];
    private readonly List<ProfileTopologyPreviewSurface> _dashboardProfilePreviews = [];
    private readonly List<ProfileTopologyPreviewSurface> _profilePreviews = [];
    private readonly List<Border> _profileRows = [];
    private readonly Dictionary<Guid, ProfileTopologyPreviewSurface> _dashboardProfilePreviewCache = [];
    private readonly Dictionary<Guid, ProfileTopologyPreviewSurface> _profilePreviewCache = [];
    private readonly Dictionary<Guid, ProfileRowVisual> _profileRowVisuals = [];
    private int _aliasEditorAnimationVersion;
    private TextBlock? _profilesEmptyText;
    private TextBlock? _dashboardProfilesEmptyText;
    private readonly Dictionary<Guid, StackPanel> _profileHotkeyHosts = [];
    private readonly Dictionary<FrameworkElement, int> _hotkeyDisclosureVersions = [];
    private readonly Dictionary<Button, int> _hotkeyRecordVersions = [];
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
        DashboardProfileDrawer.Margin = new Thickness(14, ContextPanelPresentation.TopInset, 0,
            ContextPanelPresentation.BottomInset(DashboardBody.ActualHeight));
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
        var duration = open ? MotionPresentation.EnterDuration : MotionPresentation.ExitDuration;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_closed || _drawerVersions[DashboardProfileDrawer] != version) return;
            var progress = useMotion ? Math.Min(1, timer.Elapsed.TotalMilliseconds / duration.TotalMilliseconds) : 1;
            var eased = MotionPresentation.EaseInOut(progress);
            DashboardDrawerColumn.Width = new GridLength(startWidth + (endWidth - startWidth) * eased);
            DashboardProfileDrawer.Opacity = open ? eased : 1 - eased;
            transform.X = open ? (1 - eased) * 28 : eased * 28;
            if (progress >= 1) break;
            await UiMotion.NextFrameAsync();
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
    private async void EditAliasClicked(object sender, RoutedEventArgs args)
    {
        if (_topology.SelectedDisplay is not { Identity: { } id } display) return;
        _editingAlias = id;
        _editingAliasNumberOverride = _aliases?.NumberOverride(id);
        AliasName.Text = display.Name;
        AliasNumber.Text = display.DisplayNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await SetAliasEditorOpenAsync(true);
        if (_closed || _editingAlias != id) return;
        AliasName.Focus(FocusState.Programmatic); AliasName.SelectAll();
    }
    private async void CancelAliasClicked(object sender, RoutedEventArgs args)
    {
        await SetAliasEditorOpenAsync(false);
        _editingAlias = null;
        _editingAliasNumberOverride = null;
    }

    private async Task SetAliasEditorOpenAsync(bool open)
    {
        var version = ++_aliasEditorAnimationVersion;
        var transform = AliasEditor.RenderTransform as TranslateTransform ?? new TranslateTransform();
        AliasEditor.RenderTransform = transform;
        if (open && AliasEditor.Visibility != Visibility.Visible)
        {
            AliasEditor.Opacity = 0;
            transform.Y = 6;
            AliasEditor.Visibility = Visibility.Visible;
        }
        else if (!open && AliasEditor.Visibility != Visibility.Visible)
        {
            return;
        }

        AliasEditor.IsHitTestVisible = open;
        if (!new UISettings().AnimationsEnabled)
        {
            AliasEditor.Opacity = open ? 1 : 0;
            transform.Y = open ? 0 : 6;
            if (!open) AliasEditor.Visibility = Visibility.Collapsed;
            return;
        }

        var fromOpacity = AliasEditor.Opacity;
        var fromY = transform.Y;
        var toOpacity = open ? 1d : 0d;
        var toY = open ? 0d : -4d;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (_closed || _aliasEditorAnimationVersion != version) return;
            var progress = Math.Min(1,
                elapsed.Elapsed.TotalMilliseconds / MotionPresentation.PageDuration.TotalMilliseconds);
            var eased = MotionPresentation.EaseInOut(progress);
            AliasEditor.Opacity = fromOpacity + (toOpacity - fromOpacity) * eased;
            transform.Y = fromY + (toY - fromY) * eased;
            if (progress >= 1) break;
            await UiMotion.NextFrameAsync();
        }

        if (open)
        {
            AliasEditor.Opacity = 1;
            transform.Y = 0;
        }
        else
        {
            AliasEditor.Visibility = Visibility.Collapsed;
            AliasEditor.Opacity = 0;
            transform.Y = 6;
        }
    }
    private async void SaveAliasClicked(object sender, RoutedEventArgs args)
    {
        if (!int.TryParse(AliasNumber.Text, out var number))
        {
            ShowMessage("Display label wasn't saved", "Use a display number from 1 to 99.", InfoBarSeverity.Error);
            return;
        }
        var selectedNumber = _topology.SelectedDisplay?.DisplayNumber;
        int? requestedOverride = _editingAliasNumberOverride is null && number == selectedNumber
            ? null
            : number;
        await SaveAliasAsync(AliasName.Text, requestedOverride);
    }
    private async void ResetAliasClicked(object sender, RoutedEventArgs args)
    {
        await SaveAliasAsync(null, _editingAliasNumberOverride);
    }
    private async void ResetAliasNumberClicked(object sender, RoutedEventArgs args)
    {
        if (_aliases is null || _editingAlias is not { } id) return;
        try
        {
            await _aliases.SetNumberAsync(id, null, _lifetime.Token);
            await FinishAliasEditAsync();
        }
        catch (Exception)
        {
            if (!_closed) ShowMessage("Display number wasn't reset", "Try again.", InfoBarSeverity.Error);
        }
    }
    private async Task SaveAliasAsync(string? name, int? number)
    {
        if (_aliases is null || _editingAlias is not { } id) return;
        try
        {
            await _aliases.SetAsync(id, name, number, _lifetime.Token);
            await FinishAliasEditAsync();
        }
        catch (Exception ex) when (ex is DisplayAliasException or FormatException)
        {
            if (!_closed) ShowMessage("Display label wasn't saved", ex.Message, InfoBarSeverity.Error);
        }
        catch (Exception)
        {
            if (!_closed) ShowMessage("Display label wasn't saved", "Try again.", InfoBarSeverity.Error);
        }
    }
    private async Task FinishAliasEditAsync()
    {
        await SetAliasEditorOpenAsync(false);
        _editingAlias = null;
        _editingAliasNumberOverride = null;
        if (_lastSnapshot is not null)
        {
            _topology.Update(_lastSnapshot, _aliases);
            RenderDisplays();
            RecordDashboardPresentationUpdate();
            await ReloadProfilesAsync();
        }
    }
    private void RenderProfiles()
    {
        if (!_ready || _profilePresentation is null) return;
        CancelProfileDrag();
        var profileRows = new List<UIElement>();
        var dashboardRows = new List<UIElement>();
        _profilePreviews.Clear(); _dashboardProfilePreviews.Clear();
        _profileRows.Clear();
        var visibleProfileIds = new HashSet<Guid>();
        var defaultOrder = DashboardPresentation.OrderedProfiles(_profilePresentation.Profiles);
        var orderedProfiles = _profileOrder?.Order(defaultOrder, item => item.Preview.Profile.Id) ?? defaultOrder;
        foreach (var item in orderedProfiles)
        {
            var profile = item.Preview.Profile;
            visibleProfileIds.Add(profile.Id);
            if (_profileRowVisuals.TryGetValue(profile.Id, out var retained))
            {
                retained.Name.Text = retained.QuickName.Text = profile.Name;
                if (_profileDragHandles.TryGetValue(profile.Id, out var retainedHandle))
                    AutomationProperties.SetName(retainedHandle, $"Reorder {profile.Name}");
                var count = item.Preview.EnabledCount + (item.Preview.EnabledCount == 1 ? " display" : " displays");
                ((TextBlock)retained.Metadata.Children[0]).Text = count;
                ((TextBlock)retained.QuickSummary.Children[1]).Text = count;
                if (retained.MatchesCurrent != item.MatchesCurrent || retained.IsLastApplied != item.IsLastApplied)
                {
                    while (retained.Metadata.Children.Count > 1) retained.Metadata.Children.RemoveAt(1);
                    if (item.MatchesCurrent) retained.Metadata.Children.Add(ProfileStateBadge("Current"));
                    if (item.IsLastApplied && item.MatchesCurrent) retained.Metadata.Children.Add(ProfileStateBadge("Verified"));
                    while (retained.QuickSummary.Children.Count > 2) retained.QuickSummary.Children.RemoveAt(2);
                    if (item.MatchesCurrent) retained.QuickSummary.Children.Add(Text("Current", "DisplayCoreMetadataTextStyle"));
                }
                retained.MatchesCurrent = item.MatchesCurrent;
                retained.IsLastApplied = item.IsLastApplied;
                retained.Apply.Visibility = retained.QuickApply.Visibility = item.MatchesCurrent
                    ? Visibility.Collapsed : Visibility.Visible;
                var retainedPreview = _profilePreviewCache[profile.Id];
                var retainedQuick = _dashboardProfilePreviewCache[profile.Id];
                retainedPreview.Show(item.Preview, _topology.Displays);
                retainedQuick.Show(item.Preview, _topology.Displays);
                _profilePreviews.Add(retainedPreview);
                _dashboardProfilePreviews.Add(retainedQuick);
                _profileRows.Add(retained.Row);
                profileRows.Add(retained.Row);
                dashboardRows.Add(retained.DashboardRow);
                continue;
            }
            var summary = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            var profileName = Text(profile.Name, "DisplayCoreProfileNameTextStyle");
            profileName.TextWrapping = TextWrapping.WrapWholeWords;
            profileName.TextTrimming = TextTrimming.CharacterEllipsis;
            profileName.MaxLines = 2;
            summary.Children.Add(profileName);
            var metadata = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            metadata.Children.Add(Text(item.Preview.EnabledCount
                + (item.Preview.EnabledCount == 1 ? " display" : " displays"),
                "DisplayCoreMetadataTextStyle"));
            if (item.MatchesCurrent) metadata.Children.Add(ProfileStateBadge("Current"));
            if (item.IsLastApplied && item.MatchesCurrent) metadata.Children.Add(ProfileStateBadge("Verified"));
            summary.Children.Add(metadata);
            var shortcut = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            };
            _profileHotkeyHosts[profile.Id] = shortcut;
            PopulateProfileHotkeyHost(shortcut, profile.Id);
            summary.Children.Add(shortcut);
            var row = new Grid { ColumnSpacing = 12,
                MinHeight = ProfilePreviewPresentation.ProfilesHeight };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            if (!_profilePreviewCache.TryGetValue(profile.Id, out var preview))
                _profilePreviewCache[profile.Id] = preview = new ProfileTopologyPreviewSurface();
            preview.Width = ProfilePreviewPresentation.ProfilesWidth(ProfileListHost.ActualWidth);
            preview.Height = ProfilePreviewPresentation.ProfilesHeight;
            preview.ShowCaptions = false;
            preview.VerticalAlignment = VerticalAlignment.Center;
            _profilePreviews.Add(preview);
            preview.Show(item.Preview, _topology.Displays);
            Grid.SetColumn(preview, 1); row.Children.Add(preview);
            Grid.SetColumn(summary, 2); row.Children.Add(summary);
            var actions = new Grid
            {
                RowSpacing = 8,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            actions.RowDefinitions.Add(new() { Height = GridLength.Auto });
            actions.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            var editActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            actions.Children.Add(editActions);
            var apply = ProfileButton("Apply", profile.Id);
            apply.Click += ApplyProfileClicked;
            apply.Visibility = item.MatchesCurrent ? Visibility.Collapsed : Visibility.Visible;
            apply.HorizontalAlignment = HorizontalAlignment.Right;
            apply.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetRow(apply, 1);
            actions.Children.Add(apply);
            var rename = IconButton("DisplayCoreEditIconSource", "Edit profile", profile.Id, RenameProfileClicked);
            editActions.Children.Add(rename);
            var delete = IconButton("DisplayCoreDeleteIconSource", "Delete profile", profile.Id, DeleteProfileClicked);
            delete.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDangerIconActionButtonStyle"];
            editActions.Children.Add(delete);
            var actionSurface = new Border
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileActionSurfaceStyle"],
                VerticalAlignment = VerticalAlignment.Stretch,
                Child = actions
            };
            Grid.SetColumn(actionSurface, 3);
            row.Children.Add(actionSurface);
            var profileRow = new Border
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileRowStyle"],
                Width = ProfilePreviewPresentation.ProfilesRowWidth(ProfileListHost.ActualWidth),
                HorizontalAlignment = HorizontalAlignment.Left,
                Tag = profile.Id,
                Child = row
            };
            row.Children.Add(CreateProfileDragHandle(profile.Id, profile.Name, profileRow));
            _profileRows.Add(profileRow);
            profileRows.Add(profileRow);

            var quick = new Grid { ColumnSpacing = 10, MinHeight = ProfilePreviewPresentation.DashboardHeight };
            quick.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            quick.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            quick.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            if (!_dashboardProfilePreviewCache.TryGetValue(profile.Id, out var quickPreview))
                _dashboardProfilePreviewCache[profile.Id] = quickPreview = new ProfileTopologyPreviewSurface();
            quickPreview.Width = ProfilePreviewPresentation.DashboardWidth(DashboardProfileScroll.ActualWidth);
            quickPreview.Height = ProfilePreviewPresentation.DashboardHeight;
            quickPreview.ShowCaptions = false;
            quickPreview.VerticalAlignment = VerticalAlignment.Center;
            _dashboardProfilePreviews.Add(quickPreview);
            quickPreview.Show(item.Preview, _topology.Displays); quick.Children.Add(quickPreview);
            var quickSummary = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            var quickName = Text(profile.Name, "DisplayCoreBodyStrongTextStyle");
            quickName.TextWrapping = TextWrapping.WrapWholeWords;
            quickName.TextTrimming = TextTrimming.CharacterEllipsis;
            quickName.MaxLines = 2;
            quickSummary.Children.Add(quickName);
            quickSummary.Children.Add(Text(item.Preview.EnabledCount + (item.Preview.EnabledCount == 1 ? " display" : " displays"), "DisplayCoreMetadataTextStyle"));
            if (item.MatchesCurrent) quickSummary.Children.Add(Text("Current", "DisplayCoreMetadataTextStyle"));
            Grid.SetColumn(quickSummary, 1); quick.Children.Add(quickSummary);
            var quickApply = ProfileButton("Apply", profile.Id);
            quickApply.Click += ApplyProfileClicked;
            quickApply.Visibility = item.MatchesCurrent ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumn(quickApply, 2); quick.Children.Add(quickApply);
            var dashboardRow = new Border { Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSurfaceStyle"], Padding = new Thickness(8), Child = quick };
            dashboardRows.Add(dashboardRow);
            _profileRowVisuals[profile.Id] = new(profileRow, dashboardRow, profileName, metadata,
                quickName, quickSummary, apply, quickApply, item.MatchesCurrent, item.IsLastApplied);
        }
        foreach (var stale in _profilePreviewCache.Keys.Where(id => !visibleProfileIds.Contains(id)).ToArray())
            _profilePreviewCache.Remove(stale);
        foreach (var stale in _dashboardProfilePreviewCache.Keys.Where(id => !visibleProfileIds.Contains(id)).ToArray())
            _dashboardProfilePreviewCache.Remove(stale);
        foreach (var stale in _profileRowVisuals.Keys.Where(id => !visibleProfileIds.Contains(id)).ToArray())
        {
            _profileRowVisuals.Remove(stale);
            _profileDragHandles.Remove(stale);
            _profileHotkeyHosts.Remove(stale);
        }
        if (profileRows.Count == 0) profileRows.Add(_profilesEmptyText ??= Text("No saved profiles."));
        if (dashboardRows.Count == 0) dashboardRows.Add(_dashboardProfilesEmptyText ??= Text("No saved profiles."));
        RetainedCollection.Synchronize(ProfileList.Children, profileRows);
        RetainedCollection.Synchronize(DashboardProfileList.Children, dashboardRows);
    }

    private sealed class ProfileRowVisual(Border row, Border dashboardRow, TextBlock name,
        StackPanel metadata, TextBlock quickName, StackPanel quickSummary, Button apply,
        Button quickApply, bool matchesCurrent, bool isLastApplied)
    {
        public Border Row { get; } = row;
        public Border DashboardRow { get; } = dashboardRow;
        public TextBlock Name { get; } = name;
        public StackPanel Metadata { get; } = metadata;
        public TextBlock QuickName { get; } = quickName;
        public StackPanel QuickSummary { get; } = quickSummary;
        public Button Apply { get; } = apply;
        public Button QuickApply { get; } = quickApply;
        public bool MatchesCurrent { get; set; } = matchesCurrent;
        public bool IsLastApplied { get; set; } = isLastApplied;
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
        if (!ReferenceEquals(sender, DashboardProfileScroll))
        {
            var rowWidth = ProfilePreviewPresentation.ProfilesRowWidth(args.NewSize.Width);
            foreach (var row in _profileRows) row.Width = rowWidth;
        }
    }
    private static Button ProfileButton(string label, Guid id)
    {
        var button = new Button
        {
            Content = label, Tag = id,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileApplyButtonStyle"]
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, "Apply this saved display arrangement");
        return button;
    }
    private static Border ProfileStateBadge(string label) => new()
    {
        Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileStateBadgeStyle"],
        Child = Text(label, "DisplayCoreProfileStateTextStyle")
    };
    private static Button IconButton(string iconResourceKey, string name, Guid id, RoutedEventHandler handler)
    {
        var button = new Button { Width = 36, Height = 36, Tag = id,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreIconActionButtonStyle"],
            Content = AppIcon(iconResourceKey, 16) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name == "Delete profile"
            ? "Delete this saved display profile" : "Edit this saved display profile");
        button.Click += handler;
        return button;
    }

    private void PopulateProfileHotkeyHost(StackPanel host, Guid profileId)
    {
        host.Children.Clear();
        host.Visibility = Visibility.Collapsed;
        if (_hotkeys is null) return;
        var bindings = HotkeyNavigation.ApplyBindingsForProfile(_hotkeys.Bindings, profileId);
        if (bindings.Count == 0) return;
        host.Visibility = Visibility.Visible;

        var binding = bindings[0];
        var edit = new Button
        {
            Tag = binding,
            Padding = new Thickness(5, 3, 5, 3),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreQuietButtonStyle"],
            Content = CreateHotkeyTokens(binding)
        };
        var gesture = HotkeyNavigation.Gesture(binding);
        AutomationProperties.SetName(edit, $"Edit {gesture} hotkey for this profile");
        ToolTipService.SetToolTip(edit, "Change this profile's shortcut");
        edit.Click += EditProfileHotkeyClicked;
        host.Children.Add(edit);
        if (_hotkeys.Availability(binding.Id) is { Kind: not HotkeyAvailabilityKind.Available } availability)
        {
            var resolve = new Button
            {
                Content = "Resolve",
                Tag = profileId,
                Padding = new Thickness(7, 3, 7, 3),
                MinWidth = 0,
                MinHeight = 0,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreWarningButtonStyle"]
            };
            var message = HotkeyNavigation.AvailabilityMessage(binding, availability, ProfileNameForHotkey);
            AutomationProperties.SetName(resolve, $"Resolve hotkey conflict. {message}");
            ToolTipService.SetToolTip(resolve, "Review this shortcut conflict");
            resolve.Click += ResolveProfileHotkeyClicked;
            host.Children.Add(resolve);
        }
        if (bindings.Count > 1)
            host.Children.Add(Text($"+{bindings.Count - 1}", "DisplayCoreMetadataTextStyle"));
    }

    private void RefreshProfileHotkeyHosts()
    {
        foreach (var (profileId, host) in _profileHotkeyHosts)
            PopulateProfileHotkeyHost(host, profileId);
    }

    private void RefreshProfilePreviewThemes()
    {
        foreach (var preview in _profilePreviews) preview.RefreshTheme();
        foreach (var preview in _dashboardProfilePreviews) preview.RefreshTheme();
    }

    private StackPanel CreateHotkeyTokens(ProfileHotkeyBinding binding)
    {
        var tokens = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var key in HotkeyNavigation.Gesture(binding).Split(" + "))
        {
            var label = Text(key, "DisplayCoreKeycapTextStyle");
            label.VerticalAlignment = VerticalAlignment.Center;
            tokens.Children.Add(new Border
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreKeycapStyle"],
                Child = label
            });
        }
        return tokens;
    }

    private FrameworkElement CreateHotkeyCaptureContent(ProfileHotkeyBinding? binding)
    {
        var layout = new Grid { ColumnSpacing = 12 };
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var keyboard = AppIcon("DisplayCoreKeyboardIconSource", 17);
        keyboard.VerticalAlignment = VerticalAlignment.Center;
        layout.Children.Add(keyboard);
        var separator = new Border
        {
            Width = 1,
            Height = 24,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreHotkeySeparatorStyle"]
        };
        Grid.SetColumn(separator, 1);
        layout.Children.Add(separator);
        FrameworkElement value = binding is null
            ? Text(HotkeyNavigation.CaptureText(null), "DisplayCoreBodyTextStyle")
            : CreateHotkeyTokens(binding);
        value.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(value, 2);
        layout.Children.Add(value);
        return layout;
    }

    private Grid CreateHotkeyHeader()
    {
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var title = Text("Hotkeys", "DisplayCoreBodyStrongTextStyle");
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        var optional = Text("Optional", "DisplayCoreMetadataTextStyle");
        optional.FontSize = 11;
        optional.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(optional, 1);
        header.Children.Add(optional);
        return header;
    }

    private StackPanel CreateHotkeyErrorRow(TextBlock error)
    {
        error.VerticalAlignment = VerticalAlignment.Center;
        var icon = AppIcon("DisplayCoreErrorIconSource", 14);
        if (icon is Viewbox { Child: PathIcon path })
            path.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDangerIconStyle"];
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Visibility = Visibility.Collapsed,
            Children = { icon, error }
        };
        return row;
    }

    private void UpdateHotkeyCapture(Button capture, ProfileHotkeyBinding? binding)
    {
        capture.Content = CreateHotkeyCaptureContent(binding);
        AutomationProperties.SetName(capture, binding is null
            ? "Press a shortcut to apply this profile"
            : $"Apply profile with {HotkeyNavigation.Gesture(binding)}");
    }

    private void SetHotkeyCaptureArmed(Button capture, bool armed)
    {
        capture.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
            HotkeyCapturePresentation.Style(armed)];
    }

    private Button CreateHotkeyCaptureTrigger()
    {
        var trigger = new Button
        {
            Content = "Record",
            MinWidth = 0,
            MinHeight = 38,
            Padding = new Thickness(10, 6, 10, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDangerButtonStyle"]
        };
        AutomationProperties.SetName(trigger, "Record shortcut");
        ToolTipService.SetToolTip(trigger, "Record a shortcut for this profile");
        return trigger;
    }

    private async Task SetHotkeyRecordVisualAsync(Button button, bool recording, bool animate = true)
    {
        var version = _hotkeyRecordVersions.GetValueOrDefault(button) + 1;
        _hotkeyRecordVersions[button] = version;
        var nextLabel = recording ? "Cancel" : "Record";
        var nextName = recording ? "Cancel shortcut recording" : "Record shortcut";
        ToolTipService.SetToolTip(button, recording ? "Cancel shortcut recording" : "Record a shortcut for this profile");
        if (!animate || !new UISettings().AnimationsEnabled)
        {
            button.Content = nextLabel;
            button.Opacity = 1;
            AutomationProperties.SetName(button, nextName);
            return;
        }

        button.IsHitTestVisible = false;
        var halfDuration = MotionPresentation.StateDuration.TotalMilliseconds / 2;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (_closed || _hotkeyRecordVersions.GetValueOrDefault(button) != version) return;
            var progress = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / halfDuration);
            button.Opacity = 1 - MotionPresentation.EaseOut(progress);
            if (progress >= 1) break;
            await UiMotion.NextFrameAsync();
        }

        button.Content = nextLabel;
        AutomationProperties.SetName(button, nextName);
        elapsed.Restart();
        while (true)
        {
            if (_closed || _hotkeyRecordVersions.GetValueOrDefault(button) != version) return;
            var progress = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / halfDuration);
            button.Opacity = MotionPresentation.EaseOut(progress);
            if (progress >= 1) break;
            await UiMotion.NextFrameAsync();
        }
        button.Opacity = 1;
        button.IsHitTestVisible = true;
    }

    private void ConfigureHotkeyDisclosure(ProfileHotkeyDisclosure disclosure, FrameworkElement content)
    {
        content.Opacity = disclosure.IsExpanded ? 1 : 0;
        disclosure.ExpansionChanged += (_, _) =>
        {
            if (disclosure.IsExpanded) _ = AnimateHotkeyDisclosureAsync(content, true);
            else content.Opacity = 0;
        };
    }

    private async Task AnimateHotkeyDisclosureAsync(FrameworkElement content, bool expanded)
    {
        var version = _hotkeyDisclosureVersions.GetValueOrDefault(content) + 1;
        _hotkeyDisclosureVersions[content] = version;
        var animationsEnabled = new UISettings().AnimationsEnabled;
        if (!animationsEnabled)
        {
            content.Opacity = expanded ? 1 : 0;
            return;
        }

        var from = expanded ? 0 : content.Opacity;
        var to = expanded ? 1 : 0;
        content.Opacity = from;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_closed || _hotkeyDisclosureVersions.GetValueOrDefault(content) != version) return;
            var progress = Math.Min(1,
                elapsed.Elapsed.TotalMilliseconds / MotionPresentation.PageDuration.TotalMilliseconds);
            content.Opacity = from + ((to - from) * MotionPresentation.EaseOut(progress));
            if (progress >= 1) return;
            await UiMotion.NextFrameAsync();
        } while (true);
    }

    private async void EditProfileHotkeyClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ProfileHotkeyBinding binding }) return;
        await NavigateToProfileHotkeyAsync(binding.ProfileId);
    }

    private async void ResolveProfileHotkeyClicked(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: Guid profileId })
            await NavigateToProfileHotkeyAsync(profileId, expandHotkey: true);
    }

    private string? ProfileNameForHotkey(Guid profileId) => _profilePresentation?.Profiles
        .FirstOrDefault(item => item.Preview.Profile.Id == profileId)?.Preview.Profile.Name;

    private async Task NavigateToProfileHotkeyAsync(Guid profileId, bool expandHotkey = false)
    {
        if (_hotkeys is null || _profiles is null) return;
        var profile = _profilePresentation?.Profiles
            .FirstOrDefault(item => item.Preview.Profile.Id == profileId)?.Preview.Profile;
        if (profile is null) return;
        var existing = HotkeyNavigation.ApplyBindingsForProfile(_hotkeys.Bindings, profileId).FirstOrDefault();
        var binding = existing;
        Guid? replacementOwnerId = null;
        var availability = existing is null
            ? HotkeyAvailability.Available
            : _hotkeys.Availability(existing.Id);
        var name = new TextBox
        {
            Text = profile.Name,
            PlaceholderText = "Profile name",
            MaxLength = 100
        };
        var nameSection = new Border
        {
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileEditorSectionStyle"],
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Text("Profile name", "DisplayCoreBodyStrongTextStyle"),
                    Text("Use a short name that is easy to spot in the tray and profile list.", "DisplayCoreMetadataTextStyle"),
                    name
                }
            }
        };
        var capture = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsTabStop = false,
            IsHitTestVisible = false,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreHotkeyCaptureButtonStyle"]
        };
        UpdateHotkeyCapture(capture, existing);
        var captureRow = new Grid { ColumnSpacing = 8 };
        captureRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        captureRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        captureRow.Children.Add(capture);
        var captureTrigger = CreateHotkeyCaptureTrigger();
        Grid.SetColumn(captureTrigger, 1);
        captureRow.Children.Add(captureTrigger);
        var remove = new Button
        {
            Content = "Remove",
            Visibility = HotkeyNavigation.HasShortcut(existing) ? Visibility.Visible : Visibility.Collapsed,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDangerButtonStyle"]
        };
        var replace = new Button
        {
            Content = "Replace assignment",
            Visibility = Visibility.Collapsed,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSecondaryButtonStyle"]
        };
        var retry = new Button
        {
            Content = "Try again",
            Visibility = Visibility.Collapsed,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSecondaryButtonStyle"]
        };
        ToolTipService.SetToolTip(remove, "Remove this profile's shortcut");
        ToolTipService.SetToolTip(replace, "Assign this shortcut to this profile instead");
        ToolTipService.SetToolTip(retry, "Check shortcut availability again");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { remove } };
        var hint = Text("This can be changed later.", "DisplayCoreMetadataTextStyle");
        hint.TextWrapping = TextWrapping.Wrap;
        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreDangerTextStyle"]
        };
        var errorRow = CreateHotkeyErrorRow(error);
        var issueTitle = Text(string.Empty, "DisplayCoreBodyStrongTextStyle");
        issueTitle.Visibility = Visibility.Collapsed;
        var hotkeyContent = new StackPanel { Spacing = 10, Padding = new Thickness(2, 6, 2, 2),
            Children =
            {
                Text("Apply this profile from anywhere.", "DisplayCoreMetadataTextStyle"),
                captureRow,
                actions,
                replace,
                retry,
                hint,
                issueTitle,
                errorRow
            } };
        var hotkey = new ProfileHotkeyDisclosure
        {
            Header = CreateHotkeyHeader(),
            IsExpanded = expandHotkey,
            DisclosureContent = hotkeyContent
        };
        ConfigureHotkeyDisclosure(hotkey, hotkeyContent);
        AutomationProperties.SetName(hotkey, "Profile hotkey editor");
        var hotkeySection = new Border
        {
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileHotkeySectionStyle"],
            Child = hotkey
        };
        var title = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                Text("Edit profile", "DisplayCoreSectionTitleTextStyle"),
                Text("Update the name and shortcut for this saved arrangement.", "DisplayCoreMetadataTextStyle")
            }
        };
        var closeEditor = new Button
        {
            Width = 36,
            Height = 36,
            Padding = new Thickness(8),
            Content = AppIcon("DisplayCoreCloseIconSource", 13),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreIconActionButtonStyle"]
        };
        AutomationProperties.SetName(closeEditor, "Close profile editor");
        ToolTipService.SetToolTip(closeEditor, "Close the profile editor without saving");
        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(title);
        Grid.SetColumn(closeEditor, 1);
        header.Children.Add(closeEditor);
        var cancel = new Button
        {
            Content = "Cancel",
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSecondaryButtonStyle"]
        };
        var save = new Button
        {
            Content = "Save changes",
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"]
        };
        ToolTipService.SetToolTip(cancel, "Close the profile editor without saving");
        ToolTipService.SetToolTip(save, "Save this profile's name and shortcut");
        var footerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancel, save }
        };
        var footer = new Border
        {
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreEditorFooterStyle"],
            Child = footerActions
        };
        var content = new StackPanel
        {
            Width = Math.Min(460, Math.Max(320, ShellContent.ActualWidth - 96)),
            Spacing = 16,
            Children = { header, nameSection, hotkeySection, footer }
        };
        var dialog = new ContentDialog
        {
            XamlRoot = ShellContent.XamlRoot,
            Content = content,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreProfileDialogStyle"]
        };
        var saveRequested = false;
        save.Click += (_, _) => { saveRequested = true; dialog.Hide(); };
        cancel.Click += (_, _) => dialog.Hide();
        closeEditor.Click += (_, _) => dialog.Hide();

        void PresentAvailability(HotkeyAvailability next, ProfileHotkeyBinding candidate,
            bool candidateChanged)
        {
            availability = next;
            replacementOwnerId = null;
            issueTitle.Text = HotkeyNavigation.AvailabilityTitle(next);
            issueTitle.Visibility = next.Kind == HotkeyAvailabilityKind.Available
                ? Visibility.Collapsed : Visibility.Visible;
            replace.Visibility = HotkeyNavigation.CanReplace(next)
                ? Visibility.Visible : Visibility.Collapsed;
            retry.Visibility = HotkeyNavigation.CanRetry(next)
                ? Visibility.Visible : Visibility.Collapsed;
            error.Text = HotkeyNavigation.AvailabilityMessage(candidate, next, ProfileNameForHotkey);
            errorRow.Visibility = string.IsNullOrWhiteSpace(error.Text)
                ? Visibility.Collapsed : Visibility.Visible;
            save.IsEnabled = !candidateChanged
                || next.Kind == HotkeyAvailabilityKind.Available;
        }

        async Task CheckCandidateAsync(ProfileHotkeyBinding candidate, bool candidateChanged)
        {
            save.IsEnabled = false;
            try
            {
                var result = await _hotkeys.CheckAvailabilityAsync(candidate, _lifetime.Token);
                PresentAvailability(result.Availability, candidate, candidateChanged);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception)
            {
                PresentAvailability(new(HotkeyAvailabilityKind.RegistrationFailure), candidate,
                    candidateChanged);
            }
        }

        if (expandHotkey && existing is not null
            && availability.Kind != HotkeyAvailabilityKind.Available)
            PresentAvailability(availability, existing, candidateChanged: false);
        if (expandHotkey)
            hotkey.Loaded += (_, _) =>
            {
                var target = HotkeyNavigation.CanReplace(availability) ? replace
                    : HotkeyNavigation.CanRetry(availability) ? retry : captureTrigger;
                target.Focus(FocusState.Programmatic);
            };
        var captureArmed = false;
        captureTrigger.Click += async (_, _) =>
        {
            captureArmed = !captureArmed;
            _hotkeys.IsCapturing = captureArmed;
            SetHotkeyCaptureArmed(capture, captureArmed);
            await SetHotkeyRecordVisualAsync(captureTrigger, captureArmed);
        };
        captureTrigger.LostFocus += async (_, _) =>
        {
            captureArmed = false;
            _hotkeys.IsCapturing = false;
            SetHotkeyCaptureArmed(capture, false);
            await SetHotkeyRecordVisualAsync(captureTrigger, false);
        };
        captureTrigger.PreviewKeyDown += async (_, args) =>
        {
            if (!captureArmed) return;
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                captureArmed = false;
                _hotkeys.IsCapturing = false;
                SetHotkeyCaptureArmed(capture, false);
                await SetHotkeyRecordVisualAsync(captureTrigger, false);
                return;
            }
            if (!TryCaptureHotkey(args, existing?.Id ?? Guid.NewGuid(), HotkeyAction.ApplyProfile,
                    profileId, out var captured))
            {
                if (args.Key is not (VirtualKey.Tab or VirtualKey.Escape))
                {
                    error.Text = "Use at least one modifier with a supported key.";
                    errorRow.Visibility = Visibility.Visible;
                }
                return;
            }
            binding = captured;
            UpdateHotkeyCapture(capture, captured);
            captureArmed = false;
            _hotkeys.IsCapturing = false;
            SetHotkeyCaptureArmed(capture, false);
            await SetHotkeyRecordVisualAsync(captureTrigger, false);
            error.Text = string.Empty;
            errorRow.Visibility = Visibility.Collapsed;
            await CheckCandidateAsync(captured, !Equals(captured, existing));
        };
        remove.Click += (_, _) =>
        {
            binding = null;
            replacementOwnerId = null;
            UpdateHotkeyCapture(capture, null);
            remove.Visibility = Visibility.Collapsed;
            replace.Visibility = Visibility.Collapsed;
            retry.Visibility = Visibility.Collapsed;
            issueTitle.Visibility = Visibility.Collapsed;
            save.IsEnabled = true;
            error.Text = string.Empty;
            errorRow.Visibility = Visibility.Collapsed;
        };
        replace.Click += (_, _) =>
        {
            if (availability is not { Kind: HotkeyAvailabilityKind.InternalConflict,
                    OwningBindingId: { } owner } || binding is null) return;
            replacementOwnerId = owner;
            save.IsEnabled = true;
            error.Text = $"Saving will move {HotkeyNavigation.Gesture(binding)} to this profile.";
            errorRow.Visibility = Visibility.Visible;
        };
        retry.Click += async (_, _) =>
        {
            if (binding is not null) await CheckCandidateAsync(binding, !Equals(binding, existing));
        };
        try
        {
            await dialog.ShowAsync();
            _hotkeys.IsCapturing = false;
            if (!saveRequested) return;

            var renamed = !string.Equals(profile.Name, name.Text.Trim(), StringComparison.Ordinal);
            if (renamed)
            {
                await _profiles.RenameAsync(profileId, name.Text, _lifetime.Token);
                ProfilesChanged?.Invoke(this, EventArgs.Empty);
            }
            if (binding is not null && !Equals(binding, existing))
            {
                var saved = replacementOwnerId is { } owner
                    ? await _hotkeys.ReplaceBindingAsync(binding, owner, _lifetime.Token)
                    : await _hotkeys.SetBindingAsync(binding, _lifetime.Token);
                if (!saved.Succeeded)
                {
                    ShowMessage(HotkeyNavigation.AvailabilityTitle(saved.Availability),
                        HotkeyNavigation.AvailabilityMessage(binding, saved.Availability,
                            ProfileNameForHotkey), InfoBarSeverity.Warning);
                    if (renamed) await ReloadProfilesAsync();
                    return;
                }
            }
            else if (binding is not null && replacementOwnerId is { } owner)
            {
                var saved = await _hotkeys.ReplaceBindingAsync(binding, owner, _lifetime.Token);
                if (!saved.Succeeded)
                {
                    ShowMessage(HotkeyNavigation.AvailabilityTitle(saved.Availability),
                        HotkeyNavigation.AvailabilityMessage(binding, saved.Availability,
                            ProfileNameForHotkey), InfoBarSeverity.Warning);
                    if (renamed) await ReloadProfilesAsync();
                    return;
                }
            }
            else if (binding is null && existing is not null)
                await _hotkeys.ClearBindingAsync(existing.Id, _lifetime.Token);
            if (renamed) await ReloadProfilesAsync();
            RefreshProfileHotkeyHosts();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_closed) ShowMessage("Profile wasn't saved",
                "DisplayCore couldn't update that profile.", InfoBarSeverity.Error);
        }
        finally { _hotkeys.IsCapturing = false; }
    }
    private async void NewProfileClicked(object sender, RoutedEventArgs args)
    {
        _creation.Open(_topology.Displays.Where(d => d.Identity is not null).Select(d => d.Identity!.Value));
        _newProfileDraftId = Guid.NewGuid();
        _newProfileHotkey = null;
        _newProfileHotkeyReplacementOwnerId = null;
        _newProfileHotkeyCaptureArmed = false;
        ProfileName.Text = ""; ProfileEditorError.Text = "";
        ProfileEditorError.Visibility = Visibility.Collapsed;
        ProfileDisplayChoices.Children.Clear();
        UpdateHotkeyCapture(NewProfileHotkeyCapture, null);
        SetHotkeyCaptureArmed(NewProfileHotkeyCapture, false);
        await SetHotkeyRecordVisualAsync(NewProfileHotkeyRecordButton, false, animate: false);
        SetNewProfileHotkeyError(string.Empty);
        ClearNewProfileHotkeyButton.Visibility = Visibility.Collapsed;
        NewProfileHotkeyExpander.IsExpanded = false;
        foreach (var display in _topology.Displays.Where(d => d.Identity is not null))
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var portrait = display.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
            var wallpaper = display.CurrentWallpaperAvailable
                && !new AccessibilitySettings().HighContrast
                ? WallpaperImageSourceCache.Get(display.CurrentWallpaperPath, 320)
                : null;
            content.Children.Add(MonitorPreviewVisual.Create(
                portrait ? 29 : 52,
                portrait ? 52 : 29,
                ResourceBrush("DisplayCoreDisplaySurfaceBrush"),
                ResourceBrush("DisplayCoreBorderBrush"),
                new Thickness(1),
                new CornerRadius(5),
                wallpaper));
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
    private async void NewProfileHotkeyRecordClicked(object sender, RoutedEventArgs args)
    {
        _newProfileHotkeyCaptureArmed = !_newProfileHotkeyCaptureArmed;
        if (_hotkeys is not null) _hotkeys.IsCapturing = _newProfileHotkeyCaptureArmed;
        SetHotkeyCaptureArmed(NewProfileHotkeyCapture, _newProfileHotkeyCaptureArmed);
        await SetHotkeyRecordVisualAsync(NewProfileHotkeyRecordButton, _newProfileHotkeyCaptureArmed);
    }
    private async void NewProfileHotkeyRecordBlurred(object sender, RoutedEventArgs args)
    {
        _newProfileHotkeyCaptureArmed = false;
        if (_hotkeys is not null) _hotkeys.IsCapturing = false;
        SetHotkeyCaptureArmed(NewProfileHotkeyCapture, false);
        await SetHotkeyRecordVisualAsync(NewProfileHotkeyRecordButton, false);
    }
    private void SetNewProfileHotkeyError(string message)
    {
        NewProfileHotkeyError.Text = message;
        NewProfileHotkeyErrorRow.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed : Visibility.Visible;
    }
    private void NewProfileHotkeyCaptureKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!_newProfileHotkeyCaptureArmed) return;
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            _newProfileHotkeyCaptureArmed = false;
            if (_hotkeys is not null) _hotkeys.IsCapturing = false;
            SetHotkeyCaptureArmed(NewProfileHotkeyCapture, false);
            _ = SetHotkeyRecordVisualAsync(NewProfileHotkeyRecordButton, false);
            return;
        }
        if (!TryCaptureHotkey(args, _newProfileHotkey?.Id ?? Guid.NewGuid(),
                HotkeyAction.ApplyProfile, _newProfileDraftId, out var binding))
        {
            if (args.Key is not (VirtualKey.Tab or VirtualKey.Escape))
                SetNewProfileHotkeyError("Use at least one modifier with a supported key.");
            return;
        }
        _newProfileHotkey = binding;
        _newProfileHotkeyReplacementOwnerId = null;
        UpdateHotkeyCapture(NewProfileHotkeyCapture, binding);
        _newProfileHotkeyCaptureArmed = false;
        if (_hotkeys is not null) _hotkeys.IsCapturing = false;
        SetHotkeyCaptureArmed(NewProfileHotkeyCapture, false);
        _ = SetHotkeyRecordVisualAsync(NewProfileHotkeyRecordButton, false);
        SetNewProfileHotkeyError(string.Empty);
        ClearNewProfileHotkeyButton.Visibility = Visibility.Visible;
    }
    private void ClearNewProfileHotkeyClicked(object sender, RoutedEventArgs args)
    {
        _newProfileHotkey = null;
        _newProfileHotkeyReplacementOwnerId = null;
        _newProfileHotkeyCaptureArmed = false;
        UpdateHotkeyCapture(NewProfileHotkeyCapture, null);
        SetHotkeyCaptureArmed(NewProfileHotkeyCapture, false);
        SetNewProfileHotkeyError(string.Empty);
        ClearNewProfileHotkeyButton.Visibility = Visibility.Collapsed;
    }
    private async void CancelProfileClicked(object sender, RoutedEventArgs args) { if (!_creatingProfile) await CloseProfileEditorAsync(); }
    private async Task CloseProfileEditorAsync()
    {
        if (_hotkeys is not null) _hotkeys.IsCapturing = false;
        _newProfileHotkey = null;
        _newProfileHotkeyReplacementOwnerId = null;
        _newProfileHotkeyCaptureArmed = false;
        _creation.Close();
        await SetDrawerAsync(ProfileDrawer, ProfileListHost, ProfileBody, ProfileListColumn, ProfileDrawerColumn, false);
        NewProfileButton.Focus(FocusState.Programmatic);
    }
    private async void SaveProfileClicked(object sender, RoutedEventArgs args)
    {
        if (_profiles is null || _creatingProfile) return;
        _creatingProfile = true; CreateProfileButton.IsEnabled = false;
        Guid? createdProfileId = null;
        Guid[] previousProfileIds = _profilePresentation?.Profiles
            .Select(item => item.Preview.Profile.Id).ToArray() ?? [];
        try
        {
            if (_newProfileHotkey is { } pending && _hotkeys is not null)
            {
                while (true)
                {
                    var availability = await _hotkeys.CheckAvailabilityAsync(pending, _lifetime.Token);
                    if (availability.Succeeded) break;
                    var choice = await ResolveNewProfileHotkeyAvailabilityAsync(
                        pending, availability.Availability);
                    if (choice == NewProfileHotkeyChoice.Retry) continue;
                    if (choice == NewProfileHotkeyChoice.Replace
                        && availability.Availability.OwningBindingId is { } owner)
                    {
                        _newProfileHotkeyReplacementOwnerId = owner;
                        break;
                    }
                    NewProfileHotkeyExpander.IsExpanded = true;
                    NewProfileHotkeyRecordButton.Focus(FocusState.Programmatic);
                    return;
                }
            }
            _creation.Name = ProfileName.Text;
            var profile = await _profiles.CaptureSelectedAsync(
                _creation.Name, _creation.Selected.ToHashSet(), _lifetime.Token);
            createdProfileId = profile.Id;
            if (_newProfileHotkey is { } captured && _hotkeys is not null)
            {
                await _hotkeys.RefreshProfilesAsync(previousProfileIds.Append(profile.Id), _lifetime.Token);
                var binding = captured with { ProfileId = profile.Id, Action = HotkeyAction.ApplyProfile };
                var saved = _newProfileHotkeyReplacementOwnerId is { } owner
                    ? await _hotkeys.ReplaceBindingAsync(binding, owner, _lifetime.Token)
                    : await _hotkeys.SetBindingAsync(binding, _lifetime.Token);
                if (!saved.Succeeded)
                {
                    await RollBackNewProfileAsync(profile.Id, previousProfileIds);
                    createdProfileId = null;
                    NewProfileHotkeyExpander.IsExpanded = true;
                    SetNewProfileHotkeyError(HotkeyNavigation.AvailabilityMessage(
                        binding, saved.Availability, ProfileNameForHotkey));
                    return;
                }
            }
            ProfilesChanged?.Invoke(this, EventArgs.Empty); await ReloadProfilesAsync(); await CloseProfileEditorAsync();
        }
        catch (DuplicateDisplayProfileException duplicate)
        {
            if (!_closed) ShowMessage("Profile already exists", duplicate.Message, InfoBarSeverity.Informational);
        }
        catch (Exception)
        {
            if (createdProfileId is { } profileId && _newProfileHotkey is not null)
                await RollBackNewProfileAsync(profileId, previousProfileIds);
            if (!_closed)
            {
                ProfileEditorError.Text = "The profile couldn't be created.";
                ProfileEditorError.Visibility = Visibility.Visible;
            }
        }
        finally { _creatingProfile = false; if (!_closed) CreateProfileButton.IsEnabled = true; }
    }

    private enum NewProfileHotkeyChoice { Change, Retry, Replace, Cancel }

    private async Task<NewProfileHotkeyChoice> ResolveNewProfileHotkeyAvailabilityAsync(
        ProfileHotkeyBinding binding, HotkeyAvailability availability)
    {
        SetNewProfileHotkeyError(HotkeyNavigation.AvailabilityMessage(
            binding, availability, ProfileNameForHotkey));
        var internalConflict = HotkeyNavigation.CanReplace(availability);
        var retryable = HotkeyNavigation.CanRetry(availability);
        var dialog = new ContentDialog
        {
            XamlRoot = ShellContent.XamlRoot,
            RequestedTheme = PrimaryNavigation.ActualTheme,
            Title = HotkeyNavigation.AvailabilityTitle(availability),
            Content = NewProfileHotkeyError.Text,
            PrimaryButtonText = internalConflict ? "Replace assignment"
                : retryable ? "Try again" : "Change shortcut",
            SecondaryButtonText = internalConflict ? "Change shortcut"
                : retryable ? "Try another shortcut" : string.Empty,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary when internalConflict => NewProfileHotkeyChoice.Replace,
            ContentDialogResult.Primary when retryable => NewProfileHotkeyChoice.Retry,
            ContentDialogResult.Primary => NewProfileHotkeyChoice.Change,
            ContentDialogResult.Secondary => NewProfileHotkeyChoice.Change,
            _ => NewProfileHotkeyChoice.Cancel
        };
    }

    private async Task RollBackNewProfileAsync(Guid profileId, IReadOnlyCollection<Guid> previousProfileIds)
    {
        if (_profiles is null) return;
        try
        {
            await _profiles.DeleteAsync(profileId, _lifetime.Token);
            if (_hotkeys is not null)
                await _hotkeys.RefreshProfilesAsync(previousProfileIds, _lifetime.Token);
            await ReloadProfilesAsync();
        }
        catch (Exception)
        {
            if (!_closed)
            {
                ProfileEditorError.Text =
                    "The shortcut couldn't be registered and the new profile may need review.";
                ProfileEditorError.Visibility = Visibility.Visible;
            }
        }
    }
    private async Task SetDrawerAsync(Border drawer, FrameworkElement list, Grid body,
        ColumnDefinition listColumn, ColumnDefinition drawerColumn, bool open, bool animate = true)
    {
        var version = _drawerVersions.GetValueOrDefault(drawer) + 1; _drawerVersions[drawer] = version;
        var availableWidth = body.ActualWidth > 0 ? body.ActualWidth : ShellContent.ActualWidth;
        var narrow = DrawerPresentation.UsesOverlay(availableWidth);
        drawer.Margin = new Thickness(ProfilesListLayout.EditorGap, 0, 0, 0);
        drawer.Visibility = Visibility.Visible;
        Grid.SetColumn(drawer, narrow ? 0 : 1);
        Grid.SetColumnSpan(drawer, narrow ? 2 : 1);
        drawer.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        drawer.Width = narrow ? DrawerPresentation.OverlayWidth(availableWidth) : double.NaN;
        list.Visibility = Visibility.Visible;
        var transform = drawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        drawer.RenderTransform = transform;
        var from = drawerColumn.Width.IsStar ? drawerColumn.Width.Value : 0;
        var to = open && !narrow ? ProfilesListLayout.EditorShare : 0;
        var besideEditor = open && !narrow;
        var targetList = ProfilesListLayout.Measure(availableWidth, to, alignLeft: besideEditor);
        var fromWidth = list.ActualWidth > 0 ? list.ActualWidth : targetList.Width;
        var fromLeft = list.HorizontalAlignment == HorizontalAlignment.Center
            ? ProfilesListLayout.Measure(availableWidth, from, false).Left : list.Margin.Left;
        // Animate width and centering together; changing alignment alone would jump.
        list.MaxWidth = double.PositiveInfinity;
        list.HorizontalAlignment = HorizontalAlignment.Left;
        var useMotion = animate && new UISettings().AnimationsEnabled;
        var duration = MotionPresentation.PageDuration;
        var start = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_closed || _drawerVersions[drawer] != version) return;
            var progress = !useMotion ? 1 : Math.Min(1, start.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
            var eased = MotionPresentation.EaseInOut(progress);
            var fraction = from + (to - from) * eased;
            drawerColumn.Width = fraction <= 0 ? new GridLength(0) : new GridLength(fraction, GridUnitType.Star);
            listColumn.Width = new GridLength(1 - fraction, GridUnitType.Star);
            list.Width = fromWidth + (targetList.Width - fromWidth) * eased;
            list.Margin = new Thickness(fromLeft + (targetList.Left - fromLeft) * eased, 0, 0, 0);
            transform.X = open ? (1 - eased) * 24 : eased * 24;
            drawer.Opacity = open ? eased : 1 - eased;
            if (progress >= 1) break;
            await UiMotion.NextFrameAsync();
        } while (true);
        drawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        drawer.Opacity = 1; transform.X = 0;
        list.Width = targetList.Width;
        list.Margin = new Thickness(0);
        list.MaxWidth = ProfilesListLayout.MaximumWidth;
        list.HorizontalAlignment = besideEditor ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        if (!open) drawer.Width = double.NaN;
    }
    private void ProfilesPageSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // A compact list must not shrink the workspace used to decide whether
        // the editor fits beside it or needs to overlay it on a narrow window.
        ProfileBody.Width = Math.Min(1320, Math.Max(0, args.NewSize.Width));
    }

    private void DrawerSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_ready) return;
        if (ReferenceEquals(sender, ProfileBody)) _ = SetDrawerAsync(ProfileDrawer, ProfileListHost, ProfileBody, ProfileListColumn, ProfileDrawerColumn, _creation.IsOpen, animate: false);
    }

    private Border CreateHotkeyIssue(string label, string description)
    {
        var pill = new Border
        {
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreIssuePillStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = label,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreIssueTextStyle"]
            }
        };
        AutomationProperties.SetName(pill, description);
        ToolTipService.SetToolTip(pill, description);
        return pill;
    }

    private static bool TryCaptureHotkey(KeyRoutedEventArgs args, Guid id, HotkeyAction action,
        Guid profileId, out ProfileHotkeyBinding binding)
    {
        binding = new(profileId, HotkeyModifiers.None, 0) { Id = id, Action = action };
        if (args.Key is VirtualKey.Tab or VirtualKey.Escape) return false;
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        var modifiers = HotkeyModifiers.None;
        if (Down(VirtualKey.Control)) modifiers |= HotkeyModifiers.Control;
        if (Down(VirtualKey.Menu)) modifiers |= HotkeyModifiers.Alt;
        if (Down(VirtualKey.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) modifiers |= HotkeyModifiers.Windows;
        args.Handled = true;
        var candidate = new ProfileHotkeyBinding(profileId, modifiers, (uint)args.Key)
            { Id = id, Action = action };
        try { HotkeyService.Validate(candidate); binding = candidate; return true; }
        catch (HotkeyConfigurationException) { return false; }
    }
}
