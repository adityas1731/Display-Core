using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Displays;

internal sealed record WindowsIdentityEvidence(DisplayIdentityEvidence Evidence, IReadOnlyList<DiagnosticField> Diagnostics, IReadOnlyList<string> Warnings);

/// <summary>Joins the opaque CCD interface path through SetupAPI; never constructs registry paths from topology IDs.</summary>
internal static class WindowsIdentityEvidenceReader
{
    internal static WindowsIdentityEvidence Read(string? monitorPath, bool isInternal)
    {
        var warnings = new List<string>();
        var evidence = new DisplayIdentityEvidence { IsInternal = isInternal };
        if (string.IsNullOrWhiteSpace(monitorPath))
            return Finish(evidence, ["Monitor interface path unavailable; device identity evidence could not be queried."]);
        using var devices = SetupDiCreateDeviceInfoList(0, 0);
        if (devices.IsInvalid) return Finish(evidence, [Error("SetupDiCreateDeviceInfoList")]);
        var deviceInterface = new DeviceData { Size = (uint)Marshal.SizeOf<DeviceData>() };
        if (!SetupDiOpenDeviceInterface(devices, monitorPath, 0, ref deviceInterface))
            return Finish(evidence, [Error("SetupDiOpenDeviceInterface")]);
        var device = new DeviceData { Size = (uint)Marshal.SizeOf<DeviceData>() };
        // Documented query-only form populates SP_DEVINFO_DATA even when returning INSUFFICIENT_BUFFER.
        var detailResult = SetupDiGetDeviceInterfaceDetail(devices, ref deviceInterface, 0, 0, out _, ref device);
        if (!detailResult && Marshal.GetLastWin32Error() != 122)
            return Finish(evidence, [Error("SetupDiGetDeviceInterfaceDetail")]);
        var instance = new StringBuilder(512);
        if (SetupDiGetDeviceInstanceId(devices, ref device, instance, (uint)instance.Capacity, out _))
            evidence = evidence with { DeviceInstanceId = instance.ToString(), MonitorPathCorrelated = true };
        else warnings.Add(Error("SetupDiGetDeviceInstanceId"));

        var hardware = new byte[4096];
        if (SetupDiGetDeviceRegistryProperty(devices, ref device, 1, out var regType, hardware, (uint)hardware.Length, out var size)
            && regType == 7 && size <= hardware.Length && size % 2 == 0)
        {
            var ids = Encoding.Unicode.GetString(hardware, 0, (int)size).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            evidence = evidence with { HardwareIds = ids };
            foreach (var id in ids)
            {
                var model = Regex.Match(id, @"^(?:MONITOR|DISPLAY)\\([A-Z]{3})([0-9A-F]{4})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!model.Success) continue;
                evidence = evidence with { Manufacturer = model.Groups[1].Value.ToUpperInvariant(), Product = model.Groups[2].Value.ToUpperInvariant() };
                break;
            }
        }
        else warnings.Add("PnP hardware IDs unavailable.");

        var capabilities = new byte[4];
        if (SetupDiGetDeviceRegistryProperty(devices, ref device, 15, out regType, capabilities, 4, out size)
            && regType == 4 && size == 4)
            evidence = evidence with { DeviceInstanceIsUnique = (BitConverter.ToUInt32(capabilities) & 0x10) != 0 }; // CM_DEVCAP_UNIQUEID

        var containerKey = new PropertyKey { Format = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), Id = 2 };
        var container = new byte[16];
        if (SetupDiGetDeviceProperty(devices, ref device, ref containerKey, out var propertyType, container, 16, out size, 0)
            && propertyType == 13 && size == 16)
        {
            var id = new Guid(container);
            // All-zero/all-one values are not useful identities. Internal panels often share the machine's container.
            if (id != Guid.Empty && id != new Guid("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"))
                evidence = evidence with { ContainerId = id.ToString("D") };
        }
        else warnings.Add("Device container ID unavailable.");

        // Windows does not expose a universal EDID device property. Isolate the monitor driver's hardware-key contract.
        // SetupAPI chooses the key. Read-only access; no hardcoded HKLM/Enum path and no device/registry writes.
        using var hardwareKey = SetupDiOpenDevRegKey(devices, ref device, 1, 0, 1, 0x20019);
        if (!hardwareKey.IsInvalid)
        {
            try
            {
                using var key = RegistryKey.FromHandle(hardwareKey);
                var bytes = key.GetValue("EDID") as byte[];
                using var overrides = key.OpenSubKey("EDID_OVERRIDE", writable: false);
                if (overrides is not null)
                {
                    warnings.Add("Driver EDID override present; identity evidence may describe an override rather than the physical endpoint.");
                    // Do not promote overridden serials to physical proof.
                    bytes = null;
                }
                var parsed = EdidIdentityReader.Parse(bytes);
                if (parsed is not null)
                    evidence = parsed with
                    {
                        DeviceInstanceId = evidence.DeviceInstanceId, ContainerId = evidence.ContainerId,
                        DeviceInstanceIsUnique = evidence.DeviceInstanceIsUnique,
                        HardwareIds = evidence.HardwareIds, IsInternal = isInternal,
                        MonitorPathCorrelated = evidence.MonitorPathCorrelated
                    };
                else warnings.Add("EDID base block unavailable/invalid/overridden; no EDID serial identity evidence used.");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { warnings.Add("EDID could not be read: " + exception.Message); }
        }
        else warnings.Add(Error("SetupDiOpenDevRegKey (EDID read)"));
        return Finish(evidence, warnings);
    }

    private static WindowsIdentityEvidence Finish(DisplayIdentityEvidence e, IReadOnlyList<string> warnings) => new(e,
        new DiagnosticField[]
        {
            new("Identity manufacturer / product", $"{Value(e.Manufacturer)} / {Value(e.Product)}"),
            new("EDID text serial", Value(e.SerialNumber)),
            new("EDID numeric serial (hex)", Value(e.NumericSerial)),
            new("EDID base SHA-256 (not unique identity)", Value(e.EdidHash)),
            new("Device instance ID", Value(e.DeviceInstanceId)),
            new("Device instance marked unique (driver capability)", e.DeviceInstanceIsUnique.ToString()),
            new("Device container ID", Value(e.ContainerId)),
            new("PnP hardware IDs", e.HardwareIds.Length == 0 ? "Unavailable" : string.Join("; ", e.HardwareIds)),
            new("Internal panel (driver-reported)", e.IsInternal.ToString()),
            new("CCD monitor path correlated to device node", e.MonitorPathCorrelated.ToString())
        }, warnings);
    private static string Value(string? value) => string.IsNullOrWhiteSpace(value) ? "Unavailable" : value;
    private static string Error(string operation) => $"{operation}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}";

    // SP_DEVICE_INTERFACE_DATA and SP_DEVINFO_DATA have the same ABI layout, but different field semantics.
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceData { public uint Size; public Guid ClassGuid; public uint FlagsOrDevInst; public nuint Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    private sealed class DeviceInfoHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public DeviceInfoHandle() : base(true) { }
        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern DeviceInfoHandle SetupDiCreateDeviceInfoList(nint classGuid, nint parent);
    [DllImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint devices);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiOpenDeviceInterfaceW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInterface(DeviceInfoHandle devices, string path, uint flags, ref DeviceData data);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(DeviceInfoHandle devices, ref DeviceData data, nint detail, uint size, out uint required, ref DeviceData device);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInstanceIdW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceId(DeviceInfoHandle devices, ref DeviceData device, StringBuilder instance, uint size, out uint required);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryProperty(DeviceInfoHandle devices, ref DeviceData device, uint property, out uint type, [Out] byte[] data, uint size, out uint required);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceProperty(DeviceInfoHandle devices, ref DeviceData device, ref PropertyKey key, out uint type, [Out] byte[] data, uint size, out uint required, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern SafeRegistryHandle SetupDiOpenDevRegKey(DeviceInfoHandle devices, ref DeviceData device, uint scope, uint profile, uint type, uint access);
}
