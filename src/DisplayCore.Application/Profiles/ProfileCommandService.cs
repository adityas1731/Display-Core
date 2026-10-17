using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Tray;
using DisplayCore.Application.Displays;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Profiles;

public enum ProfileCommandSource { MainWindow, Tray, Hotkey, Remote }

public sealed record ProfileCommandFeedback(string Title, string Message, UserNotificationSeverity Severity);
public sealed record ProfileCommandOutcome(bool Accepted, ProfileApplyResult? Result,
    ProfileCommandFeedback? Feedback);

public sealed class ProfileCommandService(IDisplayProfileService profiles,
    ILogger<ProfileCommandService>? logger = null, DisplayMutationCoordinator? mutations = null)
{
    private readonly ILogger<ProfileCommandService> _logger = FailureIsolatedLogger.Wrap(logger);
    private int _applying;
    private long _revision;
    public long StateRevision => Interlocked.Read(ref _revision) + (mutations?.Revision ?? 0);
    public bool IsBusy => Volatile.Read(ref _applying) != 0 || mutations?.IsBusy == true;
    public Guid? LastAppliedProfileId { get; private set; }
    public Guid? ObservedProfileId { get; set; }

    public async Task<ProfileCommandOutcome> ApplyAsync(Guid profileId, string profileName,
        ProfileCommandSource source, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _applying, 1, 0) != 0)
            return new(false, null, new("Profile switch already running",
                "Wait for the current display profile operation to finish.", UserNotificationSeverity.Information));
        _logger.LogInformation("Profile {ProfileId} requested from {CommandSource}.", profileId, source);
        using var mutation = mutations?.TryAcquire();
        if (mutations is not null && mutation is null)
        {
            Volatile.Write(ref _applying, 0);
            return new(false, null, new("Display change already running",
                "Wait for the current display operation or confirmation to finish.", UserNotificationSeverity.Information));
        }
        try
        {
            Interlocked.Increment(ref _revision);
            var result = await profiles.ApplyAsync(profileId, cancellationToken);
            if (result.Succeeded) LastAppliedProfileId = profileId;
            var feedback = ProfileCommandFeedbackPresentation.Create(profileName, result.Status);
            if (!result.Succeeded)
                _logger.LogWarning("Profile {ProfileId} requested from {CommandSource} completed with {Outcome}.",
                    profileId, source, result.Status);
            return new(true, result, feedback);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Profile {ProfileId} requested from {CommandSource} failed unexpectedly.",
                profileId, source);
            return new(true, null, new($"Couldn't apply “{profileName}”",
                "The display arrangement couldn't be changed. Check Diagnostics for details.",
                UserNotificationSeverity.Error));
        }
        finally { Volatile.Write(ref _applying, 0); }
    }

}

public static class ProfileCommandFeedbackPresentation
{
    public static ProfileCommandFeedback? Create(string name, ProfileApplyStatus status,
        IReadOnlyList<string>? unavailableDisplayNames = null) => status switch
    {
        ProfileApplyStatus.Applied => null,
        ProfileApplyStatus.RolledBack => new($"Couldn't apply “{name}”",
            "Your previous display layout was restored.", UserNotificationSeverity.Warning),
        ProfileApplyStatus.RollbackFailed => new("Display layout could not be verified",
            "DisplayCore couldn't verify the final layout. Check Diagnostics for details.",
            UserNotificationSeverity.Error),
        ProfileApplyStatus.FailedBeforeMutation => new($"Couldn't apply “{name}”",
            "The saved display arrangement is no longer usable.", UserNotificationSeverity.Warning),
        ProfileApplyStatus.Unavailable => new($"Can't apply “{name}”",
            UnavailableMessage(unavailableDisplayNames), UserNotificationSeverity.Warning),
        ProfileApplyStatus.Ambiguous => new($"Can't apply “{name}”",
            "One of the displays in this profile isn't connected.", UserNotificationSeverity.Warning),
        ProfileApplyStatus.PartiallyApplied => new($"Couldn't fully apply “{name}”",
            "Windows did not confirm the complete display arrangement.", UserNotificationSeverity.Error),
        _ => new($"Couldn't apply “{name}”", "The display arrangement couldn't be changed.",
            UserNotificationSeverity.Error)
    };

    private static string UnavailableMessage(IReadOnlyList<string>? names)
    {
        var usable = (names ?? []).Where(name => !string.IsNullOrWhiteSpace(name)
                && !string.Equals(name, "Known display", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return usable.Length switch
        {
            1 => $"{usable[0]} isn't connected right now.",
            > 1 => $"{usable.Length} displays in this profile aren't connected.",
            _ => "One of the displays in this profile isn't connected."
        };
    }
}
