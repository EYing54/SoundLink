using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using BigInteger = Org.BouncyCastle.Math.BigInteger;

namespace SoundLink.Transport;

// The TLS certificate's fingerprint and the signing key's fingerprint are the
// two J-PAKE participant identities. Neither identity is taken from a peer's
// claimed name, and no credential is installed until mutual key confirmation.
internal static class Handshake
{
    internal static string Digest(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static string CheckSignature(JsonElement response, string serverId, string nonce)
    {
        var key = response.GetProperty("key").GetString()!;
        var encoded = Convert.FromBase64String(key);
        var signature = Convert.FromBase64String(response.GetProperty("signature").GetString()!);
        if (encoded.Length != 91 || signature.Length > 72)
            throw new InvalidDataException();
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(encoded, out var read);
        if (read != encoded.Length || verifier.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new InvalidDataException();
        var message = Encoding.ASCII.GetBytes($"soundlink/v1/{serverId}/{nonce}/{key}");
        if (!verifier.VerifyData(message, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence))
            throw new CryptographicException();
        return Digest(encoded);
    }

    // Signed two's-complement big-endian bytes, including the sign of the MAC.
    private static string Encode(BigInteger value) => Convert.ToBase64String(value.ToByteArray());
    private static BigInteger[] Decode(JsonElement message, string step, int count)
    {
        if (message.GetProperty("wire").GetString() != step)
            throw new InvalidDataException();
        var fields = message.GetProperty("values");
        if (fields.GetArrayLength() != count) throw new InvalidDataException();
        var values = new BigInteger[count];
        for (var i = 0; i < count; i++)
        {
            var bytes = Convert.FromBase64String(fields[i].GetString()!);
            var isTag = step == "jp3";
            var isExponent = (step == "jp1" && (i == 3 || i == 5)) || (step == "jp2" && i == 2);
            var limit = isTag ? 32 : isExponent ? 33 : 385;
            if (bytes.Length == 0 || bytes.Length > limit || (!isTag && bytes[0] >= 128))
                throw new InvalidDataException();
            values[i] = new BigInteger(bytes);
        }
        return values;
    }

    internal static async Task ConfirmPinAsync(string serverId, string phoneId, string pin,
        Func<string, CancellationToken, Task> send, Func<CancellationToken, Task<string>> receive, CancellationToken ct)
    {
        string peer = "android-" + phoneId;
        var secret = pin.ToCharArray();
        var participant = new JPakeParticipant("windows-" + serverId, secret);
        Array.Clear(secret);

        async Task<BigInteger[]> Exchange(string wire, params BigInteger[] fields)
        {
            ct.ThrowIfCancellationRequested();
            var values = Array.ConvertAll(fields, Encode);
            await send(JsonSerializer.Serialize(new { wire, values }), ct);
            using var input = JsonDocument.Parse(await receive(ct));
            return Decode(input.RootElement, wire, fields.Length);
        }

        var first = participant.CreateRound1PayloadToSend();
        var r1 = await Exchange("jp1", first.Gx1, first.Gx2, first.KnowledgeProofForX1[0],
            first.KnowledgeProofForX1[1], first.KnowledgeProofForX2[0], first.KnowledgeProofForX2[1]);
        participant.ValidateRound1PayloadReceived(new JPakeRound1Payload(peer,
            r1[0], r1[1], [r1[2], r1[3]], [r1[4], r1[5]]));

        var second = participant.CreateRound2PayloadToSend();
        var r2 = await Exchange("jp2", second.A, second.KnowledgeProofForX2s[0], second.KnowledgeProofForX2s[1]);
        participant.ValidateRound2PayloadReceived(new JPakeRound2Payload(peer, r2[0], [r2[1], r2[2]]));

        var key = participant.CalculateKeyingMaterial();
        var third = participant.CreateRound3PayloadToSend(key);
        var r3 = await Exchange("jp3", third.MacTag);
        participant.ValidateRound3PayloadReceived(new JPakeRound3Payload(peer, r3[0]), key);
    }
}
