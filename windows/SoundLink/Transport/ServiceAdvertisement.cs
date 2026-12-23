using System;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SoundLink.Transport;

// Use Windows' DNS client so we do not need an extra listener on multicast port 5353.
// Keep each native request alive until completion, including during rapid off/on toggles.
internal sealed class ServiceAdvertisement
{
    private CancellationTokenSource? _stop;
    private Task _previous = Task.CompletedTask;

    internal void Start(int port, string fingerprint)
    {
        if (!OperatingSystem.IsWindows()) return;
        _stop = new();
        _previous = PublishAsync(_previous, _stop.Token, port, fingerprint);
    }

    internal async Task StopAsync()
    {
        if (_stop is not { } lifetime) return;
        _stop = null;
        var published = _previous;
        lifetime.Cancel();
        try { await published.ConfigureAwait(false); }
        finally { lifetime.Dispose(); }
    }

    private static async Task PublishAsync(Task previous, CancellationToken ct, int port, string id)
    {
        await previous.ConfigureAwait(false);
        if (ct.IsCancellationRequested) return;
        IntPtr instance = IntPtr.Zero;
        try
        {
            string computer = Dns.GetHostName().Split('.')[0];
            instance = DnsServiceConstructInstance(computer + "._soundlink._tcp.local", computer + ".local",
                IntPtr.Zero, IntPtr.Zero, checked((ushort)port), 0, 0, 2, ["id", "v"], [id, "1"]);
            if (instance == IntPtr.Zero) throw new InvalidOperationException("无法创建 DNS-SD 服务");
            while (!ct.IsCancellationRequested)
            {
                var result = await RegisterUntilStoppedAsync(instance, ct, DnsServiceRegister,
                    DnsServiceDeRegister).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                Trace.TraceWarning("DNS-SD registration status {0}. Retrying.", result);
                await Task.Delay(30_000, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // The HTTPS listener is independent. Manual connection by IP still works.
            Trace.TraceWarning("DNS-SD unavailable: {0}", ex.Message);
        }
        finally { if (instance != IntPtr.Zero) DnsServiceFreeInstance(instance); }
    }

    // DnsServiceDeRegister takes the very same DNS_SERVICE_REGISTER_REQUEST
    // passed to DnsServiceRegister. Its memory, context and callback must span
    // both asynchronous calls, even if Stop arrives during registration.
    internal static async Task<uint> RegisterUntilStoppedAsync(IntPtr instance, CancellationToken ct,
        Func<IntPtr, IntPtr, uint> register, Func<IntPtr, IntPtr, uint> deregister)
    {
        const uint DnsRequestPending = 9506;
        var results = Channel.CreateUnbounded<uint>(new UnboundedChannelOptions { SingleReader = true });
        GCHandle handle = default;
        var address = Marshal.AllocHGlobal(Marshal.SizeOf<Registration>());
        try
        {
            handle = GCHandle.Alloc(new CallbackState(instance, results.Writer));
            var request = new Registration
            {
                Version = 1, Instance = instance,
                Callback = Marshal.GetFunctionPointerForDelegate(CompleteCallback),
                Context = GCHandle.ToIntPtr(handle)
            };
            Marshal.StructureToPtr(request, address, false);
            async Task<uint> FinishAsync(uint status) => status == DnsRequestPending
                ? await results.Reader.ReadAsync().ConfigureAwait(false) : status;

            // The cancellation token only stops the advertisement lifetime.
            // Never cancel a pending native callback and free its context early.
            var status = await FinishAsync(register(address, IntPtr.Zero)).ConfigureAwait(false);
            if (status != 0) return status;
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            status = await FinishAsync(deregister(address, IntPtr.Zero)).ConfigureAwait(false);
            if (status != 0) Trace.TraceWarning("DNS-SD deregistration status {0}", status);
            return status;
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            if (handle.IsAllocated) handle.Free();
        }
    }

    private sealed record CallbackState(IntPtr Original, ChannelWriter<uint> Writer);

    private static readonly Completed CompleteCallback = (status, context, instance) =>
    {
        var state = (CallbackState)GCHandle.FromIntPtr(context).Target!;
        // Windows returns an owned copy. The original is released by PublishAsync.
        if (instance != IntPtr.Zero && instance != state.Original) DnsServiceFreeInstance(instance);
        state.Writer.TryWrite(status);
    };

    [StructLayout(LayoutKind.Sequential)]
    internal struct Registration
    {
        public uint Version, InterfaceIndex;
        public IntPtr Instance, Callback, Context, Credentials;
        public int UnicastEnabled;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void Completed(uint status, IntPtr context, IntPtr instance);

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr DnsServiceConstructInstance(string name, string host,
        IntPtr ipv4, IntPtr ipv6, ushort port, ushort priority, ushort weight, uint count,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 7)] string[] keys,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 7)] string[] values);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern uint DnsServiceRegister(IntPtr request, IntPtr cancel);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern uint DnsServiceDeRegister(IntPtr request, IntPtr cancel);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern void DnsServiceFreeInstance(IntPtr instance);
}
