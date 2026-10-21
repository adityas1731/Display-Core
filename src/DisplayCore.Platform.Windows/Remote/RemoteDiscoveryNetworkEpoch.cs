using System.Runtime.InteropServices;

namespace DisplayCore.Platform.Windows.Remote;

internal sealed class RemoteDiscoveryNetworkEpoch(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly object _gate = new();
    private DateTimeOffset? _pending;
    private long _generation;
    internal void Signal() { lock (_gate) _pending = _time.GetUtcNow(); }
    internal long Generation
    {
        get
        {
            lock (_gate)
            {
                if (_pending is { } since && _time.GetUtcNow() - since >= TimeSpan.FromMilliseconds(500))
                { _generation++; _pending = null; }
                return _generation;
            }
        }
    }
}

// Native callbacks only copy the changed interface index and invalidate an epoch.
// All network classification, socket teardown and republishing runs under the controller gate.
internal sealed class WindowsDiscoveryNetworkWatch : IDisposable
{
    private readonly Action _changed;
    private readonly int _index4, _index6;
    private readonly ChangeCallback _interfaceCallback, _addressCallback;
    private readonly PowerCallback _powerCallback;
    private IntPtr _interfaceHandle, _addressHandle, _powerHandle, _powerParameters;
    private int _disposed;
    internal WindowsDiscoveryNetworkWatch(int index4, int index6, Action changed)
    {
        _index4 = index4; _index6 = index6; _changed = changed;
        _interfaceCallback = (_, row, _) => Notify(row == IntPtr.Zero ? 0 : Marshal.PtrToStructure<InterfacePrefix>(row).Index);
        _addressCallback = (_, row, _) => Notify(row == IntPtr.Zero ? 0 : Marshal.PtrToStructure<AddressPrefix>(row).Index);
        _powerCallback = (_, type, _) => { NotifyPower(type); return 0; };
        try
        {
            Check(NotifyIpInterfaceChange(0, _interfaceCallback, IntPtr.Zero, false, out _interfaceHandle));
            Check(NotifyUnicastIpAddressChange(0, _addressCallback, IntPtr.Zero, false, out _addressHandle));
            _powerParameters = Marshal.AllocHGlobal(Marshal.SizeOf<PowerParameters>());
            Marshal.StructureToPtr(new PowerParameters { Callback = Marshal.GetFunctionPointerForDelegate(_powerCallback) }, _powerParameters, false);
            _powerHandle = RegisterSuspendResumeNotification(_powerParameters, 2);
            if (_powerHandle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        }
        catch { Dispose(); throw; }
    }
    internal void Notify(uint index)
    {
        if (Volatile.Read(ref _disposed) == 0 && index != 0 && (index == _index4 || index == _index6)) _changed();
    }
    internal void NotifyPower(uint type)
    {
        // PBT_APMRESUMESUSPEND and PBT_APMRESUMEAUTOMATIC. Suspension itself
        // does not rebuild a publisher immediately before the machine sleeps.
        if (type is 7 or 18 && Volatile.Read(ref _disposed) == 0) _changed();
    }
    private static void Check(uint result) { if (result != 0) throw new System.ComponentModel.Win32Exception((int)result); }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // Never called from a notification callback; cancellation waits for callbacks to finish.
        if (_interfaceHandle != IntPtr.Zero) CancelMibChangeNotify2(_interfaceHandle);
        if (_addressHandle != IntPtr.Zero) CancelMibChangeNotify2(_addressHandle);
        if (_powerHandle != IntPtr.Zero) UnregisterSuspendResumeNotification(_powerHandle);
        if (_powerParameters != IntPtr.Zero) Marshal.FreeHGlobal(_powerParameters);
        GC.KeepAlive(_interfaceCallback); GC.KeepAlive(_addressCallback); GC.KeepAlive(_powerCallback);
    }
    [StructLayout(LayoutKind.Sequential)] private struct InterfacePrefix { public ushort Family; public ulong Luid; public uint Index; }
    [StructLayout(LayoutKind.Sequential)] private struct AddressPrefix
    {
        // SOCKADDR_INET is 28 bytes, followed by the naturally aligned NET_LUID.
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 28)] public byte[] Address;
        public ulong Luid; public uint Index;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PowerParameters { public IntPtr Callback, Context; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void ChangeCallback(IntPtr context, IntPtr row, int notification);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint PowerCallback(IntPtr context, uint type, IntPtr setting);
    [DllImport("iphlpapi.dll")] private static extern uint NotifyIpInterfaceChange(ushort family, ChangeCallback callback, IntPtr context, [MarshalAs(UnmanagedType.U1)] bool initial, out IntPtr handle);
    [DllImport("iphlpapi.dll")] private static extern uint NotifyUnicastIpAddressChange(ushort family, ChangeCallback callback, IntPtr context, [MarshalAs(UnmanagedType.U1)] bool initial, out IntPtr handle);
    [DllImport("iphlpapi.dll")] private static extern uint CancelMibChangeNotify2(IntPtr handle);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterSuspendResumeNotification(IntPtr recipient, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterSuspendResumeNotification(IntPtr handle);
}
