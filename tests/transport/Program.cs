using System.Runtime.InteropServices;
using System.Net.WebSockets;
using System.Text;
using SoundLink;
using SoundLink.Media;
using SoundLink.Transport;

await CheckRegistrationLifetime();

// The ephemeral identity avoids touching any user's credentials.
await using var server = new LinkServer(new LinkIdentity(LinkIdentity.CreateCertificate()));
server.OnMessage = (text, _) => Task.FromResult(text);
await server.StartAsync();
using (var browser = new ClientWebSocket())
{
    browser.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        cert != null && Handshake.Digest(cert.GetRawCertData()) == server.Fingerprint;
    browser.Options.SetRequestHeader("Origin", "https://example.org");
    browser.Options.CollectHttpResponseDetails = true;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    try
    {
        await browser.ConnectAsync(new Uri($"wss://127.0.0.1:{server.Port}/link/v1"), timeout.Token);
        throw new InvalidOperationException("Browser origin accepted");
    }
    catch (WebSocketException) when (browser.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
    {
        Console.Error.WriteLine("PASS reject WebSocket upgrade with browser Origin");
    }
}
var temporaryIdentity = new LinkIdentity(LinkIdentity.CreateCertificate());
await using (var second = new LinkServer(temporaryIdentity))
{
    await second.StartAsync();
    if (second.Port is 42818 or 0 || second.Port == server.Port)
        throw new InvalidOperationException("Port fallback failed");
    Console.Error.WriteLine("PASS occupied default port, fallback to dynamic port");
    await QueueBroadcastProbe.CheckAsync(second, temporaryIdentity);
}
Console.WriteLine(server.Fingerprint);
using var held = new ClientWebSocket();
using var library = new LibraryProbe();
LibraryProbe.PendingList? pendingList = null;
DelayedMedia? delayed = null;
while (Console.ReadLine() is { } command)
{
    switch (command)
    {
        case "pending":
            var pending = server.PendingPairing ?? throw new InvalidOperationException("No active request");
            Console.WriteLine($"{pending.Code} {pending.Phone} {pending.ExpiresAt - Environment.TickCount64}");
            break;
        case "active":
            Console.WriteLine(server.ActivePhone ?? "-");
            break;
        case "cancel":
            server.CancelPairing();
            Console.WriteLine("ok");
            break;
        case "stop":
            await server.StopAsync();
            Console.WriteLine(server.ConnectedCount);
            break;
        case "start":
            await server.StartAsync();
            Console.WriteLine(server.Port);
            break;
        case "forget":
            server.ForgetAll();
            Console.WriteLine(server.PairedCount);
            break;
        case string text when text.StartsWith("remove "):
            server.Forget(text["remove ".Length..]);
            Console.WriteLine(server.PairedCount);
            break;
        case "devices":
            if (server.PairedDevices.Count(p => p.Online) != server.ConnectedCount)
                throw new InvalidOperationException("Duplicate connection inflated the device count");
            Console.WriteLine(string.Join(' ', server.PairedDevices.OrderBy(p => p.Id)
                .Select(p => p.Id + (p.Online ? "+" : "-"))));
            break;
        case "hold":
            // Keep a challenge issued before selective revocation across a
            // subsequent legitimate re-pair of exactly the same public key.
            held.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert != null && Handshake.Digest(cert.GetRawCertData()) == server.Fingerprint;
            await held.ConnectAsync(new Uri($"wss://127.0.0.1:{server.Port}/link/v1"), CancellationToken.None);
            Console.WriteLine(await ReadHandshake(held));
            break;
        case string text when text.StartsWith("release "):
            await held.SendAsync(Encoding.UTF8.GetBytes(text["release ".Length..]).AsMemory(),
                WebSocketMessageType.Text, true, CancellationToken.None);
            Console.WriteLine(await ReadHandshake(held));
            break;
        case "pause":
        case "queue":
            delayed = new DelayedMedia(queued: command == "queue");
            server.OnMessage = delayed.Protocol.HandleAsync;
            Console.WriteLine("ok");
            break;
        case "arrived":
            Console.WriteLine(await delayed!.Arrived());
            break;
        case "finish":
            Console.WriteLine(await delayed!.Finish());
            break;
        case "broadcast":
            await server.BroadcastAsync("{\"blob\":\"" + new string('a', 1024 * 1024) + "\"}");
            Console.WriteLine("ok");
            break;
        case "state":
            Console.WriteLine($"{server.PairedCount} {server.IsPairing}");
            break;
        case "protocol":
            server.OnMessage = CreateProtocol().HandleAsync;
            Console.WriteLine("ok");
            break;
        case "library":
            server.OnMessage = library.HandleAsync;
            Console.WriteLine("ok");
            break;
        case "slow-list":
            pendingList = library.HoldList();
            Console.WriteLine("ok");
            break;
        case "list-started":
            await pendingList!.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Console.WriteLine("ok");
            break;
        case "release-list":
            pendingList!.Release.SetResult();
            Console.WriteLine(await pendingList.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5))
                ? "cancelled" : "released");
            break;
        case "list-cancelled":
            Console.WriteLine(await pendingList!.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5))
                ? "cancelled" : "released");
            break;
        case "block-reads":
            // Simulate a provider that never finishes or supersedes a read.
            server.OnMessage = async (json, ct) =>
            {
                if (Protocol.Inspect(json).Read != null) await Task.Delay(Timeout.Infinite, ct);
                return await library.HandleAsync(json, ct);
            };
            Console.WriteLine("ok");
            break;
        case "plays":
            Console.WriteLine(library.Plays);
            break;
        case "exit": return;
        default: throw new ArgumentException();
    }
}

