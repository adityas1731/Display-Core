using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Profiles;

namespace DisplayCore.Platform.Windows.Tests;

internal static class DisplayProfileApplierTestExtensions
{
    public static Task<ProfileApplyResult> ApplyAsync(this WindowsDisplayProfileApplier applier,
        DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
        CancellationToken cancellationToken = default) =>
        applier.ApplyAsync(profile, knownDisplays,
            new DisplayProfileApplyContext(Guid.NewGuid().ToString("N")[..8]), cancellationToken);
}
