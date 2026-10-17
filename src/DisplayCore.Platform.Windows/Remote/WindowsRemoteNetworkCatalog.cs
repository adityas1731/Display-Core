using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using DisplayCore.Remote;
using Microsoft.Extensions.Logging;
using DisplayCore.Application.Diagnostics;

namespace DisplayCore.Platform.Windows.Remote;

/// <summary>Fail closed unless both physical hardware and Windows' trusted network category are confirmed.</summary>
public sealed class WindowsRemoteNetworkCatalog(ILogger<WindowsRemoteNetworkCatalog> logger) : IRemoteNetworkCatalog
{
    private readonly ILogger _logger = FailureIsolatedLogger.Wrap(logger);
    private string? _lastDiagnosticSnapshot;
    public IReadOnlyList<RemoteNetworkCandidate> Candidates { get; private set; } = [];
    public string? DiscoveryFailure { get; private set; }
    public Task<IReadOnlyList<RemoteLanInterface>> GetAsync(CancellationToken ct = default) => Task.Run<IReadOnlyList<RemoteLanInterface>>(() =>
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var physical = PhysicalAdapters();
            var categories = AdapterCategories();
            var candidates = new List<RemoteNetworkCandidate>();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var properties = n.GetIPProperties();
                    var hardware = Guid.TryParse(n.Id, out var id) && physical.Contains(id);
                    var category = categories.GetValueOrDefault(id, "Unknown");
                    var gateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                        && !g.Address.Equals(System.Net.IPAddress.Any));
                    var ipv4 = properties.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).ToArray();
                    foreach (var a in ipv4)
                        candidates.Add(new(n.Id, n.Name, n.Description, n.NetworkInterfaceType.ToString(),
                            n.OperationalStatus.ToString(), category, a.Address, a.PrefixLength, hardware, gateway,
                            a.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred));
                    if (ipv4.Length == 0) candidates.Add(new(n.Id, n.Name, n.Description, n.NetworkInterfaceType.ToString(),
                        n.OperationalStatus.ToString(), category, null, 0, hardware, gateway));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // A broken tunnel's address query must not hide a healthy physical Wi-Fi interface.
                    _logger.LogWarning("REMOTE network_candidate_rejected interface={Interface} reason=AdapterQueryFailed type={ErrorType}",
                        n.Name, exception.GetType().Name);
                }
            }
            Candidates = candidates.ToArray(); DiscoveryFailure = null;
            LogCandidates();
            return candidates.Where(n => n.Eligible is not null).OrderByDescending(n => n.GatewayPresent)
                .ThenBy(n => n.Name).ThenBy(n => n.Address!.ToString()).Select(n => n.Eligible!).ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Candidates = []; DiscoveryFailure = "NetworkDiscoveryFailed";
            _logger.LogWarning("REMOTE network_classification_unavailable reason=NetworkDiscoveryFailed type={ErrorType}", exception.GetType().Name);
            return [];
        }
    }, ct);

    private void LogCandidates()
    {
        var snapshot = string.Join("|", Candidates.Select(n => n.ToString()));
        if (_lastDiagnosticSnapshot == snapshot) return; // Avoid repeating unchanged discovery every five seconds.
        _lastDiagnosticSnapshot = snapshot;
        foreach (var n in Candidates)
            _logger.LogInformation("REMOTE {Event} interface={Interface} description={Description} type={InterfaceType} status={Status} category={Category} address={Address} prefix={PrefixLength} gateway={Gateway} reason={Reason}",
                n.Rejection is null ? "network_candidate" : "network_candidate_rejected", n.Name, n.Description, n.Type,
                n.Status, n.Category, n.Address?.ToString() ?? "None", n.PrefixLength, n.GatewayPresent ? "Present" : "Absent", n.Rejection ?? "Eligible");
    }

    private static HashSet<Guid> PhysicalAdapters()
    {
        using var query = new ManagementObjectSearcher("SELECT GUID, PNPDeviceID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE");
        query.Options.Timeout = TimeSpan.FromSeconds(3);
        using var results = query.Get();
        var ids = new HashSet<Guid>();
        foreach (ManagementObject adapter in results)
        {
            using (adapter)
            {
                var hardware = adapter["PNPDeviceID"] as string;
                if (hardware is not null && (hardware.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)
                    || hardware.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
                    && Guid.TryParse(adapter["GUID"] as string, out var id)) ids.Add(id);
            }
        }
        return ids;
    }
    private Dictionary<Guid, string> AdapterCategories()
    {
        object? manager = null, connections = null;
        var categories = new Dictionary<Guid, string>();
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), true)!);
            connections = ((dynamic)manager!).GetNetworkConnections();
            foreach (object connection in (System.Collections.IEnumerable)connections)
            {
                object? network = null;
                Guid? adapterId = null;
                try
                {
                    var current = (IReadOnlyNetworkConnection)connection;
                    if (!current.GetIsConnected()) continue;
                    adapterId = current.GetAdapterId();
                    network = current.GetNetwork();
                    // NLM_NETWORK_CATEGORY_PRIVATE only. Public and domain networks are not silently opted in.
                    var category = (int)((dynamic)network).GetCategory() switch { 0 => "Public", 1 => "Private", 2 => "Domain", _ => "Unknown" };
                    if (categories.TryGetValue(adapterId.Value, out var previous) && previous != category)
                        categories[adapterId.Value] = "Ambiguous";
                    else categories[adapterId.Value] = category;
                }
                catch (Exception exception)
                {
                    if (adapterId is { } id) categories[id] = "Unknown";
                    _logger.LogWarning("REMOTE network_candidate_rejected reason=NetworkCategoryQueryFailed type={ErrorType}", exception.GetType().Name);
                }
                finally { Release(network); Release(connection); }
            }
            return categories; // Ambiguous simultaneous categories on an adapter are not trusted.
        }
        finally { Release(connections); Release(manager); }
    }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    // GUID retval is not Automation-compatible: call this slot through the early-bound COM vtable,
    // not dynamic IDispatch (which returns E_INVALIDARG for GetAdapterId on Windows).
    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IReadOnlyNetworkConnection
    {
        [return: MarshalAs(UnmanagedType.Interface)] object GetNetwork();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool GetIsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool GetIsConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }
}
