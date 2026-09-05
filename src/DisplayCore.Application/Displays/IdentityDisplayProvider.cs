using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Displays;

/// <summary>Persists reconciliation before exposing IDs to consumers. Discovery survives storage failure.</summary>
public sealed class IdentityDisplayProvider(IDisplayProvider native, IDisplayRegistryStore store) : IDisplayProvider
{
    private readonly DisplayIdentityMatcher _matcher = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = await native.GetDisplaysAsync(cancellationToken);
            try
            {
                await using var session = await store.OpenAsync(cancellationToken);
                var observations = snapshot.Displays.Select(e => new DisplayObservation(e.Display, e.IdentityEvidence, e.ConnectionEvidence)).ToArray();
                var result = _matcher.Reconcile(observations, session.Displays, snapshot.CapturedAt);
                await session.SaveAsync(result.KnownDisplays, cancellationToken);
                var entries = snapshot.Displays.Select((entry, i) => Decorate(entry, result.Resolutions[i])).ToArray();
                var available = result.Resolutions.Where(r => r.Id.HasValue).Select(r => r.Id!.Value).ToHashSet();
                var warnings = snapshot.Warnings.ToList();
                if (result.Resolutions.Any(r => r.Result == IdentityResult.Ambiguous))
                    warnings.Add("Some display identities are ambiguous. No persistent identity was assigned to those endpoints; inspect diagnostics.");
                return snapshot with
                {
                    Displays = entries, Warnings = warnings.AsReadOnly(),
                    KnownDisplays = result.KnownDisplays.Select(k => new KnownDisplayState(k, available.Contains(k.Id))).ToArray()
                };
            }
            catch (DisplayRegistryException exception)
            {
                var unresolved = new DisplayIdentityResolution(null, IdentityResult.Unavailable, IdentityConfidence.Insufficient,
                    "Persistent identity unavailable: " + exception.Message, []);
                return snapshot with
                {
                    Displays = snapshot.Displays.Select(e => Decorate(e, unresolved)).ToArray(),
                    Warnings = snapshot.Warnings.Append(unresolved.Explanation).ToArray()
                };
            }
        }
        finally { _gate.Release(); }
    }

    private static DisplayEntry Decorate(DisplayEntry entry, DisplayIdentityResolution identity)
        => entry with
        {
            Identity = identity,
            Diagnostics = new DiagnosticField[]
            {
                new("DisplayCore ID", identity.Id?.ToString() ?? "Unresolved"),
                new("Identity result", identity.Result.ToString()),
                new("Identity confidence", identity.Confidence.ToString()),
                new("Strongest evidence / decision", identity.Explanation),
                new("Candidate DisplayCore IDs", identity.Candidates.Count == 0 ? "None" : string.Join(", ", identity.Candidates))
            }.Concat(entry.Diagnostics).ToArray()
        };
}
