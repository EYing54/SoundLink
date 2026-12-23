using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Providers;

internal sealed partial class SpotifyLibrary
{
    private const int PageSize = 50;
    private const string DeviceHint = "请在本机 Spotify 桌面端播放音乐，并确认当前设备名与 Windows 设备名称一致、没有重名电脑。";
    private sealed record Song(string Title, string? Artist, string? PlayUri);
    private sealed record Playback(string Device, string? Now);
    private sealed record Queue(string? Now, Song? Current, Song[] Songs);

    private static string? Label(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return new string(value.Trim().Where(c => !char.IsControl(c)).Take(200).ToArray());
    }

    private static bool ValidId(string? id) => id?.Length is >= 1 and <= 64 && id.All(char.IsAsciiLetterOrDigit);
    private static bool Yes(JsonElement row, string key) => Field(row, key).ValueKind == JsonValueKind.True;

    private static Song SongFrom(JsonElement item, bool local = false)
    {
        var title = Label(Text(item, "name")) ?? "不可用的曲目";
        var uri = Text(item, "uri");
        var artists = Field(item, "artists");
        var by = artists.ValueKind == JsonValueKind.Array
            ? Label(string.Join("、", artists.EnumerateArray().Select(artist => Text(artist, "name"))
                .Where(name => !string.IsNullOrWhiteSpace(name)))) : null;
        if (local || Yes(item, "is_local")) return new(title, "Spotify 本地文件，无法点播", null);
        if (Text(item, "type") == "episode") return new(title, "播客节目，暂不支持点播", null);
        if (Text(item, "type") != "track" || uri == null || !uri.StartsWith("spotify:track:", StringComparison.Ordinal)
            || !ValidId(uri["spotify:track:".Length..]) || Field(item, "is_playable").ValueKind == JsonValueKind.False ||
            Text(Field(item, "restrictions"), "reason") != null)
            return new(title, "当前不可点播", null);
        return new(title, by, uri);
    }

    private static Song FromPlaylist(JsonElement row)
    {
        var item = Field(row, "item");
        // Older responses used "track". An explicit null is an unavailable item.
        return SongFrom(item.ValueKind == JsonValueKind.Undefined ? Field(row, "track") : item, Yes(row, "is_local"));
    }

    public Task<LibraryPage> PlaylistsAsync(CancellationToken ct) => PageAsync(null, null, 0, ct);

    private static string PlaylistPath(string id, int offset, int limit) =>
        $"playlists/{id}/items?limit={limit}&offset={offset}&additional_types=track,episode";

    private static JsonElement Entries(JsonElement page, int offset)
    {
        if (Field(page, "items") is not { ValueKind: JsonValueKind.Array } items)
            throw new LibraryException("UNSUPPORTED", "Spotify 暂未提供该歌单内容。");
        if (Field(page, "offset") is { ValueKind: JsonValueKind.Number } actual && actual.GetInt32() != offset)
            throw new LibraryException("STALE_MEDIA");
        return items;
    }

    private Task<LibraryPage> PageAsync(CancellationToken? lease, string? listId, int offset, CancellationToken ct) =>
        RunAsync(lease, ct, async (account, cancel) =>
        {
            var data = await ApiAsync(listId == null ? $"me/playlists?limit={PageSize}&offset={offset}"
                : PlaylistPath(listId, offset, PageSize), cancel);
            var items = Entries(data, offset);
            var rows = new List<LibraryRow>();
            for (int i = 0; i < items.GetArrayLength(); i++)
            {
                var row = items[i];
                if (listId == null)
                {
                    var id = Text(row, "id");
                    if (!ValidId(id)) continue;
                    rows.Add(new LibraryRow(Label(Text(row, "name")) ?? "未命名歌单",
                        Label(Text(Field(row, "owner"), "display_name")),
                        Play: next => PlayContextAsync(account, id!, next),
                        Open: next => PageAsync(account, id, 0, next)));
                    continue;
                }
                var song = FromPlaylist(row);
                // Use the original absolute position, including nulls, unavailable
                // items and duplicates. A URI alone cannot identify an occurrence.
                int position = checked(offset + i);
                rows.Add(new LibraryRow(song.Title, song.Artist, Play: song.PlayUri is { } uri
                    ? next => PlayPlaylistAsync(account, listId, position, uri, next) : null));
            }
            int following = checked(offset + items.GetArrayLength());
            bool more = !string.IsNullOrEmpty(Text(data, "next")) && following > offset && following <= 100_000;
            return new LibraryPage(rows, more ? next => PageAsync(account, listId, following, next) : null,
                listId == null ? "Spotify 官方编辑歌单可能无法读取。" : "点播需要 Spotify Premium 和本机活跃的桌面客户端。");
        });

    // A playlist context includes tracks beyond the first page. Spotify may also
    // allow context playback when its editorial playlist items are not readable.
    private Task PlayContextAsync(CancellationToken owner, string id, CancellationToken ct) =>
        RunAsync(owner, ct, async (_, cancel) =>
        {
            var playback = await ActiveAsync(true, cancel);
            await PlayAsync(playback.Device, new { context_uri = "spotify:playlist:" + id }, cancel);
            return true;
        });

