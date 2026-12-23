using System.Reflection;
using System.Text.Json;
using SoundLink;
using SoundLink.Media;

// Exercise the full JSON -> media engine -> endpoint path with no access to host audio.
using var engine = new MediaEngine();
await engine.StartAsync();
var protocol = new Protocol(() => engine.State, engine.GetArt, engine.ExecuteAsync);
var pollVolume = typeof(MediaEngine).GetMethod("PollVolumeAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
    .CreateDelegate<Func<Task>>(engine);
var initial = engine.State;
int passed = 0;
void Check(string label, bool passedCheck)
{
    if (!passedCheck) throw new InvalidOperationException(label);
    ++passed;
    Console.WriteLine("PASS " + label);
}

async Task<string> DragEnded(MediaState from, int percent)
{
    var request = JsonSerializer.Serialize(new { v = 1, type = "command", epoch = from.Epoch,
        action = "setVolume", id = Guid.NewGuid(), value = percent, volumeEpoch = from.VolumeEpoch });
    using var result = JsonDocument.Parse(await protocol.HandleAsync(request));
    return result.RootElement.GetProperty("code").GetString()!;
}

Check("Speaker available", initial.Volume == 20 && initial.VolumeEpoch.Length > 0);
SystemVolume.Current = new("headphones", 20);
await pollVolume();
Check("Equal levels still notify both clients", engine.State.Seq > initial.Seq &&
    engine.State.VolumeEpoch != initial.VolumeEpoch && engine.State.Volume == 20);
Check("Old drag never writes new headphones", await DragEnded(initial, 80) == "STALE_VOLUME" &&
    SystemVolume.Writes == 0 && SystemVolume.Current.Percent == 20);
Check("New drag to current device succeeds", await DragEnded(engine.State, 30) == "OK" &&
    SystemVolume.Current.Percent == 30 && engine.State.Volume == 30);
SystemVolume.Current = new("speaker", 20);
Check("Change between polling and commit", await DragEnded(engine.State, 90) == "STALE_VOLUME" &&
    SystemVolume.Current.Percent == 20 && SystemVolume.Writes == 1);
Check("Returning to original speaker cannot resurrect old gesture",
    await DragEnded(initial, 80) == "STALE_VOLUME" && SystemVolume.Writes == 1);

// With no system media sessions, a phone can select the PC's local queue
// without starting playback and then explicitly play an advertised item.
var folder = Directory.CreateTempSubdirectory("soundlink-test-");
try
{
    WindowsAudio.Folder = folder.FullName;
    File.WriteAllBytes(Path.Combine(folder.FullName, "01.mp3"), [1]);
    File.WriteAllBytes(Path.Combine(folder.FullName, "02.mp3"), [2]);
    using var local = new MediaEngine();
    await local.StartAsync();
    var api = new Protocol(() => local.State, local.GetArt, local.ExecuteAsync);
    string id = local.State.Launchers.Single().Id;
    async Task<string> Run(string action, string? mediaId = null, string? target = null)
    {
        var json = JsonSerializer.Serialize(new { v = 1, type = "command", epoch = local.State.Epoch,
            action, id = Guid.NewGuid(), target = target ?? id, mode = action == "selectSource" ? "selectOnly" : null, mediaId });
        using var result = JsonDocument.Parse(await api.HandleAsync(json));
        return result.RootElement.GetProperty("code").GetString()!;
    }
    Check("Local source selection loads a stopped queue",
        await Run("selectSource") == "OK" && local.State.Sources.Single().Playback == "stopped");
    var queue = local.State.Sources.Single().Queue;
    Check("Playback requires a current advertised queue entry", await Run("playQueue", "missing") == "STALE_MEDIA");
    Check("Requested queue entry is selected and playing",
        await Run("playQueue", queue[1].Id) == "OK" && local.State.Sources.Single().Queue[1].Current &&
        local.State.Sources.Single().Playback == "playing");
    string? media = local.State.Sources.Single().MediaId;
    File.WriteAllBytes(Path.Combine(folder.FullName, "03.mp3"), [3]);
    Check("Selecting local again refreshes the queue without starting over",
        await Run("selectSource") == "OK" && local.State.Sources.Single() is
            { Playback: "playing", Queue.Count: 3 } playing && playing.MediaId == media);
    var manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.Latest;
    manager.SetSession("external");
    Check("Paused local queue stays available while another source is selected",
        await Run("pause", media) == "OK" && await Run("selectSource", target: "external") == "OK" &&
        local.State.Selected == "external" && local.State.Sources.Single(s => s.Id == id).Playback == "paused");
    manager.SetSession(null);
    Check("Last external session closing publishes a controllable local queue",
        local.State.Selected == id && local.State.Sources.Single().MediaId == media &&
        await Run("next", media) == "OK" && local.State.Sources.Single().Queue[2].Current);
}
finally { folder.Delete(recursive: true); }
Console.WriteLine($"Passed {passed} media engine integration checks.");
