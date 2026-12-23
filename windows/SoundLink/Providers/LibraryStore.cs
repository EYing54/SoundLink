using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SoundLink.Providers;

internal sealed class LibraryStore : ILibraryStore
{
    private static string Location(string name)
    {
        if (name is not ("youtube" or "spotify" or "google")) throw new ArgumentException(nameof(name));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoundLink", name + ".dpapi");
    }

    public string? Read(string name)
    {
        try
        {
            var file = new FileInfo(Location(name));
            if (!file.Exists || file.Length > 131072) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file.FullName), Encoding.UTF8.GetBytes(name),
                DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Write(string name, string? value)
    {
        string path = Location(name);
        if (value == null) { File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var plain = Encoding.UTF8.GetBytes(value);
        try
        {
            var data = ProtectedData.Protect(plain, Encoding.UTF8.GetBytes(name), DataProtectionScope.CurrentUser);
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            File.Delete(temporary);
        }
    }
}
