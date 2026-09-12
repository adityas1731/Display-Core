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

public enum HotkeyAction { ApplyProfile, NextProfile, PreviousProfile, OpenDisplayCore, OpenWallpapers }
public enum HotkeyStatus { Active, Unavailable, Conflict }
public enum HotkeyAvailabilityKind
{
    Available,
    InternalConflict,
    ExternalConflict,
    InvalidShortcut,
    RegistrationFailure
}

public enum NativeHotkeyFailureKind { RegistrationFailure, ExternalConflict }

public readonly record struct HotkeyChord(HotkeyModifiers Modifiers, uint VirtualKey)
{
    public static ProfileHotkeyBinding Normalize(ProfileHotkeyBinding binding)
    {
        var modifiers = HotkeyModifiers.None;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Control)) modifiers |= HotkeyModifiers.Control;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Alt)) modifiers |= HotkeyModifiers.Alt;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Windows)) modifiers |= HotkeyModifiers.Windows;
        return binding with { Modifiers = modifiers };
    }

    public static HotkeyChord From(ProfileHotkeyBinding binding) =>
        new(Normalize(binding).Modifiers, Normalize(binding).VirtualKey);
}

// The legacy constructor/profile key remains readable from schema 1. Id identifies all action bindings in schema 2.
public sealed record ProfileHotkeyBinding(Guid ProfileId, HotkeyModifiers Modifiers, uint VirtualKey)
{
    public Guid Id { get; init; } = ProfileId;
    public HotkeyAction Action { get; init; }
}

public sealed record HotkeyRegistrationResult(bool Succeeded, string? Error = null,
    NativeHotkeyFailureKind FailureKind = NativeHotkeyFailureKind.RegistrationFailure);

public sealed record HotkeyAvailability(
    HotkeyAvailabilityKind Kind,
    Guid? OwningBindingId = null,
    Guid? OwningProfileId = null,
    HotkeyAction? OwningAction = null,
    string? Diagnostic = null)
{
    public static HotkeyAvailability Available { get; } = new(HotkeyAvailabilityKind.Available);
}

public sealed record HotkeyConfigurationResult
{
    public HotkeyConfigurationResult(IReadOnlyList<string> warnings, HotkeyAvailability? availability = null)
    {
        Warnings = warnings;
        Availability = availability ?? HotkeyAvailability.Available;
    }

    public IReadOnlyList<string> Warnings { get; }
    public HotkeyAvailability Availability { get; }
    public bool Succeeded => Warnings.Count == 0
        && Availability.Kind == HotkeyAvailabilityKind.Available;
}

public sealed class ProfileHotkeyEventArgs(Guid profileId, HotkeyAction action = HotkeyAction.ApplyProfile) : EventArgs
{
    public Guid ProfileId { get; } = profileId;
    public HotkeyAction Action { get; } = action;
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
    void Unregister(ProfileHotkeyBinding binding) => throw new NotSupportedException("Individual unregister is unavailable.");
    void Clear();
}

public sealed class HotkeyConfigurationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
