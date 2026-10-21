using System.Net.Sockets;
using System.Net;
using System.Runtime.InteropServices;
using DisplayCore.Remote;
using Microsoft.Win32.SafeHandles;

namespace DisplayCore.Platform.Windows.Remote;

// Multiple responders can receive multicast, but Windows delivers a shared-port
// unicast query to only one socket. Tell an existing Bonjour daemon about our A
// record rather than assuming our second port-5353 socket can receive that query.
// Bonjour generates its own NSEC answers; do not register synthetic HTTPS records.
internal sealed class BonjourRemoteRegistration : IAsyncDisposable
{
    internal interface IApi : IDisposable
    {
        bool Register(string hostname, int index, byte[] address, Action<int> callback);
        void Process();
    }

    private readonly IApi _api;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _pump = Task.CompletedTask;
    private int _failure;
    internal RemoteDiscoveryOutcome? Failure => Volatile.Read(ref _failure) switch
    { 1 => RemoteDiscoveryOutcome.Conflict, 2 => RemoteDiscoveryOutcome.Unavailable, _ => null };

    private BonjourRemoteRegistration(IApi api) => _api = api;

    internal static async Task<BonjourRemoteRegistration?> StartAsync(string hostname, int index,
        byte[] address, CancellationToken ct, IApi? api = null)
    {
        var registration = new BonjourRemoteRegistration(api ?? new NativeApi());
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!WindowsRemoteDiscovery.ValidHostname(hostname) || index <= 0 || address.Length != 4
                || !RemoteNetwork.IsPrivate(new IPAddress(address)))
                throw new ArgumentException("Invalid selected-interface DNS registration.");
            if (!registration._api.Register(hostname, index, address, registration.OnResult))
            { await registration.DisposeAsync(); return null; }
            registration._pump = Task.Run(registration.Process);
            await registration._ready.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
            return registration;
        }
        catch { await registration.DisposeAsync(); throw; }
    }

    private void OnResult(int error)
    {
        if (error != 0) Interlocked.CompareExchange(ref _failure, error == -65548 ? 1 : 2, 0);
        _ready.TrySetResult();
    }

    private void Process()
    {
        try { while (!_stop.IsCancellationRequested && Failure is null) _api.Process(); }
        catch { OnResult(-1); }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _pump;
        _api.Dispose(); // Closing the DNS-SD connection withdraws its records, also on process exit.
        _stop.Dispose();
    }

    private sealed class NativeApi : IApi
    {
        private IntPtr _connection;
        private Socket? _socket;
        private RegisterCallback? _callback;

        public bool Register(string hostname, int index, byte[] address, Action<int> callback)
        {
            int error;
            try { error = DNSServiceCreateConnection(out _connection); }
            // Bonjour is optional; use the managed responder when it isn't installed/running.
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            { return false; }
            if (error == -65563) return false; // kDNSServiceErr_ServiceNotRunning
            Check(error);
            var descriptor = DNSServiceRefSockFD(_connection);
            if (descriptor == -1) throw new InvalidOperationException("Bonjour connection has no event socket.");
            _socket = new Socket(new SafeSocketHandle(new IntPtr(descriptor), ownsHandle: false));
            _callback = (_, _, _, result, _) => callback(result);
            // Unique record, explicitly scoped to the already validated physical Private NIC.
            Check(DNSServiceRegisterRecord(_connection, out _, 0x20, (uint)index, hostname + ".",
                1, 1, 4, address, 120, _callback, IntPtr.Zero));
            return true;
        }

        public void Process()
        {
            if (_socket!.Poll(100_000, SelectMode.SelectRead)) Check(DNSServiceProcessResult(_connection));
        }

        private static void Check(int error)
        {
            if (error != 0) throw new InvalidOperationException("Bonjour registration unavailable (" + error + ").");
        }

        public void Dispose()
        {
            if (_connection != IntPtr.Zero) { DNSServiceRefDeallocate(_connection); _connection = IntPtr.Zero; }
            _socket?.Dispose();
            GC.KeepAlive(_callback);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void RegisterCallback(IntPtr service, IntPtr record, uint flags, int error, IntPtr context);
        // Never resolve a DLL from the working directory, PATH or a downloaded copy.
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dnssd.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int DNSServiceCreateConnection(out IntPtr service);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dnssd.dll", CallingConvention = CallingConvention.Winapi, CharSet = CharSet.Ansi)]
        private static extern int DNSServiceRegisterRecord(IntPtr service, out IntPtr record, uint flags, uint index,
            string name, ushort type, ushort recordClass, ushort length, byte[] data, uint ttl, RegisterCallback callback, IntPtr context);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dnssd.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int DNSServiceRefSockFD(IntPtr service);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dnssd.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int DNSServiceProcessResult(IntPtr service);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dnssd.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern void DNSServiceRefDeallocate(IntPtr service);
    }
}
