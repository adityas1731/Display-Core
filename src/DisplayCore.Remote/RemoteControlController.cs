using DisplayCore.Application.Remote;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DisplayCore.Application.Diagnostics;

namespace DisplayCore.Remote;

/// <summary>Desktop-only lifecycle, network selection and device management; not exposed by HTTP routing.</summary>
public sealed class RemoteControlController(RemoteAuthority authority, IRemoteListener server,
    IRemoteNetworkCatalog networks, ILogger<RemoteControlController>? logger = null,
    IRemoteDiscovery? discovery = null, TimeProvider? timeProvider = null) : IAsyncDisposable
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly RemoteDiscoverySupervisor _discoverySupervisor = new();
    private readonly ILogger _logger = FailureIsolatedLogger.Wrap(logger);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _watch;
    private int _disposed;
    private int _initialized;
    private bool _healthRecoveryBlocked;
    private int _configurationPending;
    private RemoteLanInterface? _bound;
    private RemoteLanInterface? _lastAdvertised;
    private DateTimeOffset _nextDiscoveryAttempt;
    public RemoteAuthority Authority => authority;
    public IReadOnlyList<RemoteRequestObservation> RecentRequests => server.RecentRequests;
    public string? Hostname => discovery is null ? null : authority.Preferences.LocalHostname
        ?? RemoteHostname.For(authority.Preferences.ServerId);
    public string? FallbackAddress => server.Address;
    public bool HostnameAdvertised { get; private set; }
    public string? DiscoveryStatus { get; private set; }
    public string? LocalHostnameAddress => server.Running && HostnameAdvertised
        ? $"http://{Hostname}:{authority.Preferences.Port}" : null;
    // Keep the browser host stable across DHCP while discovery is available.
    public string? Address => LocalHostnameAddress ?? server.Address;
    public string PairingUrl(DesktopPairing pairing) => RemoteHostname.PairingUrl(
        Address ?? throw new RemoteControlException("Remote Control must be listening before pairing."), pairing);
    public string Status { get; private set; } = "Off";
    public bool RequestedEnabled { get; private set; }
    public RemoteStartupFailure? Failure { get; private set; }
    public string? SuggestedSelection => authority.Preferences.InterfaceId is { } id
        ? SelectCurrentAddress(id)?.SelectionKey
        : Interfaces.Count == 1 ? Interfaces[0].SelectionKey : null;
    public string? NetworkExplanation => Interfaces.Count == 0 ? UnavailableNetwork().Message : null;
    public IReadOnlyList<RemoteLanInterface> Interfaces { get; private set; } = [];
    public event EventHandler? Changed;
    public async Task InitializeAsync()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _initialized, 1) != 0) return;
        try { await authority.LoadAsync(_lifetime.Token); RequestedEnabled = authority.Preferences.Enabled; await ReconcileAsync(_lifetime.Token); }
        catch (Exception exception)
        {
            SetFailure(RemoteStartupFailure.Create("SettingsUnavailable"));
            _logger.LogError("REMOTE settings_unavailable type={ErrorType}", exception.GetType().Name);
        }
        _watch = WatchAsync();
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public async Task ConfigureAsync(bool enabled, string? selection, int port)
    {
        Interlocked.Increment(ref _configurationPending);
        server.DenyNewRequests();
        try { await _gate.WaitAsync(_lifetime.Token); }
        catch { Interlocked.Decrement(ref _configurationPending); throw; }
        try
        {
            // Stop first, so changing settings, disabling, or failed persistence cannot leave an old listener accepting.
            await StopListenerAsync(); _bound = null; RequestedEnabled = enabled; Failure = null;
            Status = enabled ? "Starting Remote Control…" : "Off"; Changed?.Invoke(this, EventArgs.Empty);
            if (!enabled)
            {
                // Persist Off before discovery. A failed scan or save must never let the watcher restore the old On intent.
                await authority.ConfigureAsync(false, authority.Preferences.InterfaceId, authority.Preferences.Port, _lifetime.Token);
                Interfaces = (await networks.GetAsync(_lifetime.Token)).Where(n => n.IsEligible).ToArray();
                return;
            }
            Interfaces = (await networks.GetAsync(_lifetime.Token)).Where(n => n.IsEligible).ToArray();
            if (port is < 1024 or > 65535) throw RemoteStartupFailure.Create("InvalidPort").Exception();
            var candidate = enabled ? ResolveSelection(selection) : null;
            await authority.ConfigureAsync(enabled, candidate?.Id ?? authority.Preferences.InterfaceId, port,
                _lifetime.Token, candidate?.Address.ToString());
            if (enabled) await StartCore(candidate!, port);
            else Status = "Off";
        }
        catch (Exception exception)
        {
            SetFailure(exception is RemoteControlException { Reason: not null } typed
                ? new(typed.Reason, typed.Message) : RemoteStartupFailure.From(exception, port), port);
            throw;
        }
        finally { _gate.Release(); Interlocked.Decrement(ref _configurationPending); Changed?.Invoke(this, EventArgs.Empty); }
    }
    public Task RetryAsync(string? selection, int port) => ConfigureAsync(RequestedEnabled, selection, port);
    private RemoteLanInterface? SelectCurrentAddress(string id)
    {
        var matches = Interfaces.Where(n => n.Id == id).ToArray();
        return matches.Length == 1 ? matches[0]
            : matches.SingleOrDefault(n => n.Address.ToString() == authority.Preferences.SelectedAddress);
    }
    private RemoteLanInterface ResolveSelection(string? selection)
    {
        if (networks.DiscoveryFailure is not null) throw RemoteStartupFailure.Create("NetworkDiscoveryFailed").Exception();
        var exact = Interfaces.SingleOrDefault(n => n.SelectionKey == selection);
        if (exact is not null) return exact;
        // A DHCP change on the same known adapter is safe only when its current address is unambiguous.
        var id = selection is not null ? selection[..Math.Max(0, selection.LastIndexOf('/'))] : authority.Preferences.InterfaceId;
        if (id is not null)
        {
            var current = SelectCurrentAddress(id);
            if (current is not null) return current;
            var rejected = networks.Candidates.FirstOrDefault(n => n.Id == id && n.Rejection == "NetworkCategoryPublic");
            if (rejected is not null) throw RemoteStartupFailure.Create("NetworkCategoryPublic", network: rejected.Name).Exception();
            throw RemoteStartupFailure.Create(Interfaces.Any(n => n.Id == id) ? "SelectedAddressUnavailable" : "SelectedInterfaceMissing").Exception();
        }
        if (Interfaces.Count == 1) return Interfaces[0];
        throw (Interfaces.Count == 0 ? UnavailableNetwork() : RemoteStartupFailure.Create("SelectionRequired")).Exception();
    }
    private RemoteStartupFailure UnavailableNetwork()
    {
        if (networks.DiscoveryFailure is not null) return RemoteStartupFailure.Create("NetworkDiscoveryFailed");
        var publicLan = networks.Candidates.FirstOrDefault(n => n.Rejection == "NetworkCategoryPublic");
        return publicLan is not null ? RemoteStartupFailure.Create("NetworkCategoryPublic", network: publicLan.Name)
            : RemoteStartupFailure.Create("NoEligiblePrivateLanAddress");
    }
    private void SetFailure(RemoteStartupFailure failure, int? port = null)
    {
        var changed = Failure != failure;
        Failure = failure; Status = "Unavailable · " + failure.Message;
        if (changed) _logger.LogWarning("REMOTE configuration_invalid reason={Reason} port={Port}", failure.Reason, port ?? authority.Preferences.Port);
    }
    internal async Task ReconcileAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Volatile.Read(ref _configurationPending) != 0) return;
            Interfaces = (await networks.GetAsync(ct)).Where(n => n.IsEligible).ToArray();
            if (!RequestedEnabled || !authority.Preferences.Enabled)
            {
                await StopListenerAsync(ct); _bound = null;
                if (!RequestedEnabled) { Status = "Off"; Failure = null; }
                return;
            }
            // More than one eligible address on the selected adapter is also ambiguous. Never guess or switch adapters.
            if (authority.Preferences.InterfaceId is null)
            {
                await StopListenerAsync(ct); _bound = null;
                SetFailure(Interfaces.Count == 0 ? UnavailableNetwork() : RemoteStartupFailure.Create("SelectionRequired")); return;
            }
            RemoteLanInterface? candidate;
            try { candidate = ResolveSelection(null); }
            catch (RemoteControlException exception)
            {
                await StopListenerAsync(ct); _bound = null;
                SetFailure(new(exception.Reason!, exception.Message)); return;
            }
            if (candidate is null)
            {
                await StopListenerAsync(ct); _bound = null;
                SetFailure(UnavailableNetwork()); return;
            }
            if (_bound != candidate || !server.Running)
            {
                await StopListenerAsync(ct); _bound = null;
                if (candidate.Address.ToString() != authority.Preferences.SelectedAddress)
                    await authority.ConfigureAsync(true, candidate.Id, authority.Preferences.Port, ct, candidate.Address.ToString());
                await StartCore(candidate, authority.Preferences.Port);
            }
            else if (discovery is not null)
            {
                if ((HostnameAdvertised || _healthRecoveryBlocked) && _discoverySupervisor.NetworkChanged(discovery.NetworkGeneration))
                {
                    _healthRecoveryBlocked = false;
                    _logger.LogInformation("REMOTE mdns_recover reason=NetworkGeneration");
                    await AnnounceAsync(candidate, authority.Preferences.Port, ct);
                    return;
                }
                if (HostnameAdvertised && discovery.Failure is { } failure)
                {
                    HostnameAdvertised = false;
                    DiscoveryStatus = "Local hostname unavailable. You can still use the current LAN address.";
                    _logger.LogWarning("REMOTE mdns_failed reason={Reason}", failure);
                    try
                    {
                        await discovery.WithdrawAsync(ct);
                        if (failure == RemoteDiscoveryOutcome.Conflict)
                        {
                            _logger.LogWarning("REMOTE mdns_conflict hostname={Hostname}", Hostname);
                            var ordinal = RemoteHostname.Ordinal(authority.Preferences.ServerId, Hostname!);
                            if (ordinal < 99)
                                await authority.SaveHostnameAsync(RemoteHostname.For(authority.Preferences.ServerId, ordinal + 1), ct);
                            server.ConfigureHostname(Hostname);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception exception) { _logger.LogWarning("REMOTE mdns_failed type={ErrorType}", exception.GetType().Name); }
                    _nextDiscoveryAttempt = _time.GetUtcNow().AddSeconds(5);
                }
                if (!HostnameAdvertised && !_healthRecoveryBlocked && _time.GetUtcNow() >= _nextDiscoveryAttempt)
                    await AnnounceAsync(candidate, authority.Preferences.Port, ct);
                else if (HostnameAdvertised && _discoverySupervisor.CheckDue(_time.GetUtcNow()))
                {
                    RemoteDiscoveryHealth health;
                    try { health = await discovery.CheckHealthAsync(ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch { health = RemoteDiscoveryHealth.Unknown; }
                    if (_discoverySupervisor.Observe(health, _time.GetUtcNow()))
                    {
                        _logger.LogWarning("REMOTE mdns_recover reason=RepeatedLocalProbeTimeout");
                        await AnnounceAsync(candidate, authority.Preferences.Port, ct);
                        _healthRecoveryBlocked = !HostnameAdvertised;
                    }
                    else if (health is RemoteDiscoveryHealth.NoResponse or RemoteDiscoveryHealth.OtherResponderPresent)
                        _logger.LogWarning("REMOTE mdns_health result={Result}", health);
                }
            }
        }
        finally { _gate.Release(); }
    }
    private async Task StartCore(RemoteLanInterface candidate, int port)
    {
        try
        {
            _healthRecoveryBlocked = false; _discoverySupervisor.Reset();
            Failure = null; Status = "Starting Remote Control…"; Changed?.Invoke(this, EventArgs.Empty);
            _logger.LogInformation("REMOTE network_selected interface={Interface} id={InterfaceId} address={Address} port={Port}",
                candidate.Name, candidate.Id, candidate.Address, port);
            server.ConfigureHostname(Hostname);
            await server.StartAsync(candidate, port, _lifetime.Token);
            if (!server.Running) throw new InvalidOperationException();
            _bound = candidate; Status = "Running · Private LAN only";
            if (discovery is not null) await AnnounceAsync(candidate, port, _lifetime.Token);
        }
        catch (Exception exception)
        {
            await StopListenerAsync(); _bound = null;
            SetFailure(RemoteStartupFailure.From(exception, port));
            _logger.LogError("REMOTE server_start_failed reason={Reason} port={Port} type={ErrorType}", Failure!.Reason, port, exception.GetType().Name);
        }
    }
    private async Task AnnounceAsync(RemoteLanInterface candidate, int port, CancellationToken ct)
    {
        HostnameAdvertised = false;
        _nextDiscoveryAttempt = _time.GetUtcNow().AddSeconds(30);
        try
        {
            if (authority.Preferences.LocalHostname is null)
                await authority.SaveHostnameAsync(Hostname!, ct);
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var hostname = Hostname!;
                server.ConfigureHostname(hostname);
                var generation = discovery!.NetworkGeneration;
                var result = await discovery!.AnnounceAsync(candidate, hostname, port, ct);
                if (result.Outcome == RemoteDiscoveryOutcome.Announced)
                {
                    _discoverySupervisor.Published(generation, _time.GetUtcNow());
                    HostnameAdvertised = true;
                    DiscoveryStatus = "Local hostname advertised on the selected private network.";
                    _logger.LogInformation("REMOTE mdns_hostname hostname={Hostname}", hostname);
                    _logger.LogInformation("REMOTE mdns_started hostname={Hostname} interface={InterfaceId}", hostname, candidate.Id);
                    if (_lastAdvertised is { } previous && !previous.Address.Equals(candidate.Address))
                        _logger.LogInformation("REMOTE mdns_reannounced hostname={Hostname} oldAddress={OldAddress} newAddress={NewAddress} port={Port}",
                            hostname, previous.Address, candidate.Address, port);
                    else _logger.LogInformation("REMOTE mdns_announced hostname={Hostname} address={Address} port={Port}", hostname, candidate.Address, port);
                    _lastAdvertised = candidate;
                    return;
                }
                if (result.Outcome != RemoteDiscoveryOutcome.Conflict)
                {
                    _logger.LogWarning("REMOTE mdns_failed reason={Reason}", result.Reason ?? "RegistrationUnavailable");
                    break;
                }
                _logger.LogWarning("REMOTE mdns_conflict hostname={Hostname}", hostname);
                var ordinal = RemoteHostname.Ordinal(authority.Preferences.ServerId, hostname);
                if (ordinal >= 99) break;
                // Only advance after a detected collision; persist before advertising the alternate.
                await authority.SaveHostnameAsync(RemoteHostname.For(authority.Preferences.ServerId, ordinal + 1), ct);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning("REMOTE mdns_failed type={ErrorType}", exception.GetType().Name);
            try { await discovery!.WithdrawAsync(); } catch { /* HTTP remains independent of discovery. */ }
        }
        DiscoveryStatus = "Local hostname unavailable. You can still use the current LAN address.";
    }
    private async Task StopListenerAsync(CancellationToken ct = default)
    {
        server.DenyNewRequests();
        HostnameAdvertised = false; DiscoveryStatus = null;
        try
        {
            if (discovery is not null)
            {
                await discovery.WithdrawAsync(ct);
                if (_bound is not null) _logger.LogInformation("REMOTE mdns_withdrawn hostname={Hostname}", Hostname);
            }
        }
        catch (Exception exception) { _logger.LogWarning("REMOTE mdns_failed reason=WithdrawalFailed type={ErrorType}", exception.GetType().Name); }
        finally { await server.StopAsync(ct); }
    }
    private async Task WatchAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                try { await authority.ExpirePairingAsync(_lifetime.Token); await ReconcileAsync(_lifetime.Token); Changed?.Invoke(this, EventArgs.Empty); }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { break; }
                catch (Exception exception)
                {
                    await StopListenerAsync(); _bound = null; SetFailure(RemoteStartupFailure.Create("NetworkDiscoveryFailed"));
                    _logger.LogWarning("REMOTE network_unavailable type={ErrorType}", exception.GetType().Name); Changed?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
    public async Task<DesktopPairing> StartPairingAsync()
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            if (!server.Running) throw new RemoteControlException("Remote Control must be listening before pairing.");
            return await authority.StartPairingAsync(_lifetime.Token);
        }
        finally { _gate.Release(); }
    }
    public async Task RevokeAsync(Guid? id)
    {
        try { await authority.RevokeAsync(id, _lifetime.Token); }
        catch { await StopListenerAsync(); Status = "Revocation could not be saved. Remote Control is offline."; throw; }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // Network discovery / watcher cleanup may be slow. Close admission before
        // waiting so an exiting desktop cannot accept another profile transaction.
        server.DenyNewRequests();
        _lifetime.Cancel();
        if (_watch is not null) await _watch;
        await StopListenerAsync();
        if (discovery is IAsyncDisposable disposableDiscovery) await disposableDiscovery.DisposeAsync();
        if (server is IAsyncDisposable disposable) await disposable.DisposeAsync();
        _lifetime.Dispose();
    }
}
