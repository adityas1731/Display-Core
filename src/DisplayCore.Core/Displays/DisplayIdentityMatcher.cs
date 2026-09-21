namespace DisplayCore.Core.Displays;

/// <summary>Batch matching: no ordering tie-breaks and at most one active endpoint per stored identity.</summary>
public sealed class DisplayIdentityMatcher
{
    private sealed record Candidate(KnownDisplay Known, int Rank, string Reason);

    public DisplayReconciliation Reconcile(IReadOnlyList<DisplayObservation> observations,
        IReadOnlyList<KnownDisplay> known, DateTimeOffset now)
    {
        var choices = observations.Select(o => known
            .Where(k => !Conflicts(o.Evidence, k.Evidence))
            .Select(k => Score(o, k, observations, known)).Where(c => c.Rank > 0).ToArray()).ToArray();
        var best = choices.Select(c => c.Length == 0 ? 0 : c.Max(x => x.Rank)).ToArray();
        var registry = known.ToDictionary(k => k.Id);
        var resolutions = new List<DisplayIdentityResolution>();
        for (var i = 0; i < observations.Count; i++)
        {
            var observation = observations[i];
            var finalists = choices[i].Where(c => c.Rank == best[i]).ToArray();
            if (finalists.Length == 1 && best[i] >= 2)
            {
                var candidate = finalists[0];
                // A competing equal/stronger claim blocks the assignment; never pick the first endpoint.
                var contested = Enumerable.Range(0, observations.Count).Any(j => j != i &&
                    choices[j].Any(c => c.Known.Id == candidate.Known.Id && c.Rank >= candidate.Rank));
                if (!contested)
                {
                    var confidence = candidate.Rank switch { 4 => IdentityConfidence.Exact, 3 => IdentityConfidence.Strong, _ => IdentityConfidence.Probable };
                    registry[candidate.Known.Id] = candidate.Known with
                    {
                        FriendlyName = observation.Display.Name, LastSeen = now, LastConnection = observation.Connection,
                        Evidence = Merge(candidate.Known.Evidence, observation.Evidence), Confidence = confidence
                    };
                    resolutions.Add(new(candidate.Known.Id, IdentityResult.Matched, confidence, candidate.Reason, [candidate.Known.Id]));
                    continue;
                }
            }

            var peers = observations.Where((_, j) => j != i)
                .Any(o => !Conflicts(o.Evidence, observation.Evidence) && Indistinguishable(o.Evidence, observation.Evidence));
            if (finalists.Length > 0 || peers)
            {
                resolutions.Add(new(null, IdentityResult.Ambiguous, IdentityConfidence.Ambiguous,
                    "Evidence does not uniquely identify a physical endpoint; no stored identity was assigned or updated.",
                    choices[i].Select(c => c.Known.Id).OrderBy(id => id.Value).ToArray()));
                continue;
            }

            var id = DisplayIdentity.Create();
            var uniqueSerial = HasSerial(observation.Evidence)
                && observations.Count(o => SerialMatches(observation.Evidence, o.Evidence)) == 1;
            var uniqueInternalPanel = HasStableInternalPanelComposite(observation)
                && observations.Count(o => InternalPanelFingerprintMatches(observation.Evidence, o.Evidence)) == 1;
            var confidenceForNew = uniqueSerial || uniqueInternalPanel ? IdentityConfidence.Strong
                : HasDeviceKey(observation.Evidence) ? IdentityConfidence.Probable : IdentityConfidence.Insufficient;
            registry.Add(id, new(id, observation.Display.Name, observation.Evidence, confidenceForNew, now, now, observation.Connection));
            resolutions.Add(new(id, IdentityResult.New, confidenceForNew,
                "New DisplayCore ID. " + (uniqueSerial ? "Manufacturer/product and serial evidence recorded."
                    : uniqueInternalPanel ? "Correlated internal-panel model, EDID, device-instance, container and hardware-ID evidence recorded."
                    : "No unique physical serial; future recognition may be connection-dependent or ambiguous."), []));
        }
        return new(resolutions.AsReadOnly(), registry.Values.OrderBy(k => k.Id.Value).ToArray());
    }

