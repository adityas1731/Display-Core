using System.ComponentModel;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Platform.Windows.Displays;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Profiles;

internal sealed record CcdRecoveryConfiguration(CcdNative.PathInfo[] Paths, CcdNative.ModeInfo[] Modes);
internal sealed record CcdRecoverySnapshot(int ActiveTargets, int AvailableTargets,
    CcdRecoveryConfiguration ActiveConfiguration);

internal interface IDisplayRecoveryApi
{
    CcdRecoverySnapshot Read(CancellationToken cancellationToken);
    int SetExtended(uint flags);
    int Restore(CcdRecoveryConfiguration configuration, uint flags);
}

public sealed class WindowsDisplayRecoveryService : IDisplayRecoveryService
{
    private const int VerificationAttempts = 5;
    private static readonly TimeSpan VerificationDelay = TimeSpan.FromMilliseconds(300);
    // A topology-database validation has no caller-supplied modes for ALLOW_CHANGES
    // to adjust. Some display stacks reject that otherwise documented modifier with
    // ERROR_INVALID_PARAMETER, so use the canonical topology validation flags.
    private const uint ValidateExtendFlags = CcdNative.TopologyExtend | CcdNative.Validate;
    private const uint ApplyExtendFlags = CcdNative.TopologyExtend | CcdNative.Apply
        | CcdNative.PathPersistIfRequired;
    private const uint RestoreFlags = CcdNative.UseSupplied | CcdNative.Apply
        | CcdNative.AllowChanges | CcdNative.VirtualModeAware;

    private readonly IDisplayRecoveryApi _api;
    private readonly IDisplayProvider _discovery;
    private readonly IDisplayConvergenceSource? _convergence;
    private readonly TimeProvider _time;
    private readonly ILogger<WindowsDisplayRecoveryService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WindowsDisplayRecoveryService(IDisplayProvider discovery, IDisplayConvergenceSource? convergence = null,
        ILogger<WindowsDisplayRecoveryService>? logger = null)
        : this(new NativeDisplayRecoveryApi(), discovery, convergence, TimeProvider.System, logger) { }

    internal WindowsDisplayRecoveryService(IDisplayRecoveryApi api, IDisplayProvider discovery,
        IDisplayConvergenceSource? convergence, TimeProvider time,
        ILogger<WindowsDisplayRecoveryService>? logger = null)
    {
        _api = api;
        _discovery = discovery;
        _convergence = convergence;
        _time = time;
        _logger = FailureIsolatedLogger.Wrap(logger);
    }

