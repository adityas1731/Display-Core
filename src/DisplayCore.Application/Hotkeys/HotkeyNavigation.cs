using DisplayCore.Core.Profiles;

namespace DisplayCore.Application.Hotkeys;

public static class HotkeyNavigation
{
    public static IReadOnlyList<ProfileHotkeyBinding> ApplyBindingsForProfile(
        IEnumerable<ProfileHotkeyBinding> bindings, Guid profileId) => bindings
        .Where(binding => binding.Action == HotkeyAction.ApplyProfile && binding.ProfileId == profileId)
        .OrderBy(binding => binding.Id)
        .ToArray();

    public static Guid? Step(IEnumerable<DisplayProfile> profiles, Guid? current, int direction)
    {
        var ordered = profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id).ToArray();
        if (ordered.Length == 0) return null;
        var index = Array.FindIndex(ordered, p => p.Id == current);
        if (index < 0) return direction < 0 ? ordered[^1].Id : ordered[0].Id;
        return ordered[(index + (direction < 0 ? -1 : 1) + ordered.Length) % ordered.Length].Id;
    }
    public static string ActionName(HotkeyAction action) => action switch
    {
        HotkeyAction.ApplyProfile => "Apply Profile", HotkeyAction.NextProfile => "Next Profile",
        HotkeyAction.PreviousProfile => "Previous Profile", HotkeyAction.OpenDisplayCore => "Open DisplayCore",
        HotkeyAction.OpenWallpapers => "Open Wallpapers", _ => "Unavailable"
    };

    public static bool IsGlobalAction(HotkeyAction action) => action != HotkeyAction.ApplyProfile;

    public static string CaptureText(ProfileHotkeyBinding? binding) =>
        binding is null ? "Press a shortcut" : Gesture(binding);
    public static string EditorActionLabel(ProfileHotkeyBinding? binding) =>
        binding is null ? "Set" : "Change";
    public static bool HasShortcut(ProfileHotkeyBinding? binding) => binding is not null;
    public static string AvailabilityTitle(HotkeyAvailability availability) => availability.Kind switch
    {
        HotkeyAvailabilityKind.InternalConflict => "Shortcut already assigned",
        HotkeyAvailabilityKind.ExternalConflict => "Shortcut unavailable",
        HotkeyAvailabilityKind.InvalidShortcut => "Shortcut isn't valid",
        HotkeyAvailabilityKind.RegistrationFailure => "Shortcut wasn't registered",
        _ => string.Empty
    };
    public static bool CanReplace(HotkeyAvailability availability) =>
        availability.Kind == HotkeyAvailabilityKind.InternalConflict
        && availability.OwningBindingId is not null;
    public static bool CanRetry(HotkeyAvailability availability) => availability.Kind is
        HotkeyAvailabilityKind.ExternalConflict or HotkeyAvailabilityKind.RegistrationFailure;

    public static string AvailabilityMessage(ProfileHotkeyBinding binding,
        HotkeyAvailability availability, Func<Guid, string?> profileName) => availability.Kind switch
    {
        HotkeyAvailabilityKind.InternalConflict when availability.OwningAction == HotkeyAction.ApplyProfile
            && availability.OwningProfileId is { } profileId =>
            $"{Gesture(binding)} is currently used by “{profileName(profileId) ?? "another profile"}”.",
        HotkeyAvailabilityKind.InternalConflict =>
            $"{Gesture(binding)} is currently used by another DisplayCore action.",
        HotkeyAvailabilityKind.ExternalConflict =>
            $"{Gesture(binding)} is already registered by another application or Windows.",
        HotkeyAvailabilityKind.InvalidShortcut => "Use at least one modifier with a supported key.",
        HotkeyAvailabilityKind.RegistrationFailure => "Windows couldn't register this shortcut. Try again.",
        _ => string.Empty
    };
    public static string Gesture(ProfileHotkeyBinding binding)
    {
        var keys = new List<string>();
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Control)) keys.Add("Ctrl");
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Alt)) keys.Add("Alt");
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Shift)) keys.Add("Shift");
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Windows)) keys.Add("Win");
        keys.Add(binding.VirtualKey switch
        {
            >= 0x30 and <= 0x5a => ((char)binding.VirtualKey).ToString(),
            >= 0x70 and <= 0x87 => "F" + (binding.VirtualKey - 0x6f),
            0x20 => "Space", 0x0d => "Enter", 0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down",
            _ => "Key " + binding.VirtualKey.ToString("X2")
        });
        return string.Join(" + ", keys);
    }
}
