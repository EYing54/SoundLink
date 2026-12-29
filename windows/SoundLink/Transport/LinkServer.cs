using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SoundLink.Media;

namespace SoundLink.Transport;

public sealed class LinkServer : IAsyncDisposable
{
    private readonly LinkIdentity _identity;
    private readonly bool _loopbackOnly;
    private readonly object _gate = new();
    private readonly HashSet<Peer> _online = [];
    private const int MaxLibraryReadsPerPeer = 4;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly ServiceAdvertisement _advertisement = new();
    private WebApplication? _app;
    private Pairing? _pairing;
    private readonly PairingBudget _budget = new();
    private long _activity;
    private bool _active;
    // A new handshake records this generation before any asynchronous work.
    // Revoking one phone must not interrupt the others, even mid-handshake.
    private long _generation, _invalidated;
    private readonly Dictionary<string, long> _revoked = new();
    private bool _disposed;

    private sealed class Pairing(string phone, CancellationToken parent) : IDisposable
    {
        internal readonly string Phone = phone;
        internal string Code { get; } = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
        internal long Expiry { get; } = Environment.TickCount64 + 15_000;
        internal readonly CancellationTokenSource Deadline = CancellationTokenSource.CreateLinkedTokenSource(parent);
        public void Dispose() => Deadline.Dispose();
    }

    // One shared budget, even when clients change their signing key or IP.
    internal sealed class PairingBudget
    {
        private readonly Queue<long> _started = new();
        internal bool TryStart(long now)
        {
            while (_started.TryPeek(out var time) && now - time >= 60_000) _started.Dequeue();
            if (_started.Count >= 5) return false;
            _started.Enqueue(now);
            return true;
        }
    }

    public LinkServer() => _identity = new LinkIdentity();

    // Test servers keep their temporary identity and PIN on the local machine.
    internal LinkServer(LinkIdentity identity)
    {
        _identity = identity;
        _loopbackOnly = true;
    }
    public int Port { get; private set; }
    public string Fingerprint => _identity.Fingerprint;
    public bool IsPairing { get { lock (_gate) return Eligible(); } }
    public int ConnectedCount
    {
        get
        {
            lock (_gate)
                return _online.Count < 2 ? _online.Count : _online.Select(peer => peer.Phone).Distinct().Count();
        }
    }
    public int PairedCount { get { lock (_gate) return _identity.Count; } }
    internal (string Id, bool Online)[] PairedDevices
    {
        get
        {
            lock (_gate)
                return _identity.Phones.Select(id => (id, _online.Any(peer => peer.Phone == id))).ToArray();
        }
    }
    public event Action? ClientsChanged;
    public Func<string, CancellationToken, Task<string>>? OnMessage { get; set; }

    private bool Eligible() => _active && _pairing is { } pairing && !pairing.Deadline.IsCancellationRequested
        && pairing.Expiry > Environment.TickCount64;

    internal (string Code, long ExpiresAt, string Phone)? PendingPairing
    {
        get
        {
            lock (_gate)
                return Eligible() ? (_pairing!.Code, _pairing.Expiry, _pairing.Phone) : null;
        }
    }

    internal string? ActivePhone
    {
        get
        {
            lock (_gate)
            {
                var last = _online.MaxBy(peer => peer.LastControl);
                return last != null && (last.LastControl > 0 || _online.All(p => p.Phone == last.Phone))
                    ? last.Phone : null;
            }
        }
    }

    private void EndPairing()
    {
        if (_pairing is not { } pending) return;
        _pairing = null;
        _ = pending.Deadline.CancelAsync();
    }

    public void CancelPairing(long? expiresAt = null)
    {
        lock (_gate)
        {
            if (expiresAt != null && _pairing?.Expiry != expiresAt) return;
            EndPairing();
        }
        ClientsChanged?.Invoke();
    }

    public void ForgetAll() => Invalidate(stopping: false);

    internal void Forget(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        Invalidate(stopping: false, id);
    }