    public async Task<DisplayRecoveryResult> RestoreAllDisplaysAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try { return await RestoreAllDisplaysCoreAsync(cancellationToken); }
        finally { _gate.Release(); }
    }

    private async Task<DisplayRecoveryResult> RestoreAllDisplaysCoreAsync(CancellationToken cancellationToken)
    {
        CcdRecoverySnapshot baseline;
        try { baseline = _api.Read(cancellationToken); }
        catch (DisplayDiscoveryException exception)
        {
            _logger.LogError(exception, "RESTORE_ALL preflight discovery failed.");
            return new(false, false, "DisplayCore couldn't inspect the connected displays.");
        }

        _logger.LogInformation("RESTORE_ALL requested; activeTargets={ActiveTargets}; availableTargets={AvailableTargets}.",
            baseline.ActiveTargets, baseline.AvailableTargets);
        if (baseline.AvailableTargets <= 1)
            return new(true, false, "Only one display is currently available; no topology change was needed.");
        if (baseline.ActiveTargets >= baseline.AvailableTargets)
            return new(true, false, "All connected displays are already active.");

        int result;
        try { result = _api.SetExtended(ValidateExtendFlags); }
        catch (Exception exception) when (exception is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            _logger.LogError(exception, "RESTORE_ALL SetDisplayConfig validation was unavailable.");
            return new(false, false, "Windows display-topology recovery is unavailable.");
        }
        if (result != 0)
        {
            _logger.LogWarning("RESTORE_ALL validation failed; returnCode={ReturnCode}.", result);
            return new(false, false, $"Windows couldn't validate an extended layout: {Message(result)}");
        }

        cancellationToken.ThrowIfCancellationRequested();
        try { result = _api.SetExtended(ApplyExtendFlags); }
        catch (Exception exception) when (exception is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            _logger.LogError(exception, "RESTORE_ALL SetDisplayConfig apply was unavailable after validation.");
            return await RollBackAsync(baseline, "Windows display-topology recovery became unavailable after validation.");
        }
        if (result != 0)
        {
            _logger.LogWarning("RESTORE_ALL apply returned an uncertain failure; returnCode={ReturnCode}.", result);
            return await RollBackAsync(baseline, $"Windows couldn't extend the display layout: {Message(result)}");
        }

        try
        {
            for (var attempt = 1; attempt <= VerificationAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (attempt > 1) await Task.Delay(VerificationDelay, _time, cancellationToken);
                try
                {
                    var current = _api.Read(cancellationToken);
                    if (current.ActiveTargets >= baseline.AvailableTargets)
                    {
                        await _discovery.GetDisplaysAsync(cancellationToken);
                        _convergence?.BeginConvergence();
                        _logger.LogInformation(
                            "RESTORE_ALL verified on attempt {Attempt}; activeTargets={ActiveTargets}; expectedTargets={ExpectedTargets}.",
                            attempt, current.ActiveTargets, baseline.AvailableTargets);
                        return new(true, true, "Windows restored the connected displays.", NativeMutationAttempted: true);
                    }
                }
                catch (DisplayDiscoveryException exception)
                {
                    _logger.LogWarning(exception, "RESTORE_ALL verification attempt {Attempt} failed.", attempt);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { return await RollBackAsync(baseline, "Display recovery was cancelled after Windows began changing the topology."); }
        return await RollBackAsync(baseline,
            "Windows did not confirm that all connected displays became active.");
    }

    private Task<DisplayRecoveryResult> RollBackAsync(CcdRecoverySnapshot baseline, string reason)
    {
        try
        {
            var code = _api.Restore(baseline.ActiveConfiguration, RestoreFlags);
            var restored = code == 0 && _api.Read(CancellationToken.None).ActiveTargets == baseline.ActiveTargets;
            _logger.Log(restored ? LogLevel.Warning : LogLevel.Critical,
                "RESTORE_ALL failed and rollback completed={RollbackSucceeded}; returnCode={ReturnCode}; reason={Reason}.",
                restored, code, reason);
            return Task.FromResult(new DisplayRecoveryResult(false, false,
                restored ? reason + " The previous layout was restored."
                    : reason + " DisplayCore couldn't restore the previous layout; check Windows Display settings.",
                NativeMutationAttempted: true, RollbackAttempted: true, RollbackSucceeded: restored));
        }
        catch (Exception exception)
        {
            _logger.LogCritical(exception, "RESTORE_ALL rollback threw after an uncertain topology mutation.");
            return Task.FromResult(new DisplayRecoveryResult(false, false,
                reason + " DisplayCore couldn't restore the previous layout; check Windows Display settings.",
                NativeMutationAttempted: true, RollbackAttempted: true, RollbackSucceeded: false));
        }
    }

    private static string Message(int error) =>
        $"{new Win32Exception(error).Message} (Windows error {error}).";
}

internal sealed class NativeDisplayRecoveryApi : IDisplayRecoveryApi
{
    public CcdRecoverySnapshot Read(CancellationToken cancellationToken)
    {
        var all = Query(CcdNative.QueryAllFlags, cancellationToken);
        var active = Query(CcdNative.QueryFlags, cancellationToken);
        var availableTargets = all.Paths.GroupBy(TargetKey)
            .Count(group => group.Any(path => path.Target.Available != 0 || (path.Flags & CcdNative.PathActive) != 0));
        var activeTargets = active.Paths.GroupBy(TargetKey)
            .Count(group => group.Any(path => (path.Flags & CcdNative.PathActive) != 0));
        return new(activeTargets, availableTargets, new(active.Paths, active.Modes));
    }

    public int SetExtended(uint flags) => CcdNative.SetDisplayConfigTopology(0, 0, 0, 0, flags);

    public int Restore(CcdRecoveryConfiguration configuration, uint flags) =>
        CcdNative.SetDisplayConfig((uint)configuration.Paths.Length, configuration.Paths,
            (uint)configuration.Modes.Length, configuration.Modes, flags);

    private static (CcdNative.PathInfo[] Paths, CcdNative.ModeInfo[] Modes) Query(
        uint flags, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = CcdNative.GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "GetDisplayConfigBufferSizes");
            var paths = new CcdNative.PathInfo[pathCount];
            var modes = new CcdNative.ModeInfo[modeCount];
            result = CcdNative.QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "QueryDisplayConfig");
            Array.Resize(ref paths, checked((int)pathCount));
            Array.Resize(ref modes, checked((int)modeCount));
            return (paths, modes);
        }
        throw new DisplayDiscoveryException("Display topology kept changing during recovery discovery.");
    }

    private static string TargetKey(CcdNative.PathInfo path) =>
        path.Target.Adapter + ":" + path.Target.Id;

    private static void Check(int result, string operation)
    {
        if (result != 0)
            throw new DisplayDiscoveryException(
                $"{operation} failed: {new Win32Exception(result).Message} (Windows error {result}).");
    }
}
