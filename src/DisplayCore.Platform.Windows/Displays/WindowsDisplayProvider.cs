using System.ComponentModel;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Core.Displays;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Displays;

public sealed class WindowsDisplayProvider : IDisplayProvider
{
    private readonly ILogger<WindowsDisplayProvider> _logger;

    public WindowsDisplayProvider(ILogger<WindowsDisplayProvider>? logger = null) =>
        _logger = FailureIsolatedLogger.Wrap(logger);

    public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => Enumerate(_logger, cancellationToken), cancellationToken);

    private static DisplaySnapshot Enumerate(ILogger logger, CancellationToken cancellationToken)
    {
        logger.LogDebug("Native CCD display discovery started with QueryDisplayConfig flags 0x{QueryFlags:X}.",
            CcdNative.QueryFlags);
        // Buffer counts can change between these calls. Bound retries to avoid hanging during churn.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = CcdNative.GetDisplayConfigBufferSizes(CcdNative.QueryFlags, out var pathCount, out var modeCount);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "GetDisplayConfigBufferSizes");
            var paths = new CcdNative.PathInfo[pathCount];
            var modes = new CcdNative.ModeInfo[modeCount];
            result = CcdNative.QueryDisplayConfig(CcdNative.QueryFlags, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "QueryDisplayConfig");
            Array.Resize(ref modes, checked((int)modeCount));
            logger.LogDebug("QueryDisplayConfig returned {PathCount} paths and {ModeCount} modes.", pathCount, modeCount);
            var entries = new List<DisplayEntry>();
            var warnings = new List<string>();
            var desktopMonitors = DesktopMonitors.Read();
            for (var i = 0; i < pathCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = paths[i];
                if ((path.Flags & 1) == 0) continue;
                var sourceMode = DisplayMapper.SourceMode(path, modes);
                var source = new CcdNative.SourceName
                {
                    Header = CcdNative.CreateHeader<CcdNative.SourceName>(1, path.Source.Adapter, path.Source.Id)
                };
                var target = new CcdNative.TargetName
                {
                    Header = CcdNative.CreateHeader<CcdNative.TargetName>(2, path.Target.Adapter, path.Target.Id)
                };
                var adapter = new CcdNative.AdapterName
                {
                    Header = CcdNative.CreateHeader<CcdNative.AdapterName>(4, path.Target.Adapter, 0)
                };
                var sourceError = CcdNative.GetSourceName(ref source);
                var targetError = CcdNative.GetTargetName(ref target);
                var adapterError = CcdNative.GetAdapterName(ref adapter);
                AddWarning(sourceError, "source name", i + 1, warnings);
                AddWarning(targetError, "target name/identity", i + 1, warnings);
                AddWarning(adapterError, "adapter identity", i + 1, warnings);
                DesktopGeometry? desktop = null;
                if (sourceError == 0 && source.Name is not null) desktopMonitors.TryGetValue(source.Name, out desktop);
                if (desktop is null)
                    warnings.Add($"Display {i + 1}: no matching desktop monitor. Geometry and primary state use the CCD source fallback; refresh after the topology settles.");
                var display = DisplayMapper.Map(
                    DisplayMapper.WindowsDisplayNumber(sourceError == 0 ? source.Name : null, i + 1),
                    path, sourceMode,
                    targetError == 0 ? target.FriendlyName : null,
                    targetError == 0 ? target.DevicePath : null,
                    sourceError == 0 ? source.Name : null, desktop);
                var diagnostics = new List<DiagnosticField>
                {
                    new("Enumeration ID (not persistent)", display.EnumerationId.ToString()),
                    new("Windows friendly name", targetError == 0 ? Value(target.FriendlyName) : "Unavailable"),
                    new("Monitor device path", Value(display.DeviceIdentity)),
                    new("Source device name", sourceError == 0 ? Value(source.Name) : "Unavailable"),
                    new("Source adapter LUID", path.Source.Adapter.ToString()),
                    new("Target adapter LUID", path.Target.Adapter.ToString()),
                    new("Source ID", path.Source.Id.ToString()),
                    new("Target ID", path.Target.Id.ToString()),
                    new("Target adapter device path", adapterError == 0 ? Value(adapter.DevicePath) : "Unavailable"),
                    new("Output technology", $"{DisplayMapper.TechnologyName(path.Target.Technology)} ({path.Target.Technology})"),
                    new("CCD source buffer size (raw)", $"{sourceMode.Width} × {sourceMode.Height}"),
                    new("CCD source position (raw)", $"X={sourceMode.X}, Y={sourceMode.Y}"),
                    new("Desktop resolution (physical pixels)", $"{display.Resolution.Width} × {display.Resolution.Height}"),
                    new("Desktop position", $"X={display.Position.X}, Y={display.Position.Y}"),
                    new("Geometry / primary evidence", desktop is null ? "CCD source fallback" : "GetMonitorInfo, matched by CCD source name"),
                    new("Path refresh rational", $"{path.Target.RefreshRate.Numerator}/{path.Target.RefreshRate.Denominator}"),
                    new("Rotation", $"{display.Orientation} (native {path.Target.Rotation})"),
                    new("Primary desktop source", display.IsPrimary.ToString()),
                    new("Active / target available", $"{display.IsActive} / {path.Target.Available != 0}"),
                    new("Connector instance", targetError == 0 ? target.ConnectorInstance.ToString() : "Unavailable"),
                    new("Name flags", targetError == 0 ? $"0x{target.Flags:X8}" : "Unavailable"),
                    new("EDID manufacturer / product (raw)", targetError == 0 && (target.Flags & 4) != 0
                        ? $"0x{target.Manufacturer:X4} / 0x{target.Product:X4}" : "Unavailable / not valid"),
                    new("PnP manufacturer / model", $"{Value(display.ManufacturerCode)} / {Value(display.ModelCode)}"),
                    new("Path / source / target flags", $"0x{path.Flags:X} / 0x{path.Source.StatusFlags:X} / 0x{path.Target.StatusFlags:X}"),
                    new("Source / target mode index (raw)", $"0x{path.Source.ModeIndex:X8} / 0x{path.Target.ModeIndex:X8}"),
                    new("Scaling / scan line ordering (raw)", $"{path.Target.Scaling} / {path.Target.ScanLineOrdering}")
                };
                var identity = WindowsIdentityEvidenceReader.Read(display.DeviceIdentity, display.Connection == DisplayConnection.Internal);
                diagnostics.AddRange(identity.Diagnostics);
                warnings.AddRange(identity.Warnings.Select(w => $"Display {i + 1}: {w}"));
                entries.Add(new(display, diagnostics.AsReadOnly())
                {
                    IdentityEvidence = identity.Evidence,
                    ConnectionEvidence = new(display.Connection, display.DeviceIdentity, adapterError == 0 ? adapter.DevicePath : null,
                        path.Target.Adapter.ToString(), sourceError == 0 ? source.Name : null, path.Source.Id, path.Target.Id,
                        targetError == 0 ? target.ConnectorInstance : null)
                    {
                        SourceAdapterId = path.Source.Adapter.ToString()
                    }
                });
            }
            // Mirrored targets deliberately remain separate, even when they share a source.
            logger.LogDebug("Native CCD discovery completed with {ActiveDisplayCount} active displays and {WarningCount} warnings.",
                entries.Count, warnings.Count);
            foreach (var warning in warnings) logger.LogWarning("Display discovery warning: {Warning}", warning);
            return new(DateTimeOffset.Now, entries.AsReadOnly(), warnings.AsReadOnly());
        }
        throw new DisplayDiscoveryException("Display topology kept changing during discovery (five buffer retries). Wait a moment and refresh.");
    }

    private static string Value(string? value) => string.IsNullOrWhiteSpace(value) ? "Unavailable" : value;

    private static void Check(int code, string operation)
    {
        if (code != 0) throw new DisplayDiscoveryException($"{operation} failed: {new Win32Exception(code).Message} (Windows error {code}). Ensure this is an interactive Windows desktop session.", new Win32Exception(code));
    }

    private static void AddWarning(int code, string field, int display, List<string> warnings)
    {
        if (code != 0) warnings.Add($"Display {display}: could not read {field}: {new Win32Exception(code).Message} (Windows error {code}).");
    }
}