static async Task<string> ReadHandshake(ClientWebSocket socket)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var buffer = new byte[1024];
    var result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
    if (!result.EndOfMessage || result.MessageType != WebSocketMessageType.Text)
        throw new InvalidOperationException("Unexpected handshake frame");
    return Encoding.UTF8.GetString(buffer, 0, result.Count);
}

// Run the production message parser, validation, idempotency and serializer.
// Only the OS media provider and its small, synthetic artwork are substituted.
static Protocol CreateProtocol()
{
    var snapshot = new MediaState
    {
        Seq = 41, Volume = 63, VolumeEpoch = "speaker", Selected = "web",
        Sources =
        [
            new MediaSource
            {
                Id = "web", App = "Chrome", Title = "浏览器曲目", Playback = "playing",
                ArtId = "web-cover", PositionMs = 12500, DurationMs = 90000, CanPause = true
            },
            new MediaSource
            {
                Id = "music", App = "Spotify", Title = "第二首", Playback = "paused",
                ArtId = "music-cover", CanPlay = true
            }
        ]
    };
    byte[] cover = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
    return new Protocol(() => snapshot, id => id == "music-cover" ? cover : null,
        (action, target, _, value, mode, endpoint, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (action == "setVolume" && value is int level && endpoint == "speaker")
            {
                snapshot = snapshot with { Seq = snapshot.Seq + 1, Volume = level };
                return Task.FromResult("ok");
            }
            if (action != "selectSource" || mode != "autoPlay" || target != "music")
                return Task.FromResult("unsupported");
            snapshot = snapshot with
            {
                Seq = snapshot.Seq + 1,
                Selected = target,
                Sources = snapshot.Sources.Select(s =>
                    s with { Playback = s.Id == target ? "playing" : "paused" }).ToArray()
            };
            return Task.FromResult("ok");
        });
}

// Simulate Windows' asynchronous DNS-SD callbacks, including Stop while
// registration is pending. Actual multicast advertisement requires Windows.
static async Task CheckRegistrationLifetime()
{
    const uint pending = 9506;
    using var stop = new CancellationTokenSource();
    var deregistered = new TaskCompletionSource<IntPtr>(TaskCreationOptions.RunContinuationsAsynchronously);
    var instance = new IntPtr(123);
    IntPtr original = default;
    Task<uint> operation = ServiceAdvertisement.RegisterUntilStoppedAsync(instance, stop.Token,
        (address, _) => { original = address; return pending; },
        (address, _) => { deregistered.SetResult(address); return pending; });
    var request = Marshal.PtrToStructure<ServiceAdvertisement.Registration>(original);
    if (request.Instance != instance || request.Version != 1 || request.UnicastEnabled != 0)
        throw new InvalidOperationException("Invalid registration request");
    stop.Cancel();
    GC.Collect();
    if (operation.IsCompleted || deregistered.Task.IsCompleted)
        throw new InvalidOperationException("Stopped before native registration completed");
    var callback = Marshal.GetDelegateForFunctionPointer<ServiceAdvertisement.Completed>(request.Callback);
    callback(0, request.Context, IntPtr.Zero);
    IntPtr address = await deregistered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (address != original || operation.IsCompleted ||
        Marshal.PtrToStructure<ServiceAdvertisement.Registration>(address).Context != request.Context)
        throw new InvalidOperationException("Replaced a live registration request");
    GC.Collect();
    callback(0, request.Context, IntPtr.Zero);
    if (await operation.WaitAsync(TimeSpan.FromSeconds(5)) != 0)
        throw new InvalidOperationException("Deregistration failed");
    var error = await ServiceAdvertisement.RegisterUntilStoppedAsync(instance, CancellationToken.None,
        (_, _) => 87, (_, _) => throw new InvalidOperationException("Invalid deregistration"));
    if (error != 87) throw new InvalidOperationException("Lost registration error");
    Console.Error.WriteLine("PASS simulated DNS-SD callbacks, cancellation, and native request lifetime");
}
