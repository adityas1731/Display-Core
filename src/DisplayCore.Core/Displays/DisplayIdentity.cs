namespace DisplayCore.Core.Displays;

public readonly record struct DisplayIdentity(Guid Value)
{
    public static DisplayIdentity Create() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("D");
}

public enum IdentityConfidence { Insufficient, Probable, Strong, Exact, Ambiguous }
public enum IdentityResult { New, Matched, Ambiguous, Unavailable }

/// <summary>Provider-supplied evidence, not an identity. Device/container keys are opaque and may be connection-dependent.</summary>
public sealed record DisplayIdentityEvidence
{
    public string? Manufacturer { get; init; }
    public string? Product { get; init; }
    public string? SerialNumber { get; init; }
    public string? NumericSerial { get; init; }
    public string? DeviceInstanceId { get; init; }
    public bool DeviceInstanceIsUnique { get; init; }
    public string? ContainerId { get; init; }
    public string[] HardwareIds { get; init; } = [];
    public string? EdidHash { get; init; }
    public bool IsInternal { get; init; }
    /// <summary>
    /// True only when the provider resolved the current CCD monitor interface path to exactly one device node.
    /// This is provenance for composite identity evidence, not an identity key by itself.
    /// </summary>
    public bool MonitorPathCorrelated { get; init; }

    public static string? Normalize(string? value)
    {
        var normalized = value?.Trim().Trim('\0').Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized.ToUpperInvariant();
    }

    public static string? NormalizeSerial(string? value)
    {
        var serial = Normalize(value);
        return serial is null or "UNKNOWN" or "N/A" or "NONE" or "DEFAULT" or "SERIAL NUMBER" or "SERIALNUMBER"
            || serial.All(c => c is '0' or ' ' or '-') || serial.All(c => c == 'F') ? null : serial;
    }
}

/// <summary>Describes the current route; never used as physical identity proof.</summary>
public sealed record DisplayConnectionEvidence(
    DisplayConnection Connection, string? MonitorDevicePath, string? AdapterDevicePath,
    string? AdapterId, string? SourceName, uint? SourceId, uint? TargetId, uint? ConnectorInstance)
{
    // AdapterId is retained as the target adapter identifier for persisted-data compatibility.
    // SourceAdapterId is diagnostic route evidence only and is never physical identity proof.
    public string? SourceAdapterId { get; init; }
}

public sealed record DisplayObservation(DetectedDisplay Display, DisplayIdentityEvidence Evidence, DisplayConnectionEvidence? Connection);

public sealed record KnownDisplay(
    DisplayIdentity Id, string FriendlyName, DisplayIdentityEvidence Evidence,
    IdentityConfidence Confidence, DateTimeOffset FirstSeen, DateTimeOffset LastSeen,
    DisplayConnectionEvidence? LastConnection);

public sealed record DisplayIdentityResolution(
    DisplayIdentity? Id, IdentityResult Result, IdentityConfidence Confidence,
    string Explanation, IReadOnlyList<DisplayIdentity> Candidates);

public sealed record DisplayReconciliation(
    IReadOnlyList<DisplayIdentityResolution> Resolutions, IReadOnlyList<KnownDisplay> KnownDisplays);
