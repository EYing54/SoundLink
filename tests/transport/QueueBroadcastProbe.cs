using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SoundLink;
using SoundLink.Media;
using SoundLink.Transport;

// Two real sockets for one ephemeral identity must still negotiate independently.
internal static class QueueBroadcastProbe
{
    internal static async Task CheckAsync(LinkServer server, LinkIdentity identity)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = signer.ExportSubjectPublicKeyInfo();
        identity.Authorize(Handshake.Digest(publicKey));
        var local = new MediaSource
        {
            Id = "launch:local", App = "本地音乐",
            Queue = Enumerable.Range(1, 100).Select(i => new QueueItem(i.ToString(), $"Track {i}", "Artist", i == 1)).ToArray()
        };
        var state = new MediaState { Selected = local.Id, Sources = [local] };
        var protocol = new Protocol(() => state, _ => null, (_, _, _, _, _, _, _) => Task.FromResult("unsupported"));
        server.OnMessage = protocol.HandleAsync;

        async Task Send(ClientWebSocket client, object message) =>
            await client.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message).AsMemory(), WebSocketMessageType.Text, true, ct);

        async Task<JsonElement> Read(ClientWebSocket client)
        {
            var bytes = new byte[32 * 1024];
            int total = 0;
            while (total < bytes.Length)
            {
                var result = await client.ReceiveAsync(bytes.AsMemory(total), ct);
                if (result.MessageType != WebSocketMessageType.Text) throw new InvalidOperationException("Unexpected frame");
                total += result.Count;
                if (result.EndOfMessage) return JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan(0, total));
            }
            throw new InvalidOperationException("Oversized test state");
        }

        async Task Resume(ClientWebSocket client)
        {
            client.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert != null && Handshake.Digest(cert.GetRawCertData()) == server.Fingerprint;
            await client.ConnectAsync(new Uri($"wss://127.0.0.1:{server.Port}/link/v1"), ct);
            var nonce = (await Read(client)).GetProperty("nonce").GetString();
            var key = Convert.ToBase64String(publicKey);
            var challenge = Encoding.ASCII.GetBytes($"soundlink/v1/{server.Fingerprint}/{nonce}/{key}");
            var signature = signer.SignData(challenge, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            await Send(client, new { wire = "resume", key, signature });
            if ((await Read(client)).GetProperty("wire").GetString() != "ready")
                throw new InvalidOperationException("Unable to resume test connection");
        }

        async Task<int> ExpectState(ClientWebSocket client, bool reuse)
        {
            var data = await Read(client);
            if (data.GetProperty("type").GetString() != "state" || data.GetProperty("seq").GetInt64() != state.Seq ||
                data.TryGetProperty("reuseLocalQueue", out var marker) != reuse || (reuse && !marker.GetBoolean()) ||
                data.GetProperty("sources")[0].GetProperty("queue").GetArrayLength() != (reuse ? 0 : 100))
                throw new InvalidOperationException("Incorrect local queue delivery");
            return Encoding.UTF8.GetByteCount(data.GetRawText());
        }

        using var modern = new ClientWebSocket();
        using var legacy = new ClientWebSocket();
        await Resume(modern);
        await Resume(legacy);
        var hello = new { v = 1, type = "hello" };
        await Send(legacy, hello);
        await ExpectState(legacy, false);
        await Send(modern, new { v = 1, type = "hello", queueRefs = true });
        await ExpectState(modern, false);
        async Task Publish(bool reuse)
        {
            state = state with { Seq = state.Seq + 1, Sources = [local with { PositionMs = 500 * (state.Seq + 1) }] };
            await server.BroadcastAsync(state);
            int sent = await ExpectState(modern, reuse);
            int full = await ExpectState(legacy, false);
            if (reuse)
            {
                if (sent >= full) throw new InvalidOperationException("Unchanged queue was not omitted");
                Console.Error.WriteLine($"PASS per-socket queue references, 100 test tracks: {full} -> {sent} UTF-8 bytes");
            }
        }
        await Publish(true);
        await Publish(true);
        await Send(modern, hello); // Standard hello resets the previously opted-in connection.
        await ExpectState(modern, false);
        await Publish(false);
        await Publish(false);
    }
}
