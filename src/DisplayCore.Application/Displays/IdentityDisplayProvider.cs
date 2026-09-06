using DisplayCore.Core.Displays;
using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Displays;

/// <summary>Persists reconciliation before exposing IDs to consumers. Discovery survives storage failure.</summary>
public sealed class IdentityDisplayProvider(IDisplayProvider native, IDisplayRegistryStore store,
    ILogger<IdentityDisplayProvider>? logger = null) : IDisplayProvider
{
    private readonly DisplayIdentityMatcher _matcher = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger<IdentityDisplayProvider> _logger = FailureIsolatedLogger.Wrap(logger);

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
                foreach (var (entry, resolution) in snapshot.Displays.Zip(result.Resolutions))
                {
                    if (resolution.Result == IdentityResult.Ambiguous)
                        _logger.LogWarning("Display identity is ambiguous for {DisplayName}; confidence={Confidence}; candidates={CandidateCount}.",
                            entry.Display.Name, resolution.Confidence, resolution.Candidates.Count);
                    else if (resolution.Id is { } newId && resolution.Result == IdentityResult.New)
                        _logger.LogInformation("New persistent display identity created: display={DisplayName}; displayCoreId={DisplayCoreId}; confidence={Confidence}.",
                            entry.Display.Name, newId, resolution.Confidence);
                    else if (resolution.Id is { } existingId)
                        _logger.LogDebug("Display identity {Result}: display={DisplayName}; displayCoreId={DisplayCoreId}; confidence={Confidence}.",
                            resolution.Result, entry.Display.Name, existingId, resolution.Confidence);
                    else
                        _logger.LogWarning("Display identity rejected or unavailable for {DisplayName}; result={Result}; confidence={Confidence}.",
                            entry.Display.Name, resolution.Result, resolution.Confidence);
                }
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
                _logger.LogError(exception, "Persistent display identity registry was unavailable.");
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
