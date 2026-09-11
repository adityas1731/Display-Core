using DisplayCore.Application.Profiles;

namespace DisplayCore.Application.Presentation;

public sealed record ProfileListPresentation(ProfilePreview Preview, bool MatchesCurrent, bool IsLastApplied);

public sealed class ProfilesViewModel(IDisplayProfileService profiles, ProfileCommandService commands)
{
    private IReadOnlyList<KnownDisplayPresentation> _knownDisplays = [];
    private IReadOnlyList<DisplayPresentation> _currentDisplays = [];

    public IReadOnlyList<ProfileListPresentation> Profiles { get; private set; } = [];
    public int Revision { get; private set; }
    public Guid? SelectedProfileId { get; private set; }
    public Guid? LastAppliedProfileId { get; private set; }
    public bool IsBusy { get; private set; }

    public async Task<bool> LoadAsync(IReadOnlyList<KnownDisplayPresentation> knownDisplays,
        IReadOnlyList<DisplayPresentation> currentDisplays, CancellationToken cancellationToken = default)
    {
        var wallpaperPresentationChanged = !WallpaperPresentationEquivalent(_currentDisplays, currentDisplays);
        _knownDisplays = knownDisplays;
        _currentDisplays = currentDisplays;
        var stored = await profiles.ListAsync(cancellationToken);
        var next = stored.Select(Create).ToArray();
        var changed = wallpaperPresentationChanged || !Equivalent(Profiles, next);
        if (changed)
        {
            Profiles = next;
            Revision++;
        }
        if (SelectedProfileId is not { } selected || Profiles.All(item => item.Preview.Profile.Id != selected))
            SelectedProfileId = Profiles.FirstOrDefault()?.Preview.Profile.Id;
        return changed;
    }

    public bool Select(Guid profileId)
    {
        if (Profiles.All(item => item.Preview.Profile.Id != profileId) || SelectedProfileId == profileId) return false;
        SelectedProfileId = profileId;
        return true;
    }

    public async Task<ProfileCommandOutcome> ApplyAsync(Guid profileId,
        CancellationToken cancellationToken = default)
    {
        var profile = Profiles.SingleOrDefault(item => item.Preview.Profile.Id == profileId)?.Preview.Profile
            ?? throw new DisplayProfileException("Profile was not found.");
        if (IsBusy) return new(false, null, new("Profile switch already running",
            "Wait for the current display profile operation to finish.",
            DisplayCore.Application.Tray.UserNotificationSeverity.Information));
        IsBusy = true;
        try
        {
            var outcome = await commands.ApplyAsync(profile.Id, profile.Name, ProfileCommandSource.MainWindow,
                cancellationToken);
            if (outcome.Result?.Succeeded == true) LastAppliedProfileId = profile.Id;
            Profiles = Profiles.Select(item => item with
            {
                IsLastApplied = item.Preview.Profile.Id == LastAppliedProfileId
            }).ToArray();
            return outcome;
        }
        finally { IsBusy = false; }
    }

    private ProfileListPresentation Create(Core.Profiles.DisplayProfile profile) => new(
        ProfilePresentation.CreatePreview(profile, _knownDisplays),
        ProfilePresentation.MatchesCurrent(profile, _currentDisplays),
        profile.Id == LastAppliedProfileId);

    private static bool Equivalent(IReadOnlyList<ProfileListPresentation> left,
        IReadOnlyList<ProfileListPresentation> right)
    {
        if (left.Count != right.Count) return false;
        for (var index = 0; index < left.Count; index++)
        {
            var first = left[index];
            var second = right[index];
            if (first.MatchesCurrent != second.MatchesCurrent || first.IsLastApplied != second.IsLastApplied
                || first.Preview.Profile.Id != second.Preview.Profile.Id
                || !string.Equals(first.Preview.Profile.Name, second.Preview.Profile.Name, StringComparison.Ordinal)
                || !first.Preview.Displays.SequenceEqual(second.Preview.Displays)) return false;
        }
        return true;
    }

    private static bool WallpaperPresentationEquivalent(IReadOnlyList<DisplayPresentation> left,
        IReadOnlyList<DisplayPresentation> right)
    {
        if (left.Count != right.Count) return false;
        var first = left.OrderBy(display => display.Identity?.Value).ToArray();
        var second = right.OrderBy(display => display.Identity?.Value).ToArray();
        for (var index = 0; index < first.Length; index++)
            if (first[index].Identity != second[index].Identity
                || !string.Equals(first[index].CurrentWallpaperPath, second[index].CurrentWallpaperPath,
                    StringComparison.OrdinalIgnoreCase)
                || first[index].CurrentWallpaperAvailable != second[index].CurrentWallpaperAvailable) return false;
        return true;
    }
}
