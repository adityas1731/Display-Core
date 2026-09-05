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
    string? AdapterId, string? SourceName, uint? SourceId, uint? TargetId, uint? ConnectorInstance);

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
