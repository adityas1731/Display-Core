using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Hotkeys;

public sealed class HotkeyService(IHotkeyStore store, IGlobalHotkeyRegistrar registrar,
    ILogger<HotkeyService>? logger = null) : IDisposable
{
    private readonly ILogger<HotkeyService> _logger = FailureIsolatedLogger.Wrap(logger);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ProfileHotkeyBinding[] _bindings = [];
    private HashSet<Guid> _availableProfiles = [];
    private bool _disposed;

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
            registrar.Pressed -= OnPressed;
            registrar.Pressed += OnPressed;
            return RegisterAvailable();
        }
        finally { _gate.Release(); }
    }

    public async Task<HotkeyConfigurationResult> SetBindingAsync(ProfileHotkeyBinding binding,
        CancellationToken cancellationToken = default)
    {
        Validate(binding);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_availableProfiles.Contains(binding.ProfileId))
                throw new HotkeyConfigurationException("The selected profile no longer exists.");
            if (_bindings.Any(item => item.ProfileId != binding.ProfileId
                && item.Modifiers == binding.Modifiers && item.VirtualKey == binding.VirtualKey))
                throw new HotkeyConfigurationException("That global hotkey is already assigned to another profile.");
            _bindings = _bindings.Where(item => item.ProfileId != binding.ProfileId).Append(binding).ToArray();
            await store.SaveAsync(_bindings, cancellationToken);
            return RegisterAvailable();
        }
        finally { _gate.Release(); }
    }

    public async Task<HotkeyConfigurationResult> ClearBindingAsync(Guid profileId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _bindings = _bindings.Where(item => item.ProfileId != profileId).ToArray();
            await store.SaveAsync(_bindings, cancellationToken);
            return RegisterAvailable();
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
            return RegisterAvailable();
        }
        finally { _gate.Release(); }
    }

    private HotkeyConfigurationResult RegisterAvailable()
    {
        registrar.Clear();
        var warnings = new List<string>();
        var duplicateGestures = _bindings.GroupBy(item => (item.Modifiers, item.VirtualKey))
            .Where(group => group.Count() > 1).SelectMany(group => group).ToHashSet();
        foreach (var binding in _bindings)
        {
            if (!_availableProfiles.Contains(binding.ProfileId))
            {
                warnings.Add($"Hotkey binding skipped because profile {binding.ProfileId} no longer exists.");
                continue;
            }
            if (duplicateGestures.Contains(binding))
            {
                warnings.Add($"Duplicate hotkey binding for profile {binding.ProfileId} was not registered.");
                continue;
            }
            var result = registrar.Register(binding);
            if (result.Succeeded)
                _logger.LogInformation("Global hotkey registered for profile {ProfileId}: modifiers={Modifiers}; virtualKey=0x{VirtualKey:X2}.",
                    binding.ProfileId, binding.Modifiers, binding.VirtualKey);
            else
            {
                var warning = result.Error ?? "Windows rejected the global hotkey registration.";
                warnings.Add($"Profile {binding.ProfileId}: {warning}");
                _logger.LogWarning("Global hotkey registration failed for profile {ProfileId}: {Reason}",
                    binding.ProfileId, warning);
            }
        }
        return new(warnings);
    }

    private static void Validate(ProfileHotkeyBinding binding)
    {
        const HotkeyModifiers allowed = HotkeyModifiers.Alt | HotkeyModifiers.Control
            | HotkeyModifiers.Shift | HotkeyModifiers.Windows;
        if (binding.ProfileId == Guid.Empty) throw new HotkeyConfigurationException("A profile ID is required.");
        if (binding.Modifiers == HotkeyModifiers.None || (binding.Modifiers & ~allowed) != 0)
            throw new HotkeyConfigurationException("At least one supported modifier is required.");
        if (binding.VirtualKey is 0 or > 0xfe)
            throw new HotkeyConfigurationException("The virtual key is invalid.");
    }

    private void OnPressed(object? sender, ProfileHotkeyEventArgs args) => Pressed?.Invoke(this, args);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        registrar.Pressed -= OnPressed;
        registrar.Dispose();
        _gate.Dispose();
    }
}
