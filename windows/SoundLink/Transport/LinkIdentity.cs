using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace SoundLink.Transport;

// Each Windows user owns one persistent TLS identity. Only fingerprints of the
// phones' public keys are recorded. The PIN lives solely in the pairing window.
internal sealed class LinkIdentity : IDisposable
{
    private static readonly string DirectoryPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundLink");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "pairing.dat");
    internal static bool HasSavedIdentity => File.Exists(FilePath);
    private sealed record SavedIdentity(byte[] Certificate, HashSet<string> Phones);
    private readonly bool _persistent;
    private readonly SavedIdentity _state;

    internal X509Certificate2 Certificate { get; }
    internal string Fingerprint { get; }
    internal int Count => _state.Phones.Count;
    internal IEnumerable<string> Phones => _state.Phones;

    internal LinkIdentity()
    {
        _persistent = true;
        if (File.Exists(FilePath))
        {
            var data = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            try
            {
                _state = JsonSerializer.Deserialize<SavedIdentity>(data) ?? throw new InvalidDataException();
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        else
        {
            using var cert = CreateCertificate();
            _state = new SavedIdentity(cert.Export(X509ContentType.Pkcs12), new HashSet<string>());
            Save();
        }
        // Load the certificate with its native key container for Windows Schannel.
        Certificate = X509CertificateLoader.LoadPkcs12(_state.Certificate, null);
        Fingerprint = Handshake.Digest(Certificate.RawData);
    }

    // For in-process integration tests using a fresh certificate and no OS storage.
    internal LinkIdentity(X509Certificate2 ephemeralCertificate)
    {
        _state = new SavedIdentity([], new HashSet<string>());
        Certificate = ephemeralCertificate;
        Fingerprint = Handshake.Digest(Certificate.RawData);
    }

    internal static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=SoundLink", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
    }

    internal bool Allows(string phone) => _state.Phones.Contains(phone);

    internal void Authorize(string phone)
    {
        if (!_state.Phones.Add(phone)) return;
        try { Save(); }
        catch
        {
            _state.Phones.Remove(phone);
            throw;
        }
    }

    internal void ForgetAll()
    {
        var old = new HashSet<string>(_state.Phones);
        _state.Phones.Clear();
        try { Save(); }
        catch
        {
            _state.Phones.UnionWith(old);
            throw;
        }
    }

    internal bool Forget(string phone)
    {
        if (!_state.Phones.Remove(phone)) return false;
        try { Save(); }
        catch
        {
            _state.Phones.Add(phone);
            throw;
        }
        return true;
    }

    private void Save()
    {
        if (!_persistent) return;
        Directory.CreateDirectory(DirectoryPath);
        var plain = JsonSerializer.SerializeToUtf8Bytes(_state);
        try
        {
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            string temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, FilePath, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_state.Certificate);
        Certificate.Dispose();
    }
}
