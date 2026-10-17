using System.Security.Cryptography;
using System.Text;
using DisplayCore.Application.Remote;
using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Remote;

// Deliberately not records: generated ToString must never disclose secrets.
public sealed class DesktopPairing
{
    public required string Token { get; init; }
    public required string Code { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public override string ToString() => "Desktop pairing session";
}
public sealed class PairedCredential(RemoteDevice device, string cookie)
{
    public RemoteDevice Device { get; } = device;
    public string Cookie { get; } = cookie;
    public override string ToString() => "Paired device credential";
}
public sealed record PendingDeviceApproval(Guid Id, string Name, string Browser, DateTimeOffset ExpiresAt)
{
    public TouchEchoSnapshot Echo { get; init; } = new();
    public override string ToString() => "Pending device approval";
}
public sealed class PairingReceipt(string receipt, DateTimeOffset expiresAt)
{
    public string Receipt { get; } = receipt;
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
    public override string ToString() => "Pending device admission";
}

public sealed class RemoteAuthority(IRemoteControlStore store, TimeProvider? time = null,
    ILogger<RemoteAuthority>? logger = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = FailureIsolatedLogger.Wrap(logger);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile RemotePreferences _preferences = RemotePreferences.Create();
    private volatile DesktopPairing? _pairing;
    private sealed record Admission(PendingDeviceApproval Device, string Receipt, Guid? Lease = null)
    {
        public override string ToString() => "Pending admission";
    }
    private volatile Admission? _admission;
    private int _pairingFailures;
    private volatile bool _ready;
    public RemotePreferences Preferences => _preferences;
    public DesktopPairing? Pairing => _pairing is { } p && p.ExpiresAt > _time.GetUtcNow() ? p : null;
    public event EventHandler? PairingChanged;
    private void NotifyPairingChanged()
    {
        // Presentation callbacks cannot weaken authorization or make issuance depend on rendering.
        foreach (var handler in PairingChanged?.GetInvocationList() ?? [])
            try { ((EventHandler)handler)(this, EventArgs.Empty); }
            catch { _logger.LogWarning("REMOTE pairing_presentation_failed"); }
    }
    public PendingDeviceApproval? PendingApproval => _admission is { } a
        && a.Device.ExpiresAt > _time.GetUtcNow() ? a.Device : null;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _ready = false;
            var loaded = await store.LoadAsync(ct) ?? RemotePreferences.Create();
            Validate(loaded);
            if (loaded.SecureTransportVersion < 2)
                loaded = loaded with { SecureTransportVersion = 2,
                    Devices = loaded.Devices.Select(d => d with { Revoked = true }).ToArray() };
            await store.SaveAsync(loaded, ct); // Persist installation identity even while Off.
            _preferences = loaded;
            CancelPairingCore();
            _ready = true;
        }
        finally { _gate.Release(); }
    }

    public async Task ConfigureAsync(bool enabled, string? interfaceId, int port, CancellationToken ct = default,
        string? selectedAddress = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready) throw new RemoteControlException("Remote settings are unavailable. Remote Control remains off.");
            var next = _preferences with { Enabled = enabled, InterfaceId = interfaceId, Port = port,
                SelectedAddress = selectedAddress ?? _preferences.SelectedAddress };
            Validate(next);
            await store.SaveAsync(next, ct);
            _preferences = next;
            CancelPairingCore();
        }
        finally { _gate.Release(); }
    }

    public async Task<DesktopPairing> StartPairingAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready || !_preferences.Enabled) throw new RemoteControlException("Enable Remote Control before pairing.");
            if (_preferences.Devices.Count(d => !d.Revoked && d.ExpiresAt > _time.GetUtcNow()) >= 32)
                throw new RemoteControlException("Revoke a device before pairing another (32-device limit).");
            _pairingFailures = 0;
            _admission = null;
            _pairing = new() { Token = RandomSecret(), Code = RandomNumberGenerator.GetInt32(1000000).ToString("D6"),
                ExpiresAt = _time.GetUtcNow().AddSeconds(60) };
            NotifyPairingChanged(); // Retire any previous socket without transferring its approvals.
            _logger.LogInformation("REMOTE pairing_started");
            return _pairing;
        }
        finally { _gate.Release(); }
    }
    public async Task SaveHostnameAsync(string hostname, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready || RemoteHostname.Ordinal(_preferences.ServerId, hostname) == 0)
                throw new RemoteControlException("Invalid local hostname identity.");
            var next = _preferences with { LocalHostname = hostname };
            await store.SaveAsync(next, ct);
            _preferences = next;
        }
        finally { _gate.Release(); }
    }
    public async Task CancelPairingAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_pairing is not null) _logger.LogInformation("REMOTE pairing_cancelled");
            CancelPairingCore();
        }
        finally { _gate.Release(); }
    }
    private void CancelPairingCore() { _pairing = null; _admission = null; _pairingFailures = 0; NotifyPairingChanged(); }

    public async Task ExpirePairingAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_pairing is { } pairing && pairing.ExpiresAt <= _time.GetUtcNow())
            { CancelPairingCore(); _logger.LogInformation("REMOTE pairing_expired"); }
        }
        finally { _gate.Release(); }
    }

    public async Task<PairingReceipt?> PairAsync(string? token, string? code, string? name, string browser,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready || !_preferences.Enabled || _pairing is null || _admission is not null)
            {
                _logger.LogWarning("REMOTE pairing_rejected reason={Reason}",
                    !_ready || !_preferences.Enabled ? "unavailable" : "no_active_session");
                return null;
            }
            if (_pairing.ExpiresAt <= _time.GetUtcNow())
            {
                CancelPairingCore(); _logger.LogInformation("REMOTE pairing_expired");
                _logger.LogWarning("REMOTE pairing_rejected reason=expired"); return null;
            }
            var validName = !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 60 && !name.Any(char.IsControl);
            var validSecret = token is { Length: 43 } && code is null && FixedEquals(token, _pairing.Token)
                || code is { Length: 6 } && token is null && code.All(char.IsAsciiDigit) && FixedEquals(code, _pairing.Code);
            if (!validName || !validSecret)
            {
                ++_pairingFailures;
                _logger.LogWarning("REMOTE pairing_failed reason={Reason} attempt={Attempt}",
                    !validName ? "invalid_name" : "invalid_material", _pairingFailures);
                if (_pairingFailures >= 5)
                {
                    CancelPairingCore();
                    _logger.LogWarning("REMOTE pairing_rejected reason=attempt_limit");
                }
                return null;
            }
            // Consume bootstrap into one pending request. No credential exists before both approvals.
            var receipt = RandomSecret();
            _admission = new(new(Guid.NewGuid(), name!.Trim(), BrowserSummary(browser), _pairing.ExpiresAt), receipt);
            NotifyPairingChanged();
            _logger.LogInformation("REMOTE pairing_approval_requested request={RequestId}", _admission.Device.Id);
            return new(receipt, _pairing.ExpiresAt);
        }
        finally { _gate.Release(); }
    }

    // Desktop-only: no HTTP route can invoke this method, even with a paired cookie.
    public async Task<bool> ApprovePairingAsync(Guid id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready || !_preferences.Enabled || Pairing is null || _admission is not { Lease: not null } admission
                || admission.Device.Id != id || !admission.Device.Echo.MobileApproved || admission.Device.Echo.DesktopApproved) return false;
            _admission = admission with { Device = admission.Device with { Echo = admission.Device.Echo with { DesktopApproved = true } } };
            NotifyPairingChanged();
            _logger.LogInformation("REMOTE pairing_approved request={RequestId}", id);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task<PairedCredential?> ClaimPairingAsync(string receipt, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready || !_preferences.Enabled || Pairing is null || _admission is not { Lease: not null } admission
                || !admission.Device.Echo.DesktopApproved || !admission.Device.Echo.MobileApproved
                || receipt.Length != 43 || !FixedEquals(receipt, admission.Receipt)) return null;
            CancelPairingCore(); // Single claim; persistence failure cannot retry issuance or resurrect admission.
            var secret = RandomSecret();
            var now = _time.GetUtcNow();
            var device = new RemoteDevice(admission.Device.Id, admission.Device.Name,
                admission.Device.Browser, Hash(secret), now, now, now.AddDays(30));
            var next = _preferences with { Devices = _preferences.Devices.Where(d => !d.Revoked && d.ExpiresAt > now).Append(device).ToArray() };
            await store.SaveAsync(next, ct);
            _preferences = next;
            _logger.LogInformation("REMOTE pairing_succeeded device={DeviceId}", device.Id);
            return new(device, device.Id.ToString("N") + "." + secret);
        }
        finally { _gate.Release(); }
    }

    public bool IsPairingPending(string receipt) => _ready && _preferences.Enabled && Pairing is not null && _admission is { } admission
        && receipt.Length == 43 && FixedEquals(receipt, admission.Receipt);

    public async Task<Guid?> AttachTouchEchoAsync(string receipt, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!IsPairingPending(receipt) || _admission is not { Lease: null } admission) return null;
            var lease = Guid.NewGuid(); _admission = admission with { Lease = lease };
            NotifyPairingChanged(); return lease;
        }
        finally { _gate.Release(); }
    }

    public TouchEchoSnapshot? TouchEcho(Guid lease) => _ready && _preferences.Enabled && Pairing is not null
        && _admission is { } admission && admission.Lease == lease ? admission.Device.Echo : null;

    public async Task<bool> SendTouchEchoAsync(Guid lease, TouchEchoInput input, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready || !_preferences.Enabled || Pairing is null || _admission is not { } admission || admission.Lease != lease
                || input.Sequence is < 1 or > 10000 || !double.IsFinite(input.Progress) || input.Progress is < 0 or > 1) return false;
            var echo = admission.Device.Echo;
            if (input.Sequence <= echo.Sequence) return true; // Delayed/duplicated frames cannot advance state.
            switch (input.Type)
            {
                case "reject": CancelPairingCore(); return true;
                case "approve":
                    if (echo.MobileApproved) return true; // Duplicate completion is harmless, never another credential.
                    if (!echo.Active || echo.Progress < TouchEchoApproval.CompletionThreshold
                        || input.Progress < TouchEchoApproval.CompletionThreshold) return false;
                    echo = echo with { Sequence = input.Sequence, Type = "approved", Progress = 1, Active = false, MobileApproved = true };
                    break;
                case "start":
                    if (echo.Active || echo.MobileApproved || input.Progress != 0) return false;
                    echo = echo with { Sequence = input.Sequence, Type = "start", Progress = 0, Active = true };
                    break;
                case "move":
                    if (!echo.Active) return false;
                    echo = echo with { Sequence = input.Sequence, Type = "move", Progress = input.Progress };
                    break;
                case "end": case "cancel":
                    if (!echo.Active) return false;
                    echo = echo with { Sequence = input.Sequence, Type = input.Type, Progress = 0, Active = false };
                    break;
                default: return false;
            }
            _admission = admission with { Device = admission.Device with { Echo = echo } };
            NotifyPairingChanged(); return true;
        }
        finally { _gate.Release(); }
    }

    public async Task CancelTouchEchoAsync(Guid lease, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { if (_admission?.Lease == lease) CancelPairingCore(); }
        finally { _gate.Release(); }
    }

    public async Task<RemoteDevice?> AuthenticateAsync(string? cookie, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready || !_preferences.Enabled || cookie is not { Length: 76 } || cookie[32] != '.'
                || !Guid.TryParseExact(cookie[..32], "N", out var id)) return null;
            var device = _preferences.Devices.SingleOrDefault(d => d.Id == id);
            if (device is null || device.Revoked || device.ExpiresAt <= _time.GetUtcNow()
                || !FixedEquals(device.CredentialHash, Hash(cookie[33..]))) return null;
            if (_time.GetUtcNow() - device.LastSeenAt >= TimeSpan.FromMinutes(1))
            {
                device = device with { LastSeenAt = _time.GetUtcNow() };
                var next = _preferences with { Devices = _preferences.Devices.Select(d => d.Id == id ? device : d).ToArray() };
                await store.SaveAsync(next, ct);
                _preferences = next;
                _logger.LogInformation("REMOTE device_authenticated device={DeviceId}", id);
            }
            return device;
        }
        finally { _gate.Release(); }
    }

    public async Task RevokeAsync(Guid? id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (id is null) CancelPairingCore();
            var next = _preferences with { Devices = _preferences.Devices.Select(d => id is null || d.Id == id
                ? d with { Revoked = true } : d).ToArray() };
            // Invalidate in memory immediately. Persistence failure disables authentication until reload.
            _preferences = next;
            try { await store.SaveAsync(next, ct); }
            catch { _ready = false; throw; }
            _logger.LogInformation("REMOTE device_revoked device={DeviceId}", id);
        }
        finally { _gate.Release(); }
    }
    public static string Csrf(string cookie) => Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(cookie), "DisplayCore Remote CSRF v1"u8));
    public static bool FixedEquals(string left, string right) => CryptographicOperations.FixedTimeEquals(
        Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string RandomSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string BrowserSummary(string agent)
    {
        // Untrusted, presentation-only metadata. Never used to authenticate a device.
        var platform = agent.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ? "iPhone"
            : agent.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iPad"
            : agent.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android"
            : agent.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows"
            : agent.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) ? "Mac" : "Browser";
        var browser = agent.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ? "Edge"
            : agent.Contains("Firefox", StringComparison.OrdinalIgnoreCase) || agent.Contains("FxiOS", StringComparison.OrdinalIgnoreCase) ? "Firefox"
            : agent.Contains("Chrome", StringComparison.OrdinalIgnoreCase) || agent.Contains("CriOS", StringComparison.OrdinalIgnoreCase) ? "Chrome"
            : agent.Contains("Safari", StringComparison.OrdinalIgnoreCase) ? "Safari" : "Other";
        return platform + " · " + browser;
    }
    public static void Validate(RemotePreferences p)
    {
        if (p.SchemaVersion != 1 || p.SecureTransportVersion is < 0 or > 2 || p.ServerId == Guid.Empty || p.Port is < 1024 or > 65535
            || p.LocalHostname is { } hostname && RemoteHostname.Ordinal(p.ServerId, hostname) == 0
            || p.InterfaceId?.Length > 160 || p.SelectedAddress is { } address &&
                (!System.Net.IPAddress.TryParse(address, out var ip) || !RemoteNetwork.IsPrivate(ip))
            || p.Devices is null || p.Devices.Count > 64
            || p.Devices.Any(d => d is null || d.Id == Guid.Empty || string.IsNullOrWhiteSpace(d.Name) || d.Name.Length > 60
                || d.Name.Any(char.IsControl) || d.Browser is null || d.Browser.Length > 80
                || d.CredentialHash is not { Length: 64 } || !d.CredentialHash.All(Uri.IsHexDigit)
                || d.ExpiresAt <= d.CreatedAt)
            || p.Devices.Select(d => d.Id).Distinct().Count() != p.Devices.Count)
            throw new RemoteControlException("Invalid Remote Control settings. Remote Control remains off.");
    }
}
