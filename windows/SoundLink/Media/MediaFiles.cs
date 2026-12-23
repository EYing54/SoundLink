using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SoundLink.Media;

// Keep file names and paths on this PC. A changed or replaced file is a new
// queue entry, even if the replacement has the same display name.
internal sealed record Track(string Id, string Path, string Title, string? Artist);

internal static class MediaFiles
{
    internal const int QueueLimit = 100;
    private const FileAttributes Excluded = FileAttributes.Hidden | FileAttributes.System |
        FileAttributes.ReparsePoint | FileAttributes.Offline;

    private static bool LocalDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var entry = new DirectoryInfo(path);
        if (OperatingSystem.IsWindows() && new DriveInfo(entry.Root.FullName).DriveType != DriveType.Fixed)
            return false;
        for (; entry != null; entry = entry.Parent)
            if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    public static bool IsLocalFile(string file)
    {
        try
        {
            return Path.GetDirectoryName(file) is { } parent && LocalDirectory(parent) &&
                File.Exists(file) && (File.GetAttributes(file) & Excluded) == 0;
        }
        catch (Exception) { return false; }
    }

    private static string Id(FileInfo file) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"{file.Name}\0{file.Length}\0{file.LastWriteTimeUtc.Ticks}"))))[..32];

    public static bool Available(Track track)
    {
        try { return IsLocalFile(track.Path) && Id(new FileInfo(track.Path)) == track.Id; }
        catch (Exception) { return false; }
    }

    internal static Track[] Scan(string directory, CancellationToken ct)
    {
        try
        {
            if (!LocalDirectory(directory)) return [];
            var tracks = new List<Track>();
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles().Take(5000))
            {
                ct.ThrowIfCancellationRequested();
                if (file.Extension.ToLowerInvariant() is not (".mp3" or ".wav" or ".m4a" or ".flac" or ".wma")
                    || (file.Attributes & Excluded) != 0 || file.Length == 0) continue;
                string name = Path.GetFileNameWithoutExtension(file.Name);
                string[] parts = name.Split(" - ", 2, StringSplitOptions.TrimEntries);
                string? artist = parts.Length == 2 ? parts[0] : null;
                tracks.Add(new Track(Id(file), file.FullName, parts[^1], artist));
            }
            return tracks.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).Take(QueueLimit).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