    // Also invalidates outstanding handshakes, including ones already verifying a PIN.
    private void Invalidate(bool stopping, string? phone = null, Peer? acknowledge = null)
    {
        Peer[] peers;
        lock (_gate)
        {
            if (phone != null)
            {
                if (!_identity.Forget(phone)) return;
                _revoked[phone] = ++_generation;
                if (_pairing?.Phone == phone) EndPairing();
                peers = _online.Where(peer => peer.Phone == phone).ToArray();
                _online.ExceptWith(peers);
            }
            else
            {
                if (!stopping) _identity.ForgetAll();
                else _active = false;
                _invalidated = ++_generation;
                _revoked.Clear();
                EndPairing();
                peers = _online.ToArray();
                _online.Clear();
            }
        }
        foreach (var peer in peers) if (peer != acknowledge) peer.Abort();
        ClientsChanged?.Invoke();
    }

    public async Task StartAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_app is not null) return;
            try { _app = await ListenAsync(42818).ConfigureAwait(false); }
            catch (IOException) { _app = await ListenAsync(0).ConfigureAwait(false); }
            Port = new Uri(_app.Urls.Single()).Port;
            lock (_gate) _active = true;
            if (!_loopbackOnly) _advertisement.Start(Port, Fingerprint);
        }
        finally { _lifecycle.Release(); }
    }

    private async Task<WebApplication> ListenAsync(int port)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, Args = []
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MaxConcurrentConnections = 24;
            o.Limits.MaxConcurrentUpgradedConnections = 16;
            o.Limits.MaxRequestBodySize = 0;
            o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            if (_loopbackOnly)
                o.Listen(IPAddress.Loopback, port, options => options.UseHttps(_identity.Certificate));
            else
                o.ListenAnyIP(port, options => options.UseHttps(_identity.Certificate));
        });
        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(15)
        });
        app.Run(AcceptAsync);
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            return app;
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_app is null) return;
            Invalidate(stopping: true);
            var unpublish = _advertisement.StopAsync();
            var app = _app;
            _app = null;
            Port = 0;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await app.StopAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            finally { await app.DisposeAsync().ConfigureAwait(false); }
            // A slow DNS client must not block the user from turning reception off.
            // The next registration still waits for the previous native callback.
            try { await unpublish.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
        finally { _lifecycle.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _identity.Dispose();
    }

    private static bool LocalAddress(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal) return true;
        return ip.GetAddressBytes() switch
        {
            [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _]
                or [169, 254, _, _] or [100, >= 64 and <= 127, _, _] => true,
            _ => false
        };
    }

    private async Task AcceptAsync(HttpContext context)
    {
        if (!context.Request.IsHttps || !LocalAddress(context.Connection.RemoteIpAddress) ||
            context.Request.Path != "/link/v1" || !context.WebSockets.IsWebSocketRequest ||
            context.Request.Headers.ContainsKey("Origin"))
        {
            context.Response.StatusCode = 404;
            return;
        }
        long generation;
        lock (_gate)
        {
            if (!_active) { context.Response.StatusCode = 503; return; }
            generation = _generation;
        }
        using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var peer = new Peer(webSocket, session);
        var abort = session.Token;
        var queries = new List<Task>(MaxLibraryReadsPerPeer);
        try
        {
            string phone;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(abort))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(25));
                try { phone = await AuthenticateAsync(peer, generation, limit.Token); }
                catch (Exception) when (!limit.IsCancellationRequested)
                {
                    await peer.SendAsync("{\"wire\":\"denied\"}", limit.Token);
                    await webSocket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "denied", limit.Token);
                    return;
                }
                // Do not let a broadcast overtake the ready frame.
                await peer.SendAsync("{\"wire\":\"ready\"}", limit.Token);
            }
            lock (_gate)
            {
                if (!Current(generation, phone) || !_identity.Allows(phone)) return;
                peer.Phone = phone;
                _online.Add(peer);
            }
            ClientsChanged?.Invoke();

            long interval = Environment.TickCount64;
            int count = 0;
            while (webSocket.State == WebSocketState.Open && !abort.IsCancellationRequested)
            {
                var json = await peer.ReceiveAsync(abort);
                lock (_gate) { if (!Current(generation, phone) || !_online.Contains(peer)) break; }
                if (Environment.TickCount64 - interval >= 1000)
                {
                    interval = Environment.TickCount64;
                    count = 0;
                }
                if (++count > 60) break;
                var request = Protocol.Inspect(json);
                if (request.Type == "unpair")
                {
                    // Only the authenticated owner can remove this phone. No target is accepted.
                    Invalidate(stopping: false, phone, peer);
                    await peer.SendAsync("{\"v\":1,\"type\":\"unpaired\"}", abort);
                    await webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "unpaired", abort);
                    break;
                }
                if (OnMessage is not { } handler) continue;
                if (request.Read is { } query)
                {
                    // The handler posts to the dispatcher before yielding. Let
                    // the receive loop continue while a provider is waiting on
                    // HTTP. Commands and library play stay on the ordered path.
                    queries.RemoveAll(task => task.IsCompleted);
                    if (queries.Count >= MaxLibraryReadsPerPeer)
                        await peer.SendAsync(query.RateLimited(), abort);
                    else
                        queries.Add(ReplyToQueryAsync(peer, handler, json, abort));
                    continue;
                }
                if (request.Type == "hello") peer.BeginHello(request.QueueRefs);
                var reply = await handler(json, abort);
                if ((request.Type == "command" && Succeeded(reply, "result")) ||
                    (request.Type == "library" && Succeeded(reply, "library", action: "play")))
                {
                    bool changed;
                    lock (_gate)
                    {
                        changed = ActivePhone != phone;
                        if (_online.Contains(peer)) peer.LastControl = ++_activity;
                    }
                    if (changed) ClientsChanged?.Invoke();
                }
                if (!string.IsNullOrEmpty(reply)) await peer.SendReplyAsync(reply, abort, request.QueueRefs);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or WebSocketException
            or JsonException or InvalidDataException or ObjectDisposedException or DecoderFallbackException)
        {
            // A malformed frame or a disconnected phone only ends this socket.
        }
        finally
        {
            session.Cancel();
            bool removed;
            lock (_gate) removed = _online.Remove(peer);
            if (removed) ClientsChanged?.Invoke();
            await Task.WhenAll(queries);
        }
    }

    private async Task ReplyToQueryAsync(Peer peer, Func<string, CancellationToken, Task<string>> handler,
        string message, CancellationToken session)
    {
        try
        {
            // Tickets are scoped to this exact session token. The router
            // cancels superseded reads separately from the socket lifetime.
            string reply = await handler(message, session);
            if (string.IsNullOrEmpty(reply) || session.IsCancellationRequested) return;
            lock (_gate) { if (!_online.Contains(peer)) return; }
            await peer.SendAsync(reply, session);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        catch (Exception)
        {
            // A failed write must wake the pending receive on just this peer.
            peer.Abort();
        }
    }

    private bool Current(long generation, string phone) =>
        _active && generation >= _invalidated && generation >= _revoked.GetValueOrDefault(phone);

    private static bool Succeeded(string json, string type, string? action = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var obj = doc.RootElement;
            return obj.ValueKind == JsonValueKind.Object &&
                obj.TryGetProperty("v", out var v) && v.ValueKind == JsonValueKind.Number &&
                v.TryGetInt32(out var version) && version == 1 &&
                obj.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.ValueEquals(type) &&
                (action == null || (obj.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String && a.ValueEquals(action))) &&
                obj.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String && s.ValueEquals("ok");
        }
        catch (JsonException) { return false; }
    }

    private async Task<string> AuthenticateAsync(Peer peer, long generation, CancellationToken ct)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await peer.SendAsync(JsonSerializer.Serialize(new { wire = "challenge", nonce }), ct);
        using var response = JsonDocument.Parse(await peer.ReceiveAsync(ct));
        var packet = response.RootElement;
        var phone = Handshake.CheckSignature(packet, Fingerprint, nonce);
        var mode = packet.GetProperty("wire").GetString();
        Pairing pending;
        lock (_gate)
        {
            if (!Current(generation, phone)) throw new InvalidDataException();
            if (mode == "resume" && _identity.Allows(phone)) return phone;
            if (mode != "requestPairing" || Eligible() || !_budget.TryStart(Environment.TickCount64))
                throw new InvalidDataException();
            _pairing = pending = new Pairing(phone, ct);
            pending.Deadline.CancelAfter(15_000);
        }
        try
        {
            ClientsChanged?.Invoke();
            var token = pending.Deadline.Token;
            await peer.SendAsync(JsonSerializer.Serialize(new
            {
                wire = "pinRequired", expiresInMs = pending.Expiry - Environment.TickCount64
            }), token);
            using var confirmation = JsonDocument.Parse(await peer.ReceiveAsync(token));
            if (confirmation.RootElement.GetProperty("wire").GetString() != "confirm") throw new InvalidDataException();
            await Handshake.ConfirmPinAsync(Fingerprint, phone, pending.Code,
                peer.SendAsync, peer.ReceiveAsync, token);
            lock (_gate)
            {
                if (!Current(generation, phone) || pending != _pairing || !Eligible())
                    throw new InvalidDataException();
                _identity.Authorize(phone);
                _pairing = null;
            }
        }
        finally
        {
            lock (_gate) if (_pairing == pending) _pairing = null;
            pending.Dispose();
            ClientsChanged?.Invoke();
        }
        return phone;
    }

    public Task BroadcastAsync(MediaState state)
    {
        var frame = new Protocol.StateBroadcast(state);
        return BroadcastAsync(peer => peer.SendStateAsync(frame));
    }

    public Task BroadcastAsync(string json) => BroadcastAsync(peer => peer.SendAsync(json, CancellationToken.None));

    private async Task BroadcastAsync(Func<Peer, Task> send)
    {
        Peer[] snapshot;
        lock (_gate) snapshot = _online.ToArray();
        await Task.WhenAll(snapshot.Select(async peer =>
        {
            try { await send(peer).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or OperationCanceledException or WebSocketException
                or InvalidOperationException)
            {
                peer.Abort();
            }
        })).ConfigureAwait(false);
    }

    private sealed class Peer(WebSocket socket, CancellationTokenSource session)
    {
        internal string? Phone { get; set; }
        internal long LastControl { get; set; }
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private readonly SemaphoreSlim _sending = new(1);
        private readonly byte[] _input = new byte[16 * 1024];
        private volatile Protocol.QueueHistory? _queues;

        // Invalidate immediately on receipt. An in-flight writer can update only
        // its captured history, never the one belonging to the new hello.
        internal void BeginHello(bool queueRefs) => _queues = queueRefs ? new Protocol.QueueHistory() : null;

        internal async Task<string> ReceiveAsync(CancellationToken ct)
        {
            var size = 0;
            while (size < _input.Length)
            {
                var frame = await socket.ReceiveAsync(_input.AsMemory(size), ct);
                if (frame.MessageType != WebSocketMessageType.Text) throw new InvalidDataException();
                size += frame.Count;
                if (frame.EndOfMessage) return Utf8.GetString(_input, 0, size);
            }
            throw new InvalidDataException();
        }

        internal Task SendAsync(string text, CancellationToken ct) => SendReplyAsync(text, ct, false);

        internal Task SendReplyAsync(string text, CancellationToken ct, bool queueRefs) =>
            SendLockedAsync(ct, async token =>
            {
                await socket.SendAsync(Utf8.GetBytes(text).AsMemory(), WebSocketMessageType.Text, true, token);
                if (queueRefs) _queues?.Enable(text);
            });

        internal Task SendStateAsync(Protocol.StateBroadcast frame) =>
            SendLockedAsync(session.Token, async token =>
            {
                var history = _queues;
                await socket.SendAsync(frame.Bytes(history), WebSocketMessageType.Text, true, token);
                history?.Sent(frame);
            });

        private async Task SendLockedAsync(CancellationToken ct, Func<CancellationToken, ValueTask> send)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            await _sending.WaitAsync(deadline.Token);
            try { await send(deadline.Token); }
            finally { _sending.Release(); }
        }

        internal void Abort()
        {
            // Socket shutdown alone cannot stop a queued command or interrupt
            // the pause/confirm/play sequence already running on the dispatcher.
            try { session.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { /* A failed callback must not leave other phones connected. */ }
            try { socket.Abort(); } catch (ObjectDisposedException) { }
        }
    }
}
