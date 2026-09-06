using System.ComponentModel;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Profiles;

internal sealed record CcdProfileEndpoint(CcdNative.PathInfo[] Routes, DisplayObservation Observation);
internal sealed record CcdProfileTopology(IReadOnlyList<CcdProfileEndpoint> Endpoints);

internal interface ICcdProfileApi
{
    CcdProfileTopology Read(CancellationToken cancellationToken);
    int Set(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes, uint flags);
}

public sealed class WindowsDisplayProfileApplier : IDisplayProfileApplier
{
    private readonly ICcdProfileApi _api;
    private readonly IDisplayProvider _verification;
    private readonly TimeProvider _time;

    public WindowsDisplayProfileApplier() : this(new NativeCcdProfileApi(), new WindowsDisplayProvider(), TimeProvider.System) { }

    internal WindowsDisplayProfileApplier(ICcdProfileApi api, IDisplayProvider verification, TimeProvider time)
    {
        _api = api;
        _verification = verification;
        _time = time;
    }

    public async Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
        CancellationToken cancellationToken = default)
    {
        var modelErrors = DisplayProfileValidator.Validate(profile);
        if (modelErrors.Count > 0) return new(ProfileApplyStatus.Failed, modelErrors);
        CcdProfileTopology topology;
        try { topology = _api.Read(cancellationToken); }
        catch (DisplayDiscoveryException exception) { return new(ProfileApplyStatus.Unavailable, [exception.Message]); }

        var matching = new DisplayIdentityMatcher().Reconcile(topology.Endpoints.Select(endpoint => endpoint.Observation).ToArray(),
            knownDisplays, _time.GetUtcNow());
        var enabled = profile.Displays.Where(target => target.Enabled).ToArray();
        var selected = new List<(DisplayProfileTarget Target, CcdProfileEndpoint Endpoint)>();
        foreach (var target in enabled)
        {
            var indexes = matching.Resolutions.Select((resolution, index) => (resolution, index))
                .Where(item => item.resolution.Id == target.DisplayId && item.resolution.Confidence is IdentityConfidence.Strong or IdentityConfidence.Exact)
                .Select(item => item.index).ToArray();
            if (indexes.Length == 0)
            {
                var ambiguous = matching.Resolutions.Any(resolution => resolution.Result == IdentityResult.Ambiguous
                    && resolution.Candidates.Contains(target.DisplayId));
                return new(ambiguous ? ProfileApplyStatus.Ambiguous : ProfileApplyStatus.Unavailable,
                    [ambiguous ? $"Required display {target.DisplayId} resolves ambiguously."
                        : $"Required display {target.DisplayId} is not currently available through CCD."]);
            }
            if (indexes.Length != 1) return new(ProfileApplyStatus.Ambiguous, [$"Required display {target.DisplayId} matched multiple CCD targets."]);
            selected.Add((target, topology.Endpoints[indexes[0]]));
        }

        if (!TrySelectRoutes(selected, out var routes, out var routeError))
            return new(ProfileApplyStatus.Failed, [routeError]);
        try
        {
            var before = await _verification.GetDisplaysAsync(cancellationToken);
            var alreadyCurrent = Verify(profile, knownDisplays, before);
            if (alreadyCurrent.Status == ProfileApplyStatus.Applied)
                return new(ProfileApplyStatus.Applied, ["The active identity-resolved topology already matches the profile; no native change was required."]);
        }
        catch (DisplayDiscoveryException) { /* Native validation below remains authoritative. */ }
        var (paths, modes) = BuildConfiguration(selected, routes);
        var graphErrors = ValidateConfiguration(paths, modes);
        if (graphErrors.Count > 0) return new(ProfileApplyStatus.Failed, graphErrors);
        var validationFlags = CcdNative.UseSupplied | CcdNative.Validate | CcdNative.VirtualModeAware;
        var applyFlags = CcdNative.UseSupplied | CcdNative.Apply | CcdNative.SaveToDatabase
            | CcdNative.VirtualModeAware;
        int result;
        try { result = _api.Set(paths, modes, validationFlags); }
        catch (Exception exception) when (exception is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        { return new(ProfileApplyStatus.Failed, ["SetDisplayConfig validation was unavailable: " + exception.Message]); }
        if (result != 0) return new(ProfileApplyStatus.Failed, [$"SetDisplayConfig validation failed: {Message(result)}"]);
        cancellationToken.ThrowIfCancellationRequested();
        try { result = _api.Set(paths, modes, applyFlags); }
        catch (Exception exception) when (exception is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        { return new(ProfileApplyStatus.Failed, ["SetDisplayConfig apply was unavailable: " + exception.Message]); }
        if (result != 0) return new(ProfileApplyStatus.Failed, [$"SetDisplayConfig apply failed: {Message(result)}"]);

        DisplaySnapshot actual;
        try { actual = await _verification.GetDisplaysAsync(cancellationToken); }
        catch (DisplayDiscoveryException exception)
        {
            return new(ProfileApplyStatus.PartiallyApplied, ["Windows accepted the profile but post-apply discovery failed: " + exception.Message]);
        }
        return Verify(profile, knownDisplays, actual);
    }

    private ProfileApplyResult Verify(DisplayProfile profile, IReadOnlyList<KnownDisplay> known, DisplaySnapshot actual)
    {
        var observations = actual.Displays.Select(entry => new DisplayObservation(entry.Display, entry.IdentityEvidence, entry.ConnectionEvidence)).ToArray();
        var matches = new DisplayIdentityMatcher().Reconcile(observations, known, _time.GetUtcNow());
        var actualById = actual.Displays.Select((entry, index) => (entry, resolution: matches.Resolutions[index]))
            .Where(item => item.resolution.Id.HasValue && item.resolution.Confidence is IdentityConfidence.Strong or IdentityConfidence.Exact)
            .ToDictionary(item => item.resolution.Id!.Value, item => item.entry.Display);
        var diagnostics = new List<string>();
        var expected = profile.Displays.Where(target => target.Enabled).ToArray();
        if (actual.Displays.Count != expected.Length)
            diagnostics.Add($"Expected {expected.Length} active displays but Windows reported {actual.Displays.Count}.");
        foreach (var target in expected)
        {
            if (!actualById.TryGetValue(target.DisplayId, out var display))
            {
                diagnostics.Add($"Display {target.DisplayId} was not active after apply.");
                continue;
            }
            if (display.IsPrimary != target.Primary) diagnostics.Add($"Display {target.DisplayId} primary state differs.");
            if (display.Position != target.Position) diagnostics.Add($"Display {target.DisplayId} position differs: {display.Position}.");
            if (display.Resolution != target.Resolution) diagnostics.Add($"Display {target.DisplayId} resolution differs: {display.Resolution}.");
            if (display.Orientation != target.Orientation) diagnostics.Add($"Display {target.DisplayId} orientation differs: {display.Orientation}.");
            if (!Equivalent(display.RefreshRate, target.RefreshRate))
                diagnostics.Add($"Display {target.DisplayId} refresh rate differs: {display.RefreshRate.Numerator}/{display.RefreshRate.Denominator}.");
        }
        return diagnostics.Count == 0
            ? new(ProfileApplyStatus.Applied, ["SetDisplayConfig applied and the identity-resolved active topology matches the profile."])
            : new(ProfileApplyStatus.PartiallyApplied, diagnostics);
    }

    private static bool TrySelectRoutes(IReadOnlyList<(DisplayProfileTarget Target, CcdProfileEndpoint Endpoint)> selected,
        out CcdNative.PathInfo[] routes, out string error)
    {
        var chosen = new CcdNative.PathInfo[selected.Count];
        var usedSources = new HashSet<string>(StringComparer.Ordinal);
        bool Search(int index)
        {
            if (index == selected.Count) return true;
            foreach (var route in selected[index].Endpoint.Routes
                .Where(path => (path.Flags & CcdNative.PathActive) != 0 || path.Target.Available != 0)
                .OrderByDescending(path => (path.Flags & CcdNative.PathActive) != 0))
            {
                var source = route.Source.Adapter + ":" + route.Source.Id;
                if (!usedSources.Add(source)) continue;
                chosen[index] = route;
                if (Search(index + 1)) return true;
                usedSources.Remove(source);
            }
            return false;
        }
        if (!Search(0))
        {
            routes = [];
            error = "No collision-free CCD source route exists for all enabled physical displays.";
            return false;
        }
        routes = chosen;
        error = "";
        return true;
    }

    private static (CcdNative.PathInfo[] Paths, CcdNative.ModeInfo[] Modes) BuildConfiguration(
        IReadOnlyList<(DisplayProfileTarget Target, CcdProfileEndpoint Endpoint)> selected, CcdNative.PathInfo[] routes)
    {
        var paths = new CcdNative.PathInfo[routes.Length];
        var modes = new CcdNative.ModeInfo[routes.Length];
        for (var index = 0; index < routes.Length; index++)
        {
            var target = selected[index].Target;
            var path = routes[index];
            path.Flags = CcdNative.PathActive | (path.Flags & CcdNative.PathSupportVirtualMode);
            // Virtual-aware bitfields are cloneGroupId in the low word and sourceModeInfoIdx in the high word.
            path.Source.ModeIndex = (path.Flags & CcdNative.PathSupportVirtualMode) != 0
                ? (uint)index << 16 | 0xffffu : (uint)index;
            path.Target.ModeIndex = uint.MaxValue;
            path.Target.RefreshRate = new() { Numerator = target.RefreshRate.Numerator, Denominator = target.RefreshRate.Denominator };
            path.Target.Rotation = Rotation(target.Orientation);
            // QDC_ALL_PATHS reports UNSPECIFIED for inactive targets. SetDisplayConfig rejects that value
            // when a refresh rate is supplied, so request the progressive mode represented by the profile.
            path.Target.ScanLineOrdering = 1;
            paths[index] = path;
            var portrait = target.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
            modes[index] = new()
            {
                Type = 1, Id = path.Source.Id, Adapter = path.Source.Adapter,
                // CCD source surfaces are unrotated; portrait orientation is carried by the target path.
                Source = new() { Width = portrait ? target.Resolution.Height : target.Resolution.Width,
                    Height = portrait ? target.Resolution.Width : target.Resolution.Height,
                    PixelFormat = 4, X = target.Position.X, Y = target.Position.Y }
            };
        }
        return (paths, modes);
    }

    private static IReadOnlyList<string> ValidateConfiguration(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes)
    {
        var errors = new List<string>();
        var references = new HashSet<int>();
        var pathSources = new HashSet<(CcdNative.Luid Adapter, uint Id)>();
        var modeKeys = new HashSet<(uint Type, CcdNative.Luid Adapter, uint Id)>();
        for (var pathIndex = 0; pathIndex < paths.Length; pathIndex++)
        {
            var path = paths[pathIndex];
            var virtualMode = (path.Flags & CcdNative.PathSupportVirtualMode) != 0;
            if ((path.Flags & CcdNative.PathActive) == 0)
                errors.Add($"CCD path {pathIndex} is not active.");
            if ((path.Flags & ~(CcdNative.PathActive | CcdNative.PathSupportVirtualMode)) != 0)
                errors.Add($"CCD path {pathIndex} contains unsupported flags 0x{path.Flags:X8}.");
            if (!pathSources.Add((path.Source.Adapter, path.Source.Id)))
                errors.Add($"CCD path {pathIndex} reuses source {path.Source.Adapter}:{path.Source.Id}.");
            if (path.Target.RefreshRate.Numerator != 0 && path.Target.RefreshRate.Denominator != 0
                && path.Target.ScanLineOrdering is < 1 or > 3)
                errors.Add($"CCD path {pathIndex} has no valid scan-line ordering for its supplied refresh rate.");

            var sourceIndex = virtualMode ? path.Source.ModeIndex >> 16 : path.Source.ModeIndex;
            var sourceInvalid = sourceIndex == (virtualMode ? 0xffffu : uint.MaxValue);
            if (virtualMode && (path.Source.ModeIndex & 0xffffu) != 0xffffu)
                errors.Add($"CCD path {pathIndex} has a clone group despite supplying a source mode.");
            ValidateReference(pathIndex, sourceIndex, sourceInvalid, 1, path.Source.Adapter, path.Source.Id, "source");

            var targetIndex = virtualMode ? path.Target.ModeIndex >> 16 : path.Target.ModeIndex;
            ValidateReference(pathIndex, targetIndex, targetIndex == (virtualMode ? 0xffffu : uint.MaxValue),
                2, path.Target.Adapter, path.Target.Id, "target");
            if (virtualMode)
            {
                var desktopIndex = path.Target.ModeIndex & 0xffffu;
                ValidateReference(pathIndex, desktopIndex, desktopIndex == 0xffffu,
                    3, path.Target.Adapter, path.Target.Id, "desktop-image");
            }
        }
        for (var modeIndex = 0; modeIndex < modes.Length; modeIndex++)
        {
            var mode = modes[modeIndex];
            if (!modeKeys.Add((mode.Type, mode.Adapter, mode.Id)))
                errors.Add($"CCD mode {modeIndex} duplicates type/adapter/id {mode.Type}:{mode.Adapter}:{mode.Id}.");
            if (!references.Contains(modeIndex)) errors.Add($"CCD mode {modeIndex} is not referenced by a path.");
        }
        return errors;

        void ValidateReference(int pathIndex, uint modeIndex, bool invalid, uint expectedType,
            CcdNative.Luid adapter, uint id, string label)
        {
            if (invalid) return;
            if (modeIndex >= modes.Length)
            {
                errors.Add($"CCD path {pathIndex} has an out-of-range {label} mode index {modeIndex}.");
                return;
            }
            references.Add((int)modeIndex);
            var mode = modes[modeIndex];
            if (mode.Type != expectedType || !mode.Adapter.Equals(adapter) || mode.Id != id)
                errors.Add($"CCD path {pathIndex} has a mismatched {label} mode reference.");
        }
    }

    private static uint Rotation(DisplayOrientation orientation) => orientation switch
    {
        DisplayOrientation.Landscape => 1,
        DisplayOrientation.Portrait => 2,
        DisplayOrientation.LandscapeFlipped => 3,
        DisplayOrientation.PortraitFlipped => 4,
        _ => throw new DisplayProfileException("Unsupported display orientation.")
    };

    private static bool Equivalent(RefreshRate left, RefreshRate right) =>
        left.Numerator != 0 && left.Denominator != 0 && right.Numerator != 0 && right.Denominator != 0
        && (ulong)left.Numerator * right.Denominator == (ulong)right.Numerator * left.Denominator;
    private static string Message(int error) => $"{new Win32Exception(error).Message} (Windows error {error}).";
}

internal sealed class NativeCcdProfileApi : ICcdProfileApi
{
    public CcdProfileTopology Read(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = CcdNative.GetDisplayConfigBufferSizes(CcdNative.QueryAllFlags, out var pathCount, out var modeCount);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "GetDisplayConfigBufferSizes(QDC_ALL_PATHS)");
            var paths = new CcdNative.PathInfo[pathCount];
            var modes = new CcdNative.ModeInfo[modeCount];
            result = CcdNative.QueryDisplayConfig(CcdNative.QueryAllFlags, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "QueryDisplayConfig(QDC_ALL_PATHS)");
            Array.Resize(ref paths, checked((int)pathCount));
            var endpoints = new List<CcdProfileEndpoint>();
            foreach (var group in paths.GroupBy(path => path.Target.Adapter + ":" + path.Target.Id))
            {
                if (!group.Any(path => (path.Flags & 1) != 0 || path.Target.Available != 0)) continue;
                var route = group.First();
                var target = new CcdNative.TargetName
                {
                    Header = CcdNative.CreateHeader<CcdNative.TargetName>(2, route.Target.Adapter, route.Target.Id)
                };
                if (CcdNative.GetTargetName(ref target) != 0 || string.IsNullOrWhiteSpace(target.DevicePath)) continue;
                var connection = DisplayMapper.Connection(route.Target.Technology);
                var identity = WindowsIdentityEvidenceReader.Read(target.DevicePath, connection == DisplayConnection.Internal);
                var display = new DetectedDisplay(endpoints.Count + 1,
                    string.IsNullOrWhiteSpace(target.FriendlyName) ? target.DevicePath : target.FriendlyName.Trim(),
                    target.DevicePath, (route.Flags & 1) != 0, false, new(1, 1), new(1, 1), new(0, 0),
                    DisplayMapper.Orientation(route.Target.Rotation), connection, null, null);
                endpoints.Add(new(group.ToArray(), new(display, identity.Evidence,
                    new(connection, target.DevicePath, null, route.Target.Adapter.ToString(), null,
                        route.Source.Id, route.Target.Id, target.ConnectorInstance))));
            }
            return new(endpoints);
        }
        throw new DisplayDiscoveryException("Display topology kept changing while resolving all CCD targets.");
    }

    public int Set(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes, uint flags)
        => CcdNative.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, flags);

    private static void Check(int result, string operation)
    {
        if (result != 0) throw new DisplayDiscoveryException($"{operation} failed: {new Win32Exception(result).Message} (Windows error {result}).");
    }
}
