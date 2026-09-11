using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Tray;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Profiles;

public enum ProfileCommandSource { MainWindow, Tray, Hotkey }

public sealed record ProfileCommandFeedback(string Title, string Message, UserNotificationSeverity Severity);
public sealed record ProfileCommandOutcome(bool Accepted, ProfileApplyResult? Result,
    ProfileCommandFeedback? Feedback);

public sealed class ProfileCommandService(IDisplayProfileService profiles,
    ILogger<ProfileCommandService>? logger = null)
{
    private readonly ILogger<ProfileCommandService> _logger = FailureIsolatedLogger.Wrap(logger);
    private int _applying;
    public Guid? LastAppliedProfileId { get; private set; }
    public Guid? ObservedProfileId { get; set; }

    public async Task<ProfileCommandOutcome> ApplyAsync(Guid profileId, string profileName,
        ProfileCommandSource source, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _applying, 1, 0) != 0)
            return new(false, null, new("Profile switch already running",
                "Wait for the current display profile operation to finish.", UserNotificationSeverity.Information));
        _logger.LogInformation("Profile {ProfileId} requested from {CommandSource}.", profileId, source);
        try
        {
            var result = await profiles.ApplyAsync(profileId, cancellationToken);
            if (result.Succeeded) LastAppliedProfileId = profileId;
            var feedback = Feedback(profileName, result.Status);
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
            return new(true, null, new("Unable to apply profile",
                $"{profileName} could not be applied. See the DisplayCore log for details.", UserNotificationSeverity.Error));
        }
        finally { Volatile.Write(ref _applying, 0); }
    }

    private static ProfileCommandFeedback? Feedback(string name, ProfileApplyStatus status) => status switch
    {
        ProfileApplyStatus.Applied => null,
        ProfileApplyStatus.RolledBack => new("Profile not applied",
            $"{name} failed; the previous display layout was restored.", UserNotificationSeverity.Warning),
        ProfileApplyStatus.RollbackFailed => new("Display layout could not be verified",
            $"{name} failed and DisplayCore could not verify the final display layout. Open DisplayCore for details.",
            UserNotificationSeverity.Error),
        ProfileApplyStatus.FailedBeforeMutation => new("Profile not applied",
            $"{name} failed validation before Windows was changed.", UserNotificationSeverity.Warning),
        ProfileApplyStatus.Unavailable => new("Profile unavailable",
            $"{name} requires a display that is not currently available.", UserNotificationSeverity.Warning),
        ProfileApplyStatus.Ambiguous => new("Profile not applied",
            $"{name} could not be matched to displays unambiguously.", UserNotificationSeverity.Warning),
        ProfileApplyStatus.PartiallyApplied => new("Profile not fully applied",
            $"{name} did not reach a fully verified display layout.", UserNotificationSeverity.Error),
        _ => new("Profile not applied", $"{name} could not be applied.", UserNotificationSeverity.Error)
    };
}
