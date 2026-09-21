using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Hotkeys;

public sealed class HotkeyService(IHotkeyStore store, IGlobalHotkeyRegistrar registrar,
    ILogger<HotkeyService>? logger = null) : IDisposable, IProfileHotkeyDependencies
{
    private readonly ILogger<HotkeyService> _logger = FailureIsolatedLogger.Wrap(logger);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ProfileHotkeyBinding[] _bindings = [];
    private HashSet<Guid> _availableProfiles = [];
    private bool _disposed;
    private bool _initialized;
    private bool _actionsEnabled = true;
    public bool IsCapturing { get; set; }
    public bool ActionsEnabled => Volatile.Read(ref _actionsEnabled);

    public async Task<HotkeyConfigurationResult> SetActionsEnabledAsync(bool enabled,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ActionsEnabled == enabled) return new([]);
            Volatile.Write(ref _actionsEnabled, enabled);
            return RegisterAvailable();
        }
        finally { _gate.Release(); }
    }
    private readonly Dictionary<Guid, HotkeyStatus> _statuses = [];
    private readonly Dictionary<Guid, HotkeyAvailability> _availability = [];
    public HotkeyStatus Status(Guid id) => _statuses.GetValueOrDefault(id, HotkeyStatus.Unavailable);
    public HotkeyAvailability Availability(Guid id) => _availability.TryGetValue(id, out var availability)
        ? availability
        : new(HotkeyAvailabilityKind.RegistrationFailure, Diagnostic: "The shortcut is not registered.");

    public event EventHandler<ProfileHotkeyEventArgs>? Pressed;
    public IReadOnlyList<ProfileHotkeyBinding> Bindings => Array.AsReadOnly(_bindings);

    public async Task<HotkeyConfigurationResult> InitializeAsync(IEnumerable<Guid> profileIds,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _availableProfiles = profileIds.ToHashSet();
            _bindings = (await store.LoadAsync(cancellationToken)).ToArray();
            var staleWarnings = await RemoveUnavailableProfileBindingsAsync(cancellationToken);
            _initialized = true;
            registrar.Pressed -= OnPressed;
            registrar.Pressed += OnPressed;
            var registration = RegisterAvailable();
            return new(staleWarnings.Concat(registration.Warnings).ToArray());
        }
        finally { _gate.Release(); }
    }

    public async Task<HotkeyConfigurationResult> SetBindingAsync(ProfileHotkeyBinding binding,
        CancellationToken cancellationToken = default)
    {
        if (Invalid(binding) is { } invalid) return invalid;
        binding = HotkeyChord.Normalize(binding);
        if (!_initialized) throw new HotkeyConfigurationException("Hotkey configuration is unavailable; the existing file is preserved.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (binding.Action == HotkeyAction.ApplyProfile && !_availableProfiles.Contains(binding.ProfileId))
                throw new HotkeyConfigurationException("The selected profile no longer exists.");
            if (FindInternalOwner(binding) is { } owner)
                return InternalConflict(owner);
            var old = _bindings.SingleOrDefault(item => item.Id == binding.Id);
            if (old is not null && HotkeyChord.From(old) == HotkeyChord.From(binding)
                && Status(old.Id) == HotkeyStatus.Active)
            {
                if (old != binding)
                {
                    var sameChord = _bindings.Where(item => item.Id != binding.Id).Append(binding).ToArray();
                    await store.SaveAsync(sameChord, cancellationToken);
                    _bindings = sameChord;
                }
                _statuses[binding.Id] = HotkeyStatus.Active;
                _availability[binding.Id] = HotkeyAvailability.Available;
                return new([]);
            }
            var registration = registrar.Register(binding);
            if (!registration.Succeeded)
                return NativeFailure(registration);
            var next = _bindings.Where(item => item.Id != binding.Id).Append(binding).ToArray();
            try { await store.SaveAsync(next, cancellationToken); }
            catch
            {
                if (old != binding) registrar.Unregister(binding);
                if (old is not null) registrar.Register(old);
                throw;
            }
            if (old is not null && old != binding
                && (old.Modifiers != binding.Modifiers || old.VirtualKey != binding.VirtualKey)) registrar.Unregister(old);
            _bindings = next;
            _statuses[binding.Id] = HotkeyStatus.Active;
            _availability[binding.Id] = HotkeyAvailability.Available;
            return new([]);
        }
        finally { _gate.Release(); }
    }

    public async Task<HotkeyConfigurationResult> CheckAvailabilityAsync(ProfileHotkeyBinding binding,
        CancellationToken cancellationToken = default)
    {
        if (Invalid(binding) is { } invalid) return invalid;
        binding = HotkeyChord.Normalize(binding);
        if (!_initialized)
            throw new HotkeyConfigurationException("Hotkey configuration is unavailable; the existing file is preserved.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (FindInternalOwner(binding) is { } owner) return InternalConflict(owner);
            var old = _bindings.SingleOrDefault(item => item.Id == binding.Id);
            if (old is not null && HotkeyChord.From(old) == HotkeyChord.From(binding)
                && Status(old.Id) == HotkeyStatus.Active)
                return new([]);

            var registered = false;
            try
            {
                var result = registrar.Register(binding);
                if (!result.Succeeded) return NativeFailure(result);
                registered = true;
                return new([]);
            }
            finally
            {
                if (registered) registrar.Unregister(binding);
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<HotkeyConfigurationResult> ReplaceBindingAsync(ProfileHotkeyBinding binding,
        Guid owningBindingId, CancellationToken cancellationToken = default)
    {
        if (Invalid(binding) is { } invalid) return invalid;
        binding = HotkeyChord.Normalize(binding);
        if (!_initialized)
            throw new HotkeyConfigurationException("Hotkey configuration is unavailable; the existing file is preserved.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (binding.Action == HotkeyAction.ApplyProfile && !_availableProfiles.Contains(binding.ProfileId))
                throw new HotkeyConfigurationException("The selected profile no longer exists.");
            var owner = _bindings.SingleOrDefault(item => item.Id == owningBindingId);
            if (owner is null || owner.Id == binding.Id
                || HotkeyChord.From(owner) != HotkeyChord.From(binding))
                return new(["The conflicting DisplayCore shortcut changed before replacement."],
                    new(HotkeyAvailabilityKind.RegistrationFailure,
                        Diagnostic: "The selected internal owner no longer owns this chord."));

            var targetOld = _bindings.SingleOrDefault(item => item.Id == binding.Id);
            registrar.Unregister(owner);
            var candidateRegistered = false;
            try
            {
                var registration = registrar.Register(binding);
                if (!registration.Succeeded)
                {
                    registrar.Register(owner);
                    return NativeFailure(registration);
                }
                candidateRegistered = true;
                var next = _bindings.Where(item => item.Id != owner.Id && item.Id != binding.Id)
                    .Append(binding).ToArray();
                await store.SaveAsync(next, cancellationToken);
                if (targetOld is not null && HotkeyChord.From(targetOld) != HotkeyChord.From(binding))
                    registrar.Unregister(targetOld);
                _bindings = next;
                _statuses.Remove(owner.Id);
                _availability.Remove(owner.Id);
                _statuses[binding.Id] = HotkeyStatus.Active;
                _availability[binding.Id] = HotkeyAvailability.Available;
                return new([]);
            }
            catch
            {
                if (candidateRegistered) registrar.Unregister(binding);
                registrar.Register(owner);
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<HotkeyConfigurationResult> ClearBindingAsync(Guid profileId,
        CancellationToken cancellationToken = default)
    {
        if (!_initialized) throw new HotkeyConfigurationException("Hotkey configuration is unavailable; the existing file is preserved.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var old = _bindings.SingleOrDefault(item => item.Id == profileId);
            var next = _bindings.Where(item => item.Id != profileId).ToArray();
            await store.SaveAsync(next, cancellationToken);
            if (old is not null) registrar.Unregister(old);
            _bindings = next;
            _statuses.Remove(profileId);
            _availability.Remove(profileId);
            return new([]);
        }
        finally { _gate.Release(); }
    }

    public async Task<HotkeyConfigurationResult> RefreshProfilesAsync(IEnumerable<Guid> profileIds,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _availableProfiles = profileIds.ToHashSet();
            var staleWarnings = await RemoveUnavailableProfileBindingsAsync(cancellationToken);
            var registration = RegisterAvailable();
            return new(staleWarnings.Concat(registration.Warnings).ToArray());
        }
        finally { _gate.Release(); }
    }

    public int CountForProfile(Guid profileId) => _bindings.Count(binding =>
        binding.Action == HotkeyAction.ApplyProfile && binding.ProfileId == profileId);

    public async Task RemoveForProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        if (!_initialized)
            throw new HotkeyConfigurationException("Hotkey configuration is unavailable; the existing file is preserved.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var removed = _bindings.Where(binding => binding.Action == HotkeyAction.ApplyProfile
                && binding.ProfileId == profileId).ToArray();
            if (removed.Length == 0) return;
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = _bindings.Except(removed).ToArray();
            await store.SaveAsync(remaining, cancellationToken);
            foreach (var binding in removed)
            {
                registrar.Unregister(binding);
                _statuses.Remove(binding.Id);
                _availability.Remove(binding.Id);
            }
            _bindings = remaining;
            _logger.LogInformation("Removed {HotkeyCount} hotkey bindings for deleted profile {ProfileId}.",
                removed.Length, profileId);
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<string>> RemoveUnavailableProfileBindingsAsync(
        CancellationToken cancellationToken)
    {
        var stale = _bindings.Where(binding => binding.Action == HotkeyAction.ApplyProfile
            && !_availableProfiles.Contains(binding.ProfileId)).ToArray();
        if (stale.Length == 0) return [];
        var remaining = _bindings.Except(stale).ToArray();
        await store.SaveAsync(remaining, cancellationToken);
        foreach (var binding in stale) _statuses.Remove(binding.Id);
        foreach (var binding in stale) _availability.Remove(binding.Id);
        _bindings = remaining;
        _logger.LogWarning("Removed {HotkeyCount} stale profile hotkey bindings during reconciliation.", stale.Length);
        return [$"Removed {stale.Length} saved profile hotkey binding{(stale.Length == 1 ? "" : "s")} because the target profile no longer exists."];
    }

    private HotkeyConfigurationResult RegisterAvailable()
    {
        registrar.Clear();
        _statuses.Clear();
        _availability.Clear();
        if (!ActionsEnabled)
        {
            foreach (var binding in _bindings)
            {
                _statuses[binding.Id] = HotkeyStatus.Unavailable;
                _availability[binding.Id] = new(HotkeyAvailabilityKind.RegistrationFailure,
                    Diagnostic: "Background activity is paused.");
            }
            return new([]);
        }
        var warnings = new List<string>();
        var duplicateGestures = _bindings.GroupBy(HotkeyChord.From)
            .Where(group => group.Count() > 1).SelectMany(group => group).ToHashSet();
        foreach (var binding in _bindings)
        {
            if (duplicateGestures.Contains(binding))
            {
                _statuses[binding.Id] = HotkeyStatus.Conflict;
                var owner = _bindings.First(item => item.Id != binding.Id
                    && HotkeyChord.From(item) == HotkeyChord.From(binding));
                _availability[binding.Id] = new(HotkeyAvailabilityKind.InternalConflict,
                    owner.Id, owner.ProfileId, owner.Action);
                warnings.Add("A duplicate saved shortcut was not registered.");
                continue;
            }
            var result = registrar.Register(binding);
            _statuses[binding.Id] = result.Succeeded ? HotkeyStatus.Active : HotkeyStatus.Conflict;
            if (result.Succeeded)
            {
                _availability[binding.Id] = HotkeyAvailability.Available;
                _logger.LogDebug("Global hotkey registered for action {Action}.", binding.Action);
            }
            else
            {
                _availability[binding.Id] = NativeAvailability(result);
                var warning = result.Error ?? "Windows rejected the global hotkey registration.";
                warnings.Add("A saved shortcut could not be registered.");
                _logger.LogWarning("Global hotkey registration failed for profile {ProfileId}: {Reason}",
                    binding.ProfileId, warning);
            }
        }
        return new(warnings);
    }

    private ProfileHotkeyBinding? FindInternalOwner(ProfileHotkeyBinding candidate)
    {
        var chord = HotkeyChord.From(candidate);
        return _bindings.FirstOrDefault(item => item.Id != candidate.Id
            && HotkeyChord.From(item) == chord);
    }

    private static HotkeyConfigurationResult InternalConflict(ProfileHotkeyBinding owner) =>
        new(["That shortcut is already assigned in DisplayCore."],
            new(HotkeyAvailabilityKind.InternalConflict,
                owner.Id, owner.ProfileId, owner.Action));

    private static HotkeyConfigurationResult NativeFailure(HotkeyRegistrationResult registration)
    {
        var availability = NativeAvailability(registration);
        var warning = availability.Kind == HotkeyAvailabilityKind.ExternalConflict
            ? "That shortcut is already registered by another application or Windows."
            : "Windows could not register this shortcut.";
        return new([warning], availability);
    }

    private static HotkeyAvailability NativeAvailability(HotkeyRegistrationResult registration) =>
        new(registration.FailureKind == NativeHotkeyFailureKind.ExternalConflict
                ? HotkeyAvailabilityKind.ExternalConflict
                : HotkeyAvailabilityKind.RegistrationFailure,
            Diagnostic: registration.Error);

    private static HotkeyConfigurationResult? Invalid(ProfileHotkeyBinding binding)
    {
        try { Validate(binding); return null; }
        catch (HotkeyConfigurationException exception)
        {
            return new(["Use at least one modifier with a supported key."],
                new(HotkeyAvailabilityKind.InvalidShortcut, Diagnostic: exception.Message));
        }
    }

    public static void Validate(ProfileHotkeyBinding binding)
    {
        const HotkeyModifiers allowed = HotkeyModifiers.Alt | HotkeyModifiers.Control
            | HotkeyModifiers.Shift | HotkeyModifiers.Windows;
        if (binding.Id == Guid.Empty || !Enum.IsDefined(binding.Action)
            || (binding.Action == HotkeyAction.ApplyProfile && binding.ProfileId == Guid.Empty))
            throw new HotkeyConfigurationException("Select an action and its profile when required.");
        if (binding.Modifiers == HotkeyModifiers.None || (binding.Modifiers & ~allowed) != 0)
            throw new HotkeyConfigurationException("At least one supported modifier is required.");
        if (binding.VirtualKey is <= 0x07 or 0x09 or 0x10 or 0x11 or 0x12 or 0x1b or 0x5b or 0x5c or >= 0xa0 and <= 0xa5 or > 0xfe)
            throw new HotkeyConfigurationException("The virtual key is invalid.");
    }

    private void OnPressed(object? sender, ProfileHotkeyEventArgs args)
    {
        var binding = _bindings.SingleOrDefault(b => b.Id == args.ProfileId);
        if (ActionsEnabled && !IsCapturing && binding is not null && Status(binding.Id) == HotkeyStatus.Active)
            Pressed?.Invoke(this, new(binding.ProfileId, binding.Action));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        registrar.Pressed -= OnPressed;
        registrar.Dispose();
        _gate.Dispose();
    }
}
