namespace DisplayCore.Application.Hotkeys;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8
}

public sealed record ProfileHotkeyBinding(Guid ProfileId, HotkeyModifiers Modifiers, uint VirtualKey);

public sealed record HotkeyRegistrationResult(bool Succeeded, string? Error = null);
public sealed record HotkeyConfigurationResult(IReadOnlyList<string> Warnings)
{
    public bool Succeeded => Warnings.Count == 0;
}

public sealed class ProfileHotkeyEventArgs(Guid profileId) : EventArgs
{
    public Guid ProfileId { get; } = profileId;
}

public interface IHotkeyStore
{
    Task<IReadOnlyList<ProfileHotkeyBinding>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<ProfileHotkeyBinding> bindings, CancellationToken cancellationToken = default);
}

public interface IGlobalHotkeyRegistrar : IDisposable
{
    event EventHandler<ProfileHotkeyEventArgs>? Pressed;
    HotkeyRegistrationResult Register(ProfileHotkeyBinding binding);
    void Clear();
}

public sealed class HotkeyConfigurationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