    private Task PlayPlaylistAsync(CancellationToken owner, string id, int position, string uri, CancellationToken ct) =>
        RunAsync(owner, ct, async (_, cancel) =>
        {
            var entries = Entries(await ApiAsync(PlaylistPath(id, position, 1), cancel), position);
            if (entries.GetArrayLength() != 1 || FromPlaylist(entries[0]).PlayUri != uri)
                throw new LibraryException("STALE_MEDIA", "歌单已更改，请重新打开后点播。");
            var playback = await ActiveAsync(true, cancel);
            await PlayAsync(playback.Device, new { context_uri = "spotify:playlist:" + id,
                offset = new { position }, position_ms = 0 }, cancel);
            return true;
        });

    public Task<LibraryPage> QueueAsync(CancellationToken ct) => RunAsync(null, ct, async (account, cancel) =>
    {
        var playback = await ActiveAsync(false, cancel);
        var queue = await ReadQueueAsync(cancel);
        if (queue.Now != playback.Now) throw new LibraryException("STALE_MEDIA");
        var rows = new List<LibraryRow>();
        if (queue.Current is { } current) rows.Add(new LibraryRow(current.Title, current.Artist, true));
        for (int i = 0; i < queue.Songs.Length; ++i)
        {
            var song = queue.Songs[i];
            int index = i;
            rows.Add(new LibraryRow(song.Title, song.Artist, Play: song.PlayUri is { } uri
                ? next => PlayQueuedAsync(account, playback, index, uri, next) : null));
        }
        return new LibraryPage(rows, Hint: "点播会从所选曲目开始重建播放队列，仅保留 Spotify 返回的后续可播歌曲。");
    });

    private async Task<Queue> ReadQueueAsync(CancellationToken ct)
    {
        var data = await ApiAsync("me/player/queue", ct);
        var current = Field(data, "currently_playing");
        if (Field(data, "queue") is not { ValueKind: JsonValueKind.Array } queue)
            throw new LibraryException("NO_DEVICE", DeviceHint);
        return new Queue(Text(current, "uri"), current.ValueKind == JsonValueKind.Object ? SongFrom(current) : null,
            queue.EnumerateArray().Select(row => SongFrom(row)).ToArray());
    }

    private Task PlayQueuedAsync(CancellationToken owner, Playback expected, int index, string uri, CancellationToken ct) =>
        RunAsync(owner, ct, async (_, cancel) =>
        {
            var fresh = await ReadQueueAsync(cancel);
            if (fresh.Now != expected.Now || index >= fresh.Songs.Length || fresh.Songs[index].PlayUri != uri)
                throw new LibraryException("STALE_MEDIA", "播放队列已更改，请刷新后再点播。");
            var local = await ActiveAsync(true, cancel);
            if (local != expected) throw new LibraryException("STALE_MEDIA");
            // Spotify offers no jump-to-queue-index endpoint. Explicit URI playback
            // keeps order and repetitions within the visible playable suffix.
            var uris = fresh.Songs.Skip(index).Select(song => song.PlayUri).OfType<string>().ToArray();
            await PlayAsync(local.Device, new { uris, position_ms = 0 }, cancel);
            return true;
        });

    private Task PlayAsync(string device, object body, CancellationToken ct) =>
        ApiAsync("me/player/play?device_id=" + Uri.EscapeDataString(device), ct, body);

    private static bool ThisComputer(JsonElement device) =>
        string.Equals(Text(device, "type"), "Computer", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Text(device, "name"), Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    private static string LocalId(JsonElement device)
    {
        var id = Text(device, "id");
        if (!ThisComputer(device) || !Yes(device, "is_active") || string.IsNullOrWhiteSpace(id))
            throw new LibraryException("NO_DEVICE", DeviceHint);
        if (Field(device, "is_restricted").ValueKind != JsonValueKind.False || Yes(device, "is_private_session"))
            throw new LibraryException("DENIED", "Spotify 设备受限或正在使用私密会话。");
        return id;
    }

    private async Task<Playback> ActiveAsync(bool forControl, CancellationToken ct)
    {
        // Device names can collide. Only control a unique, currently active
        // computer and always address the verified device ID explicitly.
        string? verifiedId = null;
        if (forControl)
        {
            var available = Field(await ApiAsync("me/player/devices", ct), "devices");
            if (available.ValueKind != JsonValueKind.Array) throw new LibraryException("NO_DEVICE", DeviceHint);
            var matches = available.EnumerateArray().Where(ThisComputer).ToArray();
            if (matches.Length != 1) throw new LibraryException("NO_DEVICE", DeviceHint);
            verifiedId = LocalId(matches[0]);
        }
        var data = await ApiAsync("me/player", ct);
        var id = LocalId(Field(data, "device"));
        if (forControl)
        {
            if (verifiedId != id) throw new LibraryException("NO_DEVICE", DeviceHint);
            var restrictions = Field(Field(data, "actions"), "disallows");
            if (Yes(restrictions, "interrupting_playback") || Text(data, "currently_playing_type") == "ad")
                throw new LibraryException("DENIED", "Spotify 暂不允许中断当前播放。");
        }
        return new(id, Text(Field(data, "item"), "uri"));
    }
}
