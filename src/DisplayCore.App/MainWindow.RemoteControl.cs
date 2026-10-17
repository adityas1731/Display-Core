using DisplayCore.Remote;
using DisplayCore.Application.Remote;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Extensions.Logging;
using QRCoder;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace DisplayCore.App;

public sealed partial class MainWindow
{
    private RemoteControlController? _remote;
    private bool _updatingRemote, _configuringRemote, _pairDialogOpen;
    private Guid _remotePreferencesId;
    public void ConfigureRemoteControl(RemoteControlController remote)
    {
        _remote = remote;
        remote.Changed += RemoteChanged;
        ReallyClosed += (_, _) => remote.Changed -= RemoteChanged;
        RenderRemoteControl();
    }
    private void RemoteChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    { if (!_closed) RenderRemoteControl(); });

    private void RenderRemoteControl()
    {
        if (_remote is not { } remote) return;
        _updatingRemote = true;
        try
        {
            var preferences = remote.Authority.Preferences;
            var selected = (RemoteNetworkCombo.SelectedItem as RemoteLanInterface)?.SelectionKey;
            RemoteNetworkCombo.ItemsSource = remote.Interfaces;
            RemoteNetworkCombo.SelectedItem = remote.Interfaces.FirstOrDefault(n => n.SelectionKey == selected)
                ?? remote.Interfaces.FirstOrDefault(n => n.SelectionKey == remote.SuggestedSelection);
            RemoteEnabledToggle.IsOn = remote.RequestedEnabled;
            RemoteEnabledToggle.IsEnabled = !_configuringRemote;
            RemoteNetworkCombo.IsEnabled = remote.Address is null && !_configuringRemote;
            RemotePortBox.IsEnabled = remote.Address is null && !_configuringRemote;
            if (remote.Address is not null || _remotePreferencesId != preferences.ServerId)
                RemotePortBox.Value = preferences.Port;
            _remotePreferencesId = preferences.ServerId;
            RemoteStatus.Text = remote.Address is not null ? "Running" : remote.Status;
            RemoteStatusDot.Opacity = remote.Address is not null ? 1 : .35;
            RemoteNetworkHelp.Text = remote.NetworkExplanation ?? (remote.Interfaces.Count > 1 && RemoteNetworkCombo.SelectedItem is null
                ? "Select the intended private LAN address. DisplayCore will not guess between networks."
                : "Only trusted Private physical Wi-Fi and Ethernet networks are listed.");
            var retryContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            retryContent.Children.Add(new FontIcon { Glyph = "\uE72C", FontSize = 15 });
            retryContent.Children.Add(new TextBlock { Text = remote.RequestedEnabled ? "Retry / Rediscover network" : "Rediscover network" });
            RemoteRetryButton.Content = retryContent;
            RemoteRetryButton.IsEnabled = !_configuringRemote;
            RemoteAddress.Text = remote.Address ?? "No listener is running.";
            RemoteDiscoveryStatus.Text = remote.DiscoveryStatus ?? "";
            RemoteFallbackAddress.Text = remote.FallbackAddress ?? "Unavailable";
            RemoteFallbackCopyButton.IsEnabled = remote.FallbackAddress is not null;
            RemoteCopyButton.IsEnabled = RemoteOpenButton.IsEnabled = remote.Address is not null;
            RemotePairButton.IsEnabled = remote.Address is not null && !_pairDialogOpen;
            // Retain revocation records for authentication, but do not show them as paired devices.
            var pairedDevices = preferences.Devices.Where(d => !d.Revoked).OrderByDescending(d => d.CreatedAt).ToArray();
            RemoteRevokeAllButton.IsEnabled = pairedDevices.Length > 0;
            RemoteDeviceList.Children.Clear();
            if (pairedDevices.Length == 0)
                RemoteDeviceList.Children.Add(RemoteText("No devices paired. Only explicitly paired devices can see or apply profiles."));
            foreach (var device in pairedDevices)
            {
                var row = new Grid { ColumnSpacing = 14 };
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var mobile = device.Browser.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
                    || device.Browser.Contains("Android", StringComparison.OrdinalIgnoreCase)
                    || device.Browser.Contains("iPad", StringComparison.OrdinalIgnoreCase);
                row.Children.Add(new FontIcon { Glyph = mobile ? "\uE8EA" : "\uE770",
                    FontSize = 22, VerticalAlignment = VerticalAlignment.Center });
                var details = new StackPanel { Spacing = 4 };
                details.Children.Add(new TextBlock { Text = device.Name, TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreBodyStrongTextStyle"] });
                var state = device.ExpiresAt <= DateTimeOffset.UtcNow ? "Expired" : "Paired";
                if (!string.IsNullOrEmpty(device.Browser)) details.Children.Add(RemoteText(device.Browser));
                details.Children.Add(RemoteText($"{state} · {device.CreatedAt.ToLocalTime():g}"));
                details.Children.Add(RemoteText($"Last seen {device.LastSeenAt.ToLocalTime():g}"));
                Grid.SetColumn(details, 1); row.Children.Add(details);
                var revoke = new Button { Content = "Revoke", VerticalAlignment = VerticalAlignment.Center,
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreSecondaryButtonStyle"] };
                ToolTipService.SetToolTip(revoke, "Remove this device's access immediately");
                revoke.Click += async (_, _) => await RevokeRemoteDeviceAsync(device.Id);
                Grid.SetColumn(revoke, 2); row.Children.Add(revoke);
                if (RemoteDeviceList.Children.Count > 0)
                    RemoteDeviceList.Children.Add(new Border {
                        Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreRemoteDividerStyle"] });
                RemoteDeviceList.Children.Add(row);
            }
        }
        finally { _updatingRemote = false; }
    }
    private static TextBlock RemoteText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCoreMetadataTextStyle"] };

    private void RemoteLayoutSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // Use available content width, not maximized-window size or a startup-only breakpoint.
        var compact = args.NewSize.Width < 680;
        RemotePortColumn.Width = compact ? new GridLength(0) : new GridLength(170);
        Grid.SetColumn(RemotePortBox, compact ? 0 : 1); Grid.SetRow(RemotePortBox, compact ? 1 : 0);
        RemoteFallbackColumn.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(RemoteFallbackField, compact ? 0 : 1); Grid.SetRow(RemoteFallbackField, compact ? 1 : 0);
        var narrowActions = args.NewSize.Width < 520;
        Grid.SetColumn(RemoteOpenButton, narrowActions ? 0 : 1); Grid.SetRow(RemoteOpenButton, narrowActions ? 1 : 0);
        Grid.SetColumn(RemoteRevokeAllButton, narrowActions ? 0 : 1); Grid.SetRow(RemoteRevokeAllButton, narrowActions ? 1 : 0);
    }
    private void RemotePageClicked(object sender, RoutedEventArgs args) => Navigate("RemoteControl");

    private async void RemoteEnabledChanged(object sender, RoutedEventArgs args)
        => await ConfigureRemoteFromUiAsync(RemoteEnabledToggle.IsOn, false);

    private async void RemoteRetryClicked(object sender, RoutedEventArgs args)
        => await ConfigureRemoteFromUiAsync(_remote?.RequestedEnabled == true, true);

    private async Task ConfigureRemoteFromUiAsync(bool enabled, bool retry)
    {
        if (_updatingRemote || _configuringRemote || _remote is null) return;
        _configuringRemote = true;
        RemoteEnabledToggle.IsEnabled = false;
        try
        {
            var port = enabled ? RemotePortBox.Value : _remote.Authority.Preferences.Port;
            if (!double.IsFinite(port) || port != Math.Floor(port) || port is < 1024 or > 65535)
                throw RemoteStartupFailure.Create("InvalidPort").Exception();
            var selection = (RemoteNetworkCombo.SelectedItem as RemoteLanInterface)?.SelectionKey;
            if (retry) await _remote.RetryAsync(selection, (int)port);
            else await _remote.ConfigureAsync(enabled, selection, (int)port);
            if (_remote.Failure is { } failure) ShowMessage("Remote Control unavailable", failure.Message, InfoBarSeverity.Warning);
        }
        catch (Exception exception)
        {
            var failure = exception is RemoteControlException { Reason: not null } typed
                ? new RemoteStartupFailure(typed.Reason, typed.Message) : RemoteStartupFailure.From(exception, _remote.Authority.Preferences.Port);
            _logger.LogWarning("REMOTE configuration_failed reason={Reason} type={ErrorType}", failure.Reason, exception.GetType().Name);
            ShowMessage("Remote Control unavailable", failure.Message, InfoBarSeverity.Warning);
        }
        finally { _configuringRemote = false; RenderRemoteControl(); }
    }
    private async void RemoteOpenClicked(object sender, RoutedEventArgs args)
    {
        if (_remote?.Address is { } address)
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri(address)); }
            catch { ShowMessage("Couldn't open Remote Control", "Copy the address into your browser.", InfoBarSeverity.Warning); }
        }
    }
    private void RemoteCopyClicked(object sender, RoutedEventArgs args)
    {
        if (_remote?.Address is not { } address) return;
        try { var data = new DataPackage(); data.SetText(address); Clipboard.SetContent(data); }
        catch { ShowMessage("Couldn't copy address", "Select and copy the address above.", InfoBarSeverity.Warning); }
    }
    private void RemoteFallbackCopyClicked(object sender, RoutedEventArgs args)
    {
        if (_remote?.FallbackAddress is not { } address) return;
        try { var data = new DataPackage(); data.SetText(address); Clipboard.SetContent(data); }
        catch { ShowMessage("Couldn't copy address", "Select and copy the fallback address above.", InfoBarSeverity.Warning); }
    }
    private async Task RevokeRemoteDeviceAsync(Guid? id)
    {
        if (_remote is null) return;
        try { await _remote.RevokeAsync(id); }
        catch { ShowMessage("Revocation wasn't saved", "Remote Control is offline. Check Diagnostics before enabling it again.", InfoBarSeverity.Error); }
        RenderRemoteControl();
    }
    private async void RemoteRevokeAllClicked(object sender, RoutedEventArgs args)
    {
        if (await ConfirmAsync("Revoke all paired devices?", "Every paired browser will lose access and must be paired again on this PC.", "Revoke all"))
            await RevokeRemoteDeviceAsync(null);
    }
    private async void RemotePairClicked(object sender, RoutedEventArgs args)
    {
        if (_pairDialogOpen || _remote is not { } remote || remote.Address is null) return;
        _pairDialogOpen = true; RenderRemoteControl();
        ContentDialog? dialog = null;
        EventHandler? echoChanged = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        try
        {
            var pairing = await remote.StartPairingAsync();
            // Share the primary Copy/Open origin. The QR contains no pairing secret.
            using var qr = QRCodeGenerator.GenerateQrCode(remote.PairingUrl(pairing), QRCodeGenerator.ECCLevel.Q);
            using var png = new PngByteQRCode(qr);
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            { writer.WriteBytes(png.GetGraphic(8)); await writer.StoreAsync(); await writer.FlushAsync(); }
            stream.Seek(0);
            var bitmap = new BitmapImage(); await bitmap.SetSourceAsync(stream);
            var image = new Image { Source = bitmap, Width = 220, Height = 220, HorizontalAlignment = HorizontalAlignment.Center };
            var expiry = RemoteText("Expires in 60 seconds");
            var approval = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
            Guid? displayedApprovalId = null;
            var requester = RemoteText("");
            var echoStatus = RemoteText("Waiting for approval on your phone…");
            // Use the actual Settings action style, including its native interaction states.
            var approve = new Button { Content = "Confirm connection", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = RemotePairButton.Style };
            var reject = new Button { Content = "Reject", HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DisplayCorePairingRejectButtonStyle"] };
            var actions = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 0) };
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actions.Children.Add(approve); Grid.SetColumn(reject, 1); actions.Children.Add(reject);
            approval.Children.Add(requester); approval.Children.Add(echoStatus); approval.Children.Add(actions);
            reject.Click += (_, _) => dialog?.Hide();
            approve.Click += async (_, _) =>
            {
                approve.IsEnabled = false;
                if (displayedApprovalId is not { } id) return;
                try
                {
                    if (await remote.Authority.ApprovePairingAsync(id))
                        echoStatus.Text = "Connecting…";
                }
                catch { requester.Text = "Approval failed. Cancel and try again."; }
            };
            var content = new StackPanel { Spacing = 12, MaxWidth = 360 };
            var instructions = RemoteText("Scan the QR, then enter a device name and this code on your phone.");
            content.Children.Add(instructions);
            content.Children.Add(image);
            var pin = new TextBlock { Text = pairing.Code[..3] + " " + pairing.Code[3..], FontSize = 28,
                HorizontalAlignment = HorizontalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            content.Children.Add(pin);
            content.Children.Add(expiry);
            content.Children.Add(approval);
            dialog = new ContentDialog { XamlRoot = ShellContent.XamlRoot, RequestedTheme = PrimaryNavigation.ActualTheme,
                Title = "Pair a device", Content = content, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            dialog.Resources["ContentDialogBackground"] = ResourceBrush("DisplayCoreSurfaceBrush");
            dialog.Resources["ContentDialogTopOverlay"] = ResourceBrush("DisplayCoreSurfaceBrush");
            void RenderEcho()
            {
                if (!_pairDialogOpen) return;
                if (remote.Authority.Pairing is null || _closed) { dialog.Hide(); return; }
                if (remote.Authority.PendingApproval is not { } pending) return;
                displayedApprovalId = pending.Id;
                image.Visibility = pin.Visibility = Visibility.Collapsed; approval.Visibility = Visibility.Visible;
                // Keep both actions together. The dialog stays open after Confirm
                // until the same live admission is claimed or cancelled.
                dialog.Title = "Connection request"; dialog.CloseButtonText = "";
                dialog.DefaultButton = ContentDialogButton.None;
                instructions.Text = pending.Name;
                instructions.FontSize = 18;
                instructions.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                instructions.Foreground = ResourceBrush("DisplayCoreTextPrimaryBrush");
                requester.Text = pending.Browser;
                approve.IsEnabled = pending.Echo.MobileApproved && !pending.Echo.DesktopApproved;
                echoStatus.Text = !pending.Echo.MobileApproved ? "Waiting for the slide on your phone…"
                    : pending.Echo.DesktopApproved ? "Connecting…"
                    : "✓ Connection request received\nConfirm this connection?";
            }
            echoChanged = (_, _) => DispatcherQueue.TryEnqueue(RenderEcho);
            remote.Authority.PairingChanged += echoChanged;
            timer.Tick += async (_, _) =>
            {
                await remote.Authority.ExpirePairingAsync();
                if (remote.Authority.Pairing is null || _closed) { image.Source = null; dialog.Hide(); }
                else
                {
                    expiry.Text = $"Expires in {Math.Max(0, (int)Math.Ceiling((pairing.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds))} seconds";
                    RenderEcho();
                }
            };
            timer.Start(); await dialog.ShowAsync(); image.Source = null;
        }
        catch (Exception exception)
        {
            _logger.LogWarning("REMOTE pairing_surface_failed type={ErrorType}", exception.GetType().Name);
            ShowMessage("Pairing unavailable", "Enable Remote Control on a private LAN before pairing a device.", InfoBarSeverity.Warning);
        }
        finally
        {
            if (echoChanged is not null) remote.Authority.PairingChanged -= echoChanged;
            timer.Stop(); dialog?.Hide(); await remote.Authority.CancelPairingAsync();
            _pairDialogOpen = false; if (!_closed) RenderRemoteControl();
        }
    }
}
