using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Windows.ApplicationModel;
using Windows.Storage.Streams;

namespace SoundLink.Media;

internal static class ArtworkLoader
{
    private const uint MaxInput = 12 * 1024 * 1024;

    public static async Task<Artwork?> LoadAsync(IRandomAccessStreamReference? thumbnail, bool icon,
        CancellationToken ct)
    {
        if (thumbnail == null) return null;
        using var stream = await thumbnail.OpenReadAsync().AsTask(ct).WaitAsync(ct);
        if (stream.Size is 0 or > MaxInput) return null;
        uint length = checked((uint)stream.Size);
        using var input = stream.GetInputStreamAt(0);
        using var reader = new DataReader(input);
        if (await reader.LoadAsync(length).AsTask(ct).WaitAsync(ct) != length) return null;
        byte[] bytes = new byte[length];
        reader.ReadBytes(bytes);
        ct.ThrowIfCancellationRequested();
        using var memory = new MemoryStream(bytes, writable: false);
        var frame = BitmapDecoder.Create(memory, BitmapCreateOptions.DelayCreation |
            BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 40_000_000) return null;
        memory.Position = 0;
        var decoded = new BitmapImage();
        decoded.BeginInit();
        decoded.StreamSource = memory;
        decoded.CacheOption = BitmapCacheOption.OnLoad;
        decoded.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        int limit = icon ? 256 : 1280;
        if (width >= height) decoded.DecodePixelWidth = Math.Min(width, limit);
        else decoded.DecodePixelHeight = Math.Min(height, limit);
        decoded.EndInit();
        return Encode(decoded, icon);
    }

    private static Artwork? Encode(BitmapSource bitmap, bool icon)
    {
        // Encode a fresh bounded image instead of forwarding provider metadata or URLs.
        using var output = new MemoryStream();
        // Most covers fit at 94. Preserve resolution until the payload limit
        // actually requires a resize, then prefer a smaller, cleaner JPEG.
        foreach (int quality in icon ? new[] { 0 } : new[] { 94, 88, 82, 80 })
        {
            if (quality == 80)
            {
                double scale = Math.Min(1, 800.0 / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
                if (scale < 1) bitmap = new TransformedBitmap(bitmap,
                    new System.Windows.Media.ScaleTransform(scale, scale));
            }
            output.SetLength(0);
            BitmapEncoder encoder = icon ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(output);
            if (output.Length is > 0 and <= Artwork.MaxBytes) return new Artwork(output.ToArray());
        }
        return null;
    }

    public static string AppName(string appId, string? display = null)
    {
        if (!string.IsNullOrWhiteSpace(display)) return display.Trim();
        string id = appId.Split('!').Last().Replace('\\', '/').Split('/').Last();
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
        return id.ToLowerInvariant() switch
        {
            "chrome" or "google chrome" => "Chrome",
            "msedge" or "microsoftedge" => "Edge",
            "spotify" or "spotifyab.spotifymusic" => "Spotify",
            "firefox" => "Firefox",
            "vlc" => "VLC",
            "brave" => "Brave",
            "music.ui" or "microsoft.zunemusic" => "媒体播放器",
            "" => "媒体应用",
            _ => id.Length > 64 ? id[..64] : id
        };
    }

    public static async Task<(string Name, Artwork? Icon)> ResolveAppAsync(string appId, CancellationToken ct)
    {
        string name = AppName(appId);
        try
        {
            var info = AppInfo.GetFromAppUserModelId(appId)?.DisplayInfo;
            if (info != null)
            {
                name = AppName(appId, info.DisplayName);
                var logo = info.GetLogo(new Windows.Foundation.Size(256, 256));
                var image = await LoadAsync(logo, true, ct);
                if (image != null) return (name, image);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unpackaged Win32 apps often have no AppInfo entry.
        }
        ct.ThrowIfCancellationRequested();
        try
        {
            if (appId.Length is > 0 and <= 256 && appId.IndexOfAny(['/', '\\', ':', '\0']) < 0)
            {
                Guid iid = typeof(IImageFactory).GUID;
                SHCreateItemFromParsingName(@"shell:AppsFolder\" + appId, IntPtr.Zero, ref iid, out var item);
                try
                {
                    item.GetImage(new System.Drawing.Size(192, 192), 4, out var handle); // SIIGBF_ICONONLY
                    try
                    {
                        var bitmap = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero,
                            System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        var image = Encode(bitmap, true);
                        if (image != null) return (name, image);
                    }
                    finally { DeleteObject(handle); }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }

        // Some browsers report their executable name, rather than a shell AUMID.
        // Never interpret an arbitrary session string as a file or network path.
        string? process = appId.ToLowerInvariant() switch
        {
            "chrome" or "chrome.exe" => "chrome",
            "msedge" or "msedge.exe" => "msedge",
            "spotify" or "spotify.exe" => "Spotify",
            "firefox" or "firefox.exe" => "firefox",
            "vlc" or "vlc.exe" => "vlc",
            "brave" or "brave.exe" => "brave",
            _ => appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                appId.Length is > 4 and <= 96 &&
                appId.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' ')
                    ? appId[..^4] : null
        };
        return (name, process != null ? ProcessIcon(process, ct) : null);
    }

    private static Artwork? ProcessIcon(string process, CancellationToken ct)
    {
        var candidates = Process.GetProcessesByName(process);
        try
        {
            foreach (var p in candidates)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (p.MainModule?.FileName is not { } file || file.StartsWith(@"\\")) continue;
                    using var icon = System.Drawing.Icon.ExtractAssociatedIcon(file);
                    if (icon != null)
                        return Encode(Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions()), true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
        }
        finally
        {
            foreach (var p in candidates) p.Dispose();
        }
        return null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IImageFactory factory);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
    private interface IImageFactory
    {
        void GetImage(System.Drawing.Size size, uint options, out IntPtr bitmap);
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