    private static Candidate Score(DisplayObservation observation, KnownDisplay known,
        IReadOnlyList<DisplayObservation> active, IReadOnlyList<KnownDisplay> registry)
    {
        var evidence = observation.Evidence;
        var previous = known.Evidence;
        if (SerialMatches(evidence, previous)
            && active.Count(o => SerialMatches(evidence, o.Evidence)) == 1
            && registry.Count(k => SerialMatches(evidence, k.Evidence)) == 1)
            return new(known, 4, "Unique manufacturer/product and serial match; connection and topology identifiers ignored.");
        if (SameModel(evidence, previous) && evidence.DeviceInstanceIsUnique && previous.DeviceInstanceIsUnique
            && Equal(evidence.DeviceInstanceId, previous.DeviceInstanceId))
            return new(known, 3, "Manufacturer/product and device instance marked unique by the provider; driver-reported persistent identity.");
        if (HasStableInternalPanelComposite(observation) && InternalPanelFingerprintMatches(evidence, previous)
            && active.Count(o => InternalPanelFingerprintMatches(evidence, o.Evidence)) == 1
            && registry.Count(k => InternalPanelFingerprintMatches(evidence, k.Evidence)) == 1)
            return new(known, 3,
                "Correlated internal-panel model, EDID, device-instance, container and hardware-ID composite matched; topology identifiers ignored.");
        if (SameModel(evidence, previous) && !evidence.IsInternal && !previous.IsInternal
            && Equal(evidence.ContainerId, previous.ContainerId)
            && active.Count(o => Equal(evidence.ContainerId, o.Evidence.ContainerId)) == 1
            && registry.Count(k => Equal(evidence.ContainerId, k.Evidence.ContainerId)) == 1)
            return new(known, 2, "Unique device container plus manufacturer/product; container may be connection-dependent, not serial proof.");
        if (Equal(evidence.DeviceInstanceId, previous.DeviceInstanceId))
            return new(known, 2, "Device instance matched without contradictory physical evidence; connection-dependent, not proven physical identity.");
        if (SameModel(evidence, previous) || Equal(evidence.EdidHash, previous.EdidHash)
            || Equal(evidence.ContainerId, previous.ContainerId) || (!HasDeviceKey(evidence) && !HasSerial(evidence)
                && Normalize(evidence.Manufacturer) is null && Normalize(evidence.Product) is null))
            return new(known, 1, "Only shared/insufficient evidence remains.");
        return new(known, 0, "No supporting evidence.");
    }

    private static bool Indistinguishable(DisplayIdentityEvidence a, DisplayIdentityEvidence b)
    {
        if (Different(a.DeviceInstanceId, b.DeviceInstanceId)) return false;
        if (!a.IsInternal && !b.IsInternal && Different(a.ContainerId, b.ContainerId)) return false;
        return SameModel(a, b) || Equal(a.EdidHash, b.EdidHash) || (!HasSerial(a) && !HasSerial(b));
    }

    internal static bool Conflicts(DisplayIdentityEvidence a, DisplayIdentityEvidence b)
        => Different(a.Manufacturer, b.Manufacturer) || Different(a.Product, b.Product)
            || Different(DisplayIdentityEvidence.NormalizeSerial(a.SerialNumber), DisplayIdentityEvidence.NormalizeSerial(b.SerialNumber))
            || Different(DisplayIdentityEvidence.NormalizeSerial(a.NumericSerial), DisplayIdentityEvidence.NormalizeSerial(b.NumericSerial));

    private static bool SerialMatches(DisplayIdentityEvidence a, DisplayIdentityEvidence b)
        => SameModel(a, b) && !Conflicts(a, b)
            && (Equal(DisplayIdentityEvidence.NormalizeSerial(a.SerialNumber), DisplayIdentityEvidence.NormalizeSerial(b.SerialNumber))
                || Equal(DisplayIdentityEvidence.NormalizeSerial(a.NumericSerial), DisplayIdentityEvidence.NormalizeSerial(b.NumericSerial)));

