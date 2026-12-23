using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Folder = System.Environment.SpecialFolder;

namespace SoundLink.Media;

// IDs are matched against a local catalog, never converted to executable
// paths, URLs, arguments, application names or shell commands.
internal sealed class DesktopLaunchers(Launcher descriptor, string path) : ILaunchTarget
{
    public Launcher Descriptor => descriptor;
    private long? _lastStart;
    private const string AppHint = "可打开桌面版。最近歌单由播放器恢复，需播放器提供系统媒体会话。";

    internal static string? Identify(string appId, string display)
    {
        // Unpackaged Spotify can register its absolute EXE path. Electron
        // also publishes explicit IDs (the installed desktop app uses
        // com.github.th-ch.youtube-music). Never launch a reported path.
        string name = appId[(appId.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant();
        if (name.Contains("chrome") || name.Contains("msedge") || name.Contains("firefox")) return null;
        if (name.StartsWith("spotifyab.spotifymusic_", StringComparison.Ordinal)) return "launch:spotify";
        return Match(name) ?? Match(display.ToLowerInvariant());

        static string? Match(string name) => name switch
        {
            "spotify.exe" or "spotify" or "spotify music" => "launch:spotify",
            "youtube music.exe" or "youtube music" or "youtube-music" or "youtube-music.exe" or
                "com.github.th-ch.youtube-music" or "pear desktop.exe" or "pear desktop" or
                "pear-desktop" or "com.github.pear-devs.pear-desktop" => "launch:ytmusic",
            "cloudmusic.exe" or "cloudmusic" or "网易云音乐" => "launch:cloudmusic",
            "qqmusic.exe" or "qqmusic" or "qq音乐" => "launch:qqmusic",
            _ => null
        };
    }

    public static IEnumerable<DesktopLaunchers> Installed()
    {
        var programs = new[] { Folder.ProgramFiles, Folder.ProgramFilesX86 };
        string? Find(string relative, params Folder[] roots) => roots
            .Select(root => Environment.GetFolderPath(root))
            .Where(Path.IsPathFullyQualified)
            .Select(root => Path.Combine(root, relative))
            .FirstOrDefault(MediaFiles.IsLocalFile);

        if (Find(@"Spotify\Spotify.exe", Folder.ApplicationData) is { } spotify)
            yield return new(new("launch:spotify", "Spotify", AppHint), spotify);
        if ((Find(@"Programs\youtube-music\YouTube Music.exe", Folder.LocalApplicationData) ??
             Find(@"Programs\pear-desktop\Pear Desktop.exe", Folder.LocalApplicationData) ??
             Find(@"YouTube Music\YouTube Music.exe", programs)) is { } youtube)
            yield return new(new("launch:ytmusic", "YouTube Music", AppHint), youtube);
        if (Find(@"NetEase\CloudMusic\cloudmusic.exe", programs) is { } cloud)
            yield return new(new("launch:cloudmusic", "网易云音乐", AppHint), cloud);
        if (Find(@"Tencent\QQMusic\QQMusic.exe", programs) is { } qq)
            yield return new(new("launch:qqmusic", "QQ 音乐", AppHint), qq);
    }

    public MediaSource Read() => new()
    {
        Id = descriptor.Id, LauncherId = descriptor.Id, App = descriptor.App,
        CanPlay = true, Title = "等待播放器提供媒体会话"
    };

    public Task<bool> SendAsync(string action, int? value, CancellationToken ct) => Task.FromResult(false);

    public async Task<string> PrepareAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_lastStart is { } start && Environment.TickCount64 - start < 15_000) return "ok";
        try
        {
            bool running = await Task.Run(() =>
            {
                var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
                try
                {
                    return processes.Any(p => string.Equals(p.MainModule?.FileName, path,
                        StringComparison.OrdinalIgnoreCase));
                }
                finally { foreach (var p in processes) p.Dispose(); }
            }, ct).WaitAsync(ct);
            if (running) return "ok";
            if (!MediaFiles.IsLocalFile(path)) return "launchFailed";
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = path, WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false
            });
            if (process == null) return "launchFailed";
            _lastStart = Environment.TickCount64;
            return "ok";
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return "launchFailed"; }
    }
}