    private static bool HasSerial(DisplayIdentityEvidence e) => Normalize(e.Manufacturer) is not null && Normalize(e.Product) is not null
        && (DisplayIdentityEvidence.NormalizeSerial(e.SerialNumber) is not null || DisplayIdentityEvidence.NormalizeSerial(e.NumericSerial) is not null);
    private static bool HasDeviceKey(DisplayIdentityEvidence e) => Normalize(e.DeviceInstanceId) is not null || Normalize(e.ContainerId) is not null;
    private static bool HasStableInternalPanelComposite(DisplayObservation observation)
    {
        var evidence = observation.Evidence;
        return evidence.IsInternal && observation.Display.Connection == DisplayConnection.Internal
            && observation.Connection?.Connection == DisplayConnection.Internal
            && evidence.MonitorPathCorrelated
            && Normalize(evidence.Manufacturer) is { } manufacturer
            && Normalize(evidence.Product) is { } product
            && Normalize(evidence.EdidHash) is not null
            && Normalize(evidence.DeviceInstanceId) is not null
            && Normalize(evidence.ContainerId) is not null
            && evidence.HardwareIds.Any(id => HardwareIdMatchesModel(id, manufacturer, product));
    }

    private static bool InternalPanelFingerprintMatches(DisplayIdentityEvidence a, DisplayIdentityEvidence b)
        => a.IsInternal && b.IsInternal && SameModel(a, b)
            && Equal(a.EdidHash, b.EdidHash)
            && Equal(a.DeviceInstanceId, b.DeviceInstanceId)
            && Equal(a.ContainerId, b.ContainerId)
            && Normalize(a.Manufacturer) is { } manufacturer
            && Normalize(a.Product) is { } product
            && a.HardwareIds.Any(id => HardwareIdMatchesModel(id, manufacturer, product))
            && b.HardwareIds.Any(id => HardwareIdMatchesModel(id, manufacturer, product));

    private static bool HardwareIdMatchesModel(string? hardwareId, string manufacturer, string product)
    {
        var normalized = Normalize(hardwareId);
        if (normalized is null) return false;
        var separator = normalized.LastIndexOf('\\');
        var model = separator >= 0 ? normalized[(separator + 1)..] : normalized;
        return model == manufacturer + product;
    }
    private static bool SameModel(DisplayIdentityEvidence a, DisplayIdentityEvidence b) => Equal(a.Manufacturer, b.Manufacturer) && Equal(a.Product, b.Product);
    private static string? Normalize(string? value) => DisplayIdentityEvidence.Normalize(value);
    private static bool Equal(string? a, string? b) => Normalize(a) is { } value && value == Normalize(b);
    private static bool Different(string? a, string? b) => Normalize(a) is { } left && Normalize(b) is { } right && left != right;

    private static DisplayIdentityEvidence Merge(DisplayIdentityEvidence old, DisplayIdentityEvidence current) => current with
    {
        Manufacturer = Normalize(current.Manufacturer) ?? old.Manufacturer,
        Product = Normalize(current.Product) ?? old.Product,
        SerialNumber = DisplayIdentityEvidence.NormalizeSerial(current.SerialNumber) ?? old.SerialNumber,
        NumericSerial = DisplayIdentityEvidence.NormalizeSerial(current.NumericSerial) ?? old.NumericSerial,
        DeviceInstanceId = Normalize(current.DeviceInstanceId) ?? old.DeviceInstanceId,
        DeviceInstanceIsUnique = current.DeviceInstanceIsUnique
            || (old.DeviceInstanceIsUnique && Equal(current.DeviceInstanceId, old.DeviceInstanceId)),
        ContainerId = Normalize(current.ContainerId) ?? old.ContainerId,
        EdidHash = current.EdidHash ?? old.EdidHash,
        HardwareIds = current.HardwareIds.Length == 0 ? old.HardwareIds : current.HardwareIds,
        IsInternal = current.IsInternal || old.IsInternal,
        MonitorPathCorrelated = current.MonitorPathCorrelated
            || (old.MonitorPathCorrelated && Equal(current.DeviceInstanceId, old.DeviceInstanceId))
    };
}
