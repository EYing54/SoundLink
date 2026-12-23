using SoundLink.Media;

// Exercises the same command coordinator used by the WPF UI and phone.
// No Windows APIs, speakers, players or network connections are used here.
var cases = new (string Name, Func<Task> Test)[]
{
    ("Restore selection without transport commands", Restore),
    ("Initial system preference and explicit selection", InitialBinding),
    ("Sessions of one application have independent identities", SameApp),
    ("Selection without playback, then target-specific controls", SelectOnly),
    ("A missing switch preference only selects the target", DefaultSelectOnly),
    ("Launch targets never become an implicit selection", NoImplicitLaunch),
    ("Late session attaches only to its own launcher", SessionAttachment),
    ("A launch failure or revocation does not pause old audio", CancelledLaunch),
    ("Auto-play waits for a real session", LaunchAndPlay),
    ("A later selection cancels a launch in progress", LaunchRace),
    ("Launch catalog never dispatches arbitrary targets", TargetValidation),
    ("File queue ignores links, subdirectories, and other file types", MusicFiles),
    ("Local playlist selects, seeks, advances, pauses and restores", PlaylistPlayback),
    ("A loaded local queue remains controllable after external sessions disappear", PlaylistFallback),
    ("Rescanning local files preserves playback, identity and position", PlaylistRefresh),
    ("Refreshing removed tracks never substitutes another song while playing", PlaylistRemoved),
    ("Deleted and replaced files are not playable by an old ID", PlaylistReplacement),
    ("Disconnect during opening cancels playback", PlaylistCancel),
    ("A late auto-advance cannot close newer audio", PlaylistRace),
    ("Pause old, then start new, without repeated commands", AutoSwitch),
    ("A non-playing selection does not hide the active stream", Divergent),
    ("Two active streams block ambiguous automatic playback", Ambiguous),
    ("Another app starts while the old source is pausing", ConcurrentPlayback),
    ("Failed or unsupported pause never starts the new source", PauseRejected),
    ("A provider accepting pause is not proof of a paused state", PauseNotConfirmed),
    ("Rejected play leaves both paused without surprise recovery", PlayRejected),
    ("A new selection supersedes a pending switch", RacedSwitch),
    ("Returning to the original source while its pause is in flight", ReturnDuringPause),
    ("Returning to the original source while a new player starts", ReturnDuringPlay),
    ("A late pause confirmation cannot leave the latest target paused", DelayedPause),
    ("Select-only never resumes the old source implicitly", ReturnSelectOnly),
    ("Cancellation while queued cannot initiate playback", CancelledQueue),
    ("Disconnected caller cannot perform step two of a switch", CancelledSwitch),
    ("Session closed before playback, same app reopened", Reopened),
    ("An old seek cannot target the next song", StaleSeek),
    ("Malformed and disabled operations never reach the player", Invalid),
    ("Already-applied play and pause don't toggle twice", Idempotent),
    ("Cancelled operation releases the command queue", Cancelled),
    ("Timeline uses media-relative milliseconds and seek ticks", Timeline),
    ("No timeline, live content and limited seek bounds", SeekBounds),
    ("Only bounded Chrome timelines can try an unadvertised seek", BrowserSeek),
    ("Chrome seek requires a new position distinct from normal playback", BrowserSeekConfirmation),
    ("Chrome rejection expires and cannot suppress the next track", BrowserSeekRetry),
    ("Sparse timelines preserve pauses, rate changes and seeks", SparseTimeline),
    ("Sparse timelines advance without a wall-clock timestamp", MissingTimestamp),
    ("Output changes rotate the generation even at equal volume", EndpointChange),
    ("Queued volume is rejected after an endpoint switch", QueuedVolume),
    ("A stale endpoint discovered on write is never modified", SwappedOnWrite),
    ("Disconnected caller cannot commit a queued volume change", CancelledVolume),
    ("Revoked phone does not discard a queued local volume write", LocalVolume),
    ("Transient metadata failure recovers in the same generation", MetadataRetry),
    ("Metadata retries are bounded and stop on track changes", MetadataLimit),
    ("A timed-out metadata provider can recover on retry", MetadataTimeout),
    ("Artwork uses the app icon until a track has a cover", IconFallback),
    ("Late artwork and metadata never replace the current track", DelayedArtwork)
};

foreach (var test in cases)
{
    await test.Test().WaitAsync(TimeSpan.FromSeconds(5));
    Console.WriteLine("PASS " + test.Name);
}
Console.WriteLine($"Passed {cases.Length}/{cases.Length} media policy checks.");

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected {expected}, got {actual}");
}

static async Task Restore()
{
    var s = new Scenario();
    Equal("a", s.Control.Selected);
    s.Control.Reconcile("b");
    Equal("a", s.Control.Selected);
    s.Players.Remove("a");
    s.Control.Reconcile("b");
    Equal("b", s.Control.Selected);
    s.Players.Clear();
    s.Control.Reconcile(null);
    Equal(null, s.Control.Selected);
    Equal("", s.Log);
    Equal("sourceGone", await s.Do("next", "a"));
}

static async Task InitialBinding()
{
    var s = new Scenario();
    s.A.State = s.A.State with { Playback = "paused" };
    s.Control.Reconcile("b");
    Equal("b", s.Control.Selected);
    s.A.State = s.A.State with { Playback = "playing" };
    s.Control.Reconcile("a");
    Equal("a", s.Control.Selected);
    s.B.State = s.B.State with { Playback = "playing" };
    s.Control.Reconcile("b");
    Equal("b", s.Control.Selected);
    await s.Do("selectSource", "c", mode: "selectOnly");
    s.Control.Reconcile("a");
    Equal("c", s.Control.Selected);
    s.Players.Remove("c");
    s.Control.Reconcile("b");
    Equal("b", s.Control.Selected);
    Equal("", s.Log);
}

static async Task SameApp()
{
    var s = new Scenario();
    s.B.State = s.B.State with { App = s.A.State.App };
    Equal("ok", await s.Do("selectSource", "b", mode: "selectOnly"));
    Equal("ok", await s.Do("next", "b"));
    Equal("staleSelection", await s.Do("next", "a"));
    Equal("b.next", s.Log);
}

static async Task SelectOnly()
{
    var s = new Scenario();
    Equal("ok", await s.Do("selectSource", "b", mode: "selectOnly"));
    Equal("b", s.Control.Selected);
    Equal("playing", s.A.State.Playback);
    Equal("paused", s.B.State.Playback);
    s.Control.Reconcile("a");
    Equal("b", s.Control.Selected);
    Equal("staleSelection", await s.Do("pause", "a"));
    Equal("ok", await s.Do("next", "b"));
    Equal("ok", await s.Do("previous", "b"));
    Equal("b.next b.previous", s.Log);
}

static async Task AutoSwitch()
{
    var s = new Scenario();
    Equal("ok", await s.Do("selectSource", "b", mode: "autoPlay"));
    Equal("b", s.Control.Selected);
    Equal("paused", s.A.State.Playback);
    Equal("playing", s.B.State.Playback);
    Equal("ok", await s.Do("selectSource", "b"));
    Equal("a.pause b.play", s.Log);
}

static async Task DefaultSelectOnly()
{
    var s = new Scenario();
    Equal("ok", await s.Control.ExecuteAsync("selectSource", "b", null, null, null, default));
    Equal("b", s.Control.Selected);
    Equal("", s.Log);
}

static async Task NoImplicitLaunch()
{
    var s = new Scenario();
    s.Players.Clear();
    var launcher = new FakeLauncher();
    s.Players.Add(launcher.Descriptor.Id, launcher);
    s.Control.Reconcile(null);
    Equal(null, s.Control.Selected);
    Equal(0, launcher.Starts);
    Equal("ok", await s.Do("selectSource", launcher.Descriptor.Id, mode: "selectOnly"));
    Equal(1, launcher.Starts);
    Equal(launcher.Descriptor.Id, s.Control.Selected);
    Equal("", s.Log);
}

static async Task SessionAttachment()
{
    var s = new Scenario();
    var launcher = new FakeLauncher();
    string id = launcher.Descriptor.Id;
    s.Players[id] = launcher;
    Equal("ok", await s.Do("selectSource", id, mode: "selectOnly"));
    s.Control.Reconcile("a");
    Equal(id, s.Control.Selected);
    s.B.State = s.B.State with { LauncherId = id };
    s.Control.Reconcile("a");
    Equal("b", s.Control.Selected);
    Equal("ok", await s.Do("selectSource", id, mode: "selectOnly"));
    Equal(1, launcher.Starts);
    Equal("", s.Log);
}

static async Task CancelledLaunch()
{
    var s = new Scenario();
    var launcher = new FakeLauncher { Result = "launchFailed" };
    string id = launcher.Descriptor.Id;
    s.Players[id] = launcher;
    Equal("launchFailed", await s.Do("selectSource", id));
    Equal("a", s.Control.Selected);
    using var cancel = new CancellationTokenSource();
    launcher.Result = "ok";
    var pending = s.Control.ExecuteAsync("selectSource", id, null, null, "autoPlay", cancel.Token);
    cancel.Cancel();
    await ExpectCancelled(pending);
    Equal("", s.Log);
}

static async Task LaunchAndPlay()
{
    var s = new Scenario();
    var launcher = new FakeLauncher();
    string id = launcher.Descriptor.Id;
    s.Players[id] = launcher;
    var pending = s.Do("selectSource", id);
    Equal(false, pending.IsCompleted);
    Equal("", s.Log);
    s.B.State = s.B.State with { LauncherId = id };
    s.Control.Reconcile("b");
    Equal("ok", await pending);
    Equal("b", s.Control.Selected);
    Equal("a.pause b.play", s.Log);
}

static async Task LaunchRace()
{
    var s = new Scenario();
    var launcher = new FakeLauncher();
    string id = launcher.Descriptor.Id;
    s.Players[id] = launcher;
    var pending = s.Do("selectSource", id);
    var late = s.Do("selectSource", "b", mode: "selectOnly");
    Equal("staleSelection", await pending);
    Equal("ok", await late);
    Equal("b", s.Control.Selected);
    Equal("", s.Log);
}

static async Task TargetValidation()
{
    var s = new Scenario();
    foreach (var target in new[] { "launch:chrome", "launch:../app", "file:///unknown", "launch:custom" })
        Equal("sourceGone", await s.Do("selectSource", target));
    Equal("launch:spotify", DesktopLaunchers.Identify("Spotify.exe", ""));
    Equal("launch:spotify", DesktopLaunchers.Identify(@"C:\Users\test\AppData\Roaming\Spotify\Spotify.exe", ""));
    Equal("launch:spotify", DesktopLaunchers.Identify("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", ""));
    Equal("launch:ytmusic", DesktopLaunchers.Identify("YouTube Music.exe", ""));
    Equal("launch:ytmusic", DesktopLaunchers.Identify("com.github.th-ch.youtube-music", ""));
    Equal("launch:ytmusic", DesktopLaunchers.Identify("com.github.pear-devs.pear-desktop", ""));
    Equal("launch:ytmusic", DesktopLaunchers.Identify(@"C:\Programs\youtube-music\YouTube Music.exe", ""));
    Equal(null, DesktopLaunchers.Identify("Chrome.exe", "Chrome"));
    Equal(null, DesktopLaunchers.Identify("Chrome.exe", "Spotify"));
    Equal(null, DesktopLaunchers.Identify(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "YouTube Music"));
    Equal("", s.Log);
}

static Task MusicFiles()
{
    using var files = new MusicDirectory();
    Directory.CreateDirectory(Path.Combine(files.Path, "subfolder"));
    File.WriteAllText(Path.Combine(files.Path, "subfolder", "hidden.mp3"), "fake");
    File.WriteAllText(Path.Combine(files.Path, "tracks.m3u"), "other");
    File.WriteAllText(Path.Combine(files.Path, "empty.mp3"), "");
    if (!OperatingSystem.IsWindows())
        File.CreateSymbolicLink(Path.Combine(files.Path, "link.mp3"), files.First);
    var scanned = MediaFiles.Scan(files.Path, default);
    Equal(2, scanned.Length);
    Equal("A", scanned[0].Artist);
    Equal("One", scanned[0].Title);
    Equal(true, MediaFiles.Available(scanned[0]));
    Equal(false, scanned[0].Id.Contains(files.Path));
    for (int i = 0; i < 140; i++) File.WriteAllText(Path.Combine(files.Path, $"{i}.wav"), "x");
    Equal(MediaFiles.QueueLimit, MediaFiles.Scan(files.Path, default).Length);
    return Task.CompletedTask;
}

static async Task PlaylistPlayback()
{
    using var files = new MusicDirectory();
    string id;
    using (var local = files.Player())
    {
        var s = new Scenario();
        id = local.Descriptor.Id;
        s.Players[id] = local;
        Equal("staleSelection", await s.Do("playQueue", id, "fake"));
        Equal("ok", await s.Do("selectSource", id, mode: "selectOnly"));
        Equal(0, files.Audio.Count);
        Equal("staleMedia", await s.Do("playQueue", id, "fake"));
        Equal("ok", await s.Do("playQueue", id, local.Read().Queue[0].Id));
        var first = local.Read().MediaId;
        Equal("playing", local.Read().Playback);
        files.Audio[0].Finish();
        Equal("Two", local.Read().Title);
        Equal(true, local.Read().Queue[1].Current);
        Equal("staleMedia", await s.Do("seek", id, first, 1400));
        Equal("ok", await s.Do("seek", id, local.Read().MediaId, 1400));
        Equal("ok", await s.Do("pause", id));
        Equal("", s.Log);
        Equal("paused", local.Read().Playback);
    }
    using var again = files.Player();
    Equal("ok", await again.PrepareAsync(default));
    Equal("Two", again.Read().Title);
    Equal("stopped", again.Read().Playback);
    Equal(true, await again.SendAsync("play", null, default));
    Equal(1400L, again.Read().PositionMs);
    files.Audio[^1].Finish();
    Equal("stopped", again.Read().Playback);
}

static async Task PlaylistFallback()
{
    using var files = new MusicDirectory();
    using var local = files.Player();
    string id = local.Descriptor.Id;
    var players = new Dictionary<string, IPlayer> { [id] = local };
    var control = new MediaControl(players);
    Task<string> Send(string action, string target, string? media = null) =>
        control.ExecuteAsync(action, target, media, null, action == "selectSource" ? "selectOnly" : null, default);
    control.Reconcile(null);
    Equal(null, control.Selected);
    Equal("ok", await Send("selectSource", id));
    Equal("ok", await Send("play", id));
    Equal("ok", await Send("pause", id));
    players["ext"] = new FakePlayer("ext", "Spotify", []);
    Equal("ok", await Send("selectSource", "ext"));
    players.Remove("ext");
    control.Reconcile(null);
    Equal(id, control.Selected);
    Equal("paused", local.Read().Playback);
    Equal("ok", await Send("next", id, local.Read().MediaId));
    Equal("ok", await Send("playQueue", id, local.Read().Queue[0].Id));
    Equal("ok", await Send("pause", id));
    players["ext"] = new FakePlayer("ext", "Spotify", []);
    control.Reconcile(null);
    Equal("ext", control.Selected);
}

static async Task PlaylistRefresh()
{
    using var files = new MusicDirectory();
    using var local = files.Player();
    var scenario = new Scenario();
    string id = local.Descriptor.Id;
    scenario.Players[id] = local;
    Task<string> Refresh() => scenario.Do("selectSource", id, mode: "selectOnly");
    Equal("ok", await Refresh());
    Equal("ok", await scenario.Do("play", id));
    var media = local.Read().MediaId;
    Equal("ok", await scenario.Do("seek", id, media, 12345));
    var first = Path.Combine(files.Path, "00.mp3");
    File.WriteAllText(first, "new");
    Equal("ok", await Refresh());
    Equal(3, local.Read().Queue.Count);
    Equal(true, local.Read().Queue[1].Current);
    Equal(media, local.Read().MediaId);
    Equal(12345L, local.Read().PositionMs);
    Equal("playing", local.Read().Playback);
    Equal("ok", await scenario.Do("pause", id));
    File.Delete(first);
    Equal("ok", await Refresh());
    Equal(2, local.Read().Queue.Count);
    Equal(true, local.Read().Queue[0].Current);
    Equal(media, local.Read().MediaId);
    Equal(12345L, local.Read().PositionMs);
    Equal("paused", local.Read().Playback);
    Equal(1, files.Audio.Count);
    File.Delete(files.First);
    File.Delete(files.Second);
    File.WriteAllText(Path.Combine(files.Path, "C - Three.mp3"), "3");
    Equal("ok", await Refresh());
    Equal("stopped", local.Read().Playback);
    Equal("Three", local.Read().Title);
    Equal("staleMedia", await scenario.Do("play", id, media));
    Equal("ok", await scenario.Do("play", id, local.Read().MediaId));
    Equal("", scenario.Log);
}

static async Task PlaylistRemoved()
{
    using var files = new MusicDirectory();
    using var local = files.Player();
    Equal("ok", await local.PrepareAsync(default));
    Equal(true, await local.SendAsync("play", null, default));
    var previous = local.Read();
    File.Delete(files.First);
    Equal("ok", await local.PrepareAsync(default));
    Equal(previous.MediaId, local.Read().MediaId);
    Equal("One", local.Read().Title);
    Equal("playing", local.Read().Playback);
    Equal(1, local.Read().Queue.Count);
    Equal(false, local.Read().Queue[0].Current);
    Equal(false, await local.PlayItemAsync(previous.Queue[0].Id, default));
    Equal(1, files.Audio.Count);
    files.Audio[0].Finish();
    Equal("Two", local.Read().Title);
    Equal(true, local.Read().Queue[0].Current);
    File.Delete(files.Second);
    Equal("ok", await local.PrepareAsync(default));
    Equal("playing", local.Read().Playback);
    Equal(0, local.Read().Queue.Count);
    files.Audio[1].Finish();
    Equal("stopped", local.Read().Playback);
    Equal(null, local.Read().MediaId);
    Equal(null, local.Read().Title);
}

static async Task PlaylistReplacement()
{
    using var files = new MusicDirectory();
    using var local = files.Player();
    Equal("ok", await local.PrepareAsync(default));
    string id = local.Read().Queue[0].Id;
    File.WriteAllText(files.First, "different-content");
    Equal(false, await local.PlayItemAsync(id, default));
    File.Delete(files.First);
    File.Delete(files.Second);
    Equal("localEmpty", await local.PrepareAsync(default));
    Equal(0, local.Read().Queue.Count);
    Equal(0, files.Audio.Count);
}

static async Task PlaylistCancel()
{
    using var files = new MusicDirectory { WaitOnAudio = 0 };
    using var local = files.Player();
    Equal("ok", await local.PrepareAsync(default));
    using var ct = new CancellationTokenSource();
    var play = local.SendAsync("play", null, ct.Token);
    ct.Cancel();
    await ExpectCancelled(play);
    files.Barrier.SetResult(true);
    Equal(false, files.Audio[0].Started);
    Equal("stopped", local.Read().Playback);
}

static async Task PlaylistRace()
{
    using var files = new MusicDirectory { WaitOnAudio = 1 };
    using var local = files.Player();
    Equal("ok", await local.PrepareAsync(default));
    Equal(true, await local.SendAsync("play", null, default));
    files.Audio[0].Finish();
    Equal(true, await local.PlayItemAsync(local.Read().Queue[0].Id, default));
    files.Barrier.SetResult(true);
    await Task.Delay(20);
    Equal(false, files.Audio[1].Started);
    Equal("One", local.Read().Title);
    Equal("playing", local.Read().Playback);
}

static async Task Divergent()
{
    var s = new Scenario();
    await s.Do("selectSource", "b", mode: "selectOnly");
    Equal("ok", await s.Do("selectSource", "c"));
    Equal("a.pause c.play", s.Log);
}

static async Task Ambiguous()
{
    var s = new Scenario();
    s.B.State = s.B.State with { Playback = "playing" };
    Equal("ambiguousPlayback", await s.Do("selectSource", "c"));
    Equal("a", s.Control.Selected);
    Equal("ok", await s.Do("selectSource", "c", mode: "selectOnly"));
    Equal("c", s.Control.Selected);
    Equal("", s.Log);
}

static async Task ConcurrentPlayback()
{
    var s = new Scenario();
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.A.Delay = gate.Task;
    var pending = s.Do("selectSource", "c");
    s.B.State = s.B.State with { Playback = "playing" };
    gate.SetResult();
    Equal("ambiguousPlayback", await pending);
    Equal("a.pause", s.Log);
}

static async Task PauseRejected()
{
    var s = new Scenario();
    s.A.State = s.A.State with { CanPause = false };
    Equal("unsupported", await s.Do("selectSource", "b"));
    Equal("", s.Log);
    s.A.State = s.A.State with { CanPause = true };
    s.A.Result = false;
    Equal("pauseFailed", await s.Do("selectSource", "b"));
    Equal("a", s.Control.Selected);
    Equal("a.pause", s.Log);
}

static async Task PauseNotConfirmed()
{
    var s = new Scenario();
    s.A.Ignore = true;
    Equal("pauseFailed", await s.Do("selectSource", "b"));
    Equal("a.pause", s.Log);
}

static async Task PlayRejected()
{
    var s = new Scenario();
    s.B.Result = false;
    Equal("playFailed", await s.Do("selectSource", "b"));
    Equal("b", s.Control.Selected);
    Equal("paused", s.A.State.Playback);
    Equal("paused", s.B.State.Playback);
    Equal("a.pause b.play", s.Log);
}

static async Task RacedSwitch()
{
    var s = new Scenario();
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.A.Delay = gate.Task;
    var first = s.Do("selectSource", "b");
    var last = s.Do("selectSource", "c");
    gate.SetResult();
    Equal("staleSelection", await first);
    Equal("ok", await last);
    Equal("c", s.Control.Selected);
    Equal("a.pause c.play", s.Log);
}

static async Task ReturnDuringPause()
{
    var s = new Scenario();
    var pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.A.Delay = pause.Task;
    var first = s.Do("selectSource", "b");
    var last = s.Do("selectSource", "a");
    pause.SetResult();
    Equal("staleSelection", await first);
    Equal("ok", await last);
    Equal("a", s.Control.Selected);
    Equal("playing", s.A.State.Playback);
    Equal("paused", s.B.State.Playback);
    Equal("a.pause a.play", s.Log);
}

static async Task ReturnDuringPlay()
{
    var s = new Scenario();
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.B.Delay = start.Task;
    var first = s.Do("selectSource", "b");
    var last = s.Do("selectSource", "a");
    start.SetResult();
    Equal("staleSelection", await first);
    Equal("ok", await last);
    Equal("a", s.Control.Selected);
    Equal("playing", s.A.State.Playback);
    Equal("paused", s.B.State.Playback);
    Equal("a.pause b.play b.pause a.play", s.Log);
}

static async Task DelayedPause()
{
    var s = new Scenario();
    s.A.Ignore = true;
    var first = s.Do("selectSource", "b");
    var last = s.Do("selectSource", "a");
    await Task.Delay(105);
    s.A.State = s.A.State with { Playback = "paused" };
    s.A.Ignore = false;
    Equal("staleSelection", await first);
    Equal("ok", await last);
    Equal("playing", s.A.State.Playback);
    Equal("a.pause a.play", s.Log);
}

static async Task ReturnSelectOnly()
{
    var s = new Scenario();
    var pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.A.Delay = pause.Task;
    var first = s.Do("selectSource", "b");
    var last = s.Do("selectSource", "a", mode: "selectOnly");
    pause.SetResult();
    Equal("staleSelection", await first);
    Equal("ok", await last);
    Equal("a.pause", s.Log);
}

static async Task ExpectCancelled(Task operation)
{
    try { await operation; throw new InvalidOperationException("Operation must be cancelled"); }
    catch (OperationCanceledException) { }
}

static async Task CancelledQueue()
{
    var s = new Scenario();
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.A.Delay = gate.Task;
    var local = s.Do("selectSource", "b");
    using var phone = new CancellationTokenSource();
    var queued = s.Control.ExecuteAsync("selectSource", "c", null, null, "autoPlay", phone.Token);
    phone.Cancel();
    await ExpectCancelled(queued);
    gate.SetResult();
    Equal("ok", await local);
    Equal("a.pause b.play", s.Log);
}

static async Task CancelledSwitch()
{
    var s = new Scenario();
    using var phone = new CancellationTokenSource();
    s.A.AfterSend = phone.Cancel;
    var command = s.Control.ExecuteAsync("selectSource", "b", null, null, "autoPlay", phone.Token);
    await ExpectCancelled(command);
    Equal("a.pause", s.Log);
    Equal("a", s.Control.Selected);
    Equal("ok", await s.Do("play", "a"));
}

static async Task Reopened()
{
    var s = new Scenario();
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.A.Delay = gate.Task;
    var pending = s.Do("selectSource", "b");
    s.Players.Remove("b");
    s.Players.Add("b2", new FakePlayer("b2", "Spotify", new List<string>()));
    gate.SetResult();
    Equal("sourceGone", await pending);
    Equal("sourceGone", await s.Do("play", "b"));
    Equal("a.pause", s.Log);
}

static async Task StaleSeek()
{
    var s = new Scenario();
    Equal("staleMedia", await s.Do("seek", "a", media: "old", value: 2000));
    Equal("ok", await s.Do("seek", "a", media: "track", value: 2000));
    Equal(2000, s.A.Value);
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    s.A.Delay = gate.Task;
    var change = s.Do("next", "a");
    var queued = s.Do("seek", "a", media: "track", value: 1200);
    s.A.State = s.A.State with { MediaId = "new" };
    gate.SetResult();
    Equal("ok", await change);
    Equal("staleMedia", await queued);
    Equal("a.seek a.next", s.Log);
}

static async Task Invalid()
{
    var s = new Scenario();
    Equal("invalidArgument", await s.Do("seek", "a", value: 500));
    Equal("invalidArgument", await s.Do("seek", "a", media: "track", value: -1));
    Equal("invalidArgument", await s.Do("invalid", "a"));
    Equal("invalidArgument", await s.Do("selectSource", "a", mode: "invalid"));
    Equal("sourceGone", await s.Do("pause", "unknown"));
    s.A.State = s.A.State with { CanNext = false, CanSeek = false };
    Equal("unsupported", await s.Do("next", "a"));
    Equal("unsupported", await s.Do("seek", "a", media: "track", value: 1200));
    s.B.State = s.B.State with { CanPlay = false };
    Equal("unsupported", await s.Do("selectSource", "b"));
    Equal("", s.Log);
}

static async Task Idempotent()
{
    var s = new Scenario();
    Equal("ok", await s.Do("play", "a"));
    Equal("ok", await s.Do("pause", "a"));
    Equal("ok", await s.Do("pause", "a"));
    Equal("a.pause", s.Log);
}

static async Task Cancelled()
{
    var s = new Scenario();
    using var lifetime = new CancellationTokenSource();
    s.A.Delay = Task.Delay(Timeout.Infinite, lifetime.Token);
    var pending = s.Control.ExecuteAsync("selectSource", "b", null, null, "autoPlay", lifetime.Token);
    lifetime.Cancel();
    try { await pending; throw new InvalidOperationException("Should have been cancelled"); }
    catch (OperationCanceledException) { }
    s.A.Delay = Task.CompletedTask;
    Equal("ok", await s.Do("next", "a"));
    Equal("a.pause a.next", s.Log);
}

static Task Timeline()
{
    var t = MediaTimeline.Read(8000, 68000, 11000, 8000, 68000, 500, 1.5, true)!.Value;
    Equal(3750L, t.PositionMs);
    Equal(60000L, t.DurationMs);
    Equal(TimeSpan.FromSeconds(13).Ticks, t.SeekTicks(5000));
    Equal(3000L, MediaTimeline.Read(8000, 68000, 11000, 8000, 68000, 500, 1, false)!.Value.PositionMs);
    Equal(60000L, MediaTimeline.Read(0, 60000, 59000, 0, 60000, 2000, 1, true)!.Value.PositionMs);
    return Task.CompletedTask;
}

static Task SeekBounds()
{
    Equal(null, MediaTimeline.Read(0, 0, 0, 0, 0, 0, 1, true));
    Equal(null, MediaTimeline.Read(0, long.MaxValue, 0, 0, 0, 0, 1, true));
    Equal(false, MediaTimeline.Read(0, 60000, 0, 0, 0, 0, 1, true)!.Value.Seekable);
    var t = MediaTimeline.Read(0, 60000, 41000, 30000, 58000, -300, 1, true)!.Value;
    Equal(TimeSpan.FromSeconds(30).Ticks, t.SeekTicks(1000));
    Equal(TimeSpan.FromSeconds(58).Ticks, t.SeekTicks(60000));
    Equal(41000L, t.PositionMs);
    return Task.CompletedTask;
}

static Task SparseTimeline()
{
    var clock = new TimelineClock();
    var start = DateTimeOffset.UnixEpoch.AddDays(1);
    var sample = new TimelineSample(0, 120000, 10000, 0, 120000, start);
    long At(long elapsed, bool playing = true, double rate = 1) =>
        clock.Read(sample, playing, rate, elapsed, start.AddMilliseconds(elapsed))!.Value.PositionMs;
    Equal(10000L, At(0));
    Equal(20000L, At(10000, playing: false));
    clock.MetadataChanged();
    Equal(20000L, At(35000, playing: false));
    Equal(20000L, At(40000));
    Equal(25000L, At(45000, rate: 2));
    Equal(35000L, At(50000, rate: .5));
    Equal(35500L, At(51000, rate: .5));
    sample = sample with { Position = 23000, Updated = start.AddSeconds(52) };
    Equal(24000L, At(53000));
    // An updated seek range without a new position does not restart playback.
    sample = sample with { Min = 9000, Max = 100000 };
    Equal(25000L, At(54000, playing: false));
    Equal(25000L, At(59000, playing: false));
    Equal(25000L, At(60000, rate: 4));
    Equal(120000L, At(90000, rate: 4));
    return Task.CompletedTask;
}

static Task BrowserSeek()
{
    var valid = MediaTimeline.Read(0, 60000, 2100, 0, 60000, 0, 1, true)!.Value;
    Equal(true, valid.CanRequestSeek(false, true, false));
    Equal(false, valid.CanRequestSeek(false, true, true));
    Equal(false, valid.CanRequestSeek(false, false, false));
    Equal(true, valid.CanRequestSeek(true, true, true));
    var blank = valid with { MaxMs = 0 };
    Equal(false, blank.CanRequestSeek(false, true, false));
    return Task.CompletedTask;
}

static Task BrowserSeekConfirmation()
{
    var sent = DateTimeOffset.UnixEpoch.AddDays(3);
    var before = new TimelineSample(5000, 65000, 15000, 5000, 65000, sent);
    var attempt = new BrowserSeekAttempt(before, 10000, 11000, 1, sent);
    // Local interpolation can put an ignored seek within a second of the
    // requested position. It is not a new sample from the browser.
    Equal(false, attempt.Confirmed(before, 100));
    Equal(false, attempt.Confirmed(before with { Updated = sent.AddMilliseconds(100) }, 100));
    Equal(false, attempt.Confirmed(before with { Position = 15100, Updated = sent.AddMilliseconds(100) }, 100));
    Equal(false, attempt.Confirmed(before with { Position = 16000, Updated = sent.AddSeconds(1) }, 1000));
    Equal(false, attempt.Confirmed(before with { Position = 16000, Updated = sent.AddSeconds(-1) }, 100));
    Equal(false, attempt.Confirmed(before with { Position = 50000, Updated = sent.AddMilliseconds(100) }, 100));
    Equal(true, attempt.Confirmed(before with { Position = 16000, Updated = sent.AddMilliseconds(100) }, 100));
    Equal(true, attempt.Confirmed(before with { Position = 16200, Updated = sent.AddMilliseconds(200) }, 250));
    var paused = attempt with { Rate = 0, TargetMs = 0 };
    Equal(true, paused.Confirmed(before with { Position = 5000, Updated = sent.AddMilliseconds(800) }, 800));
    var unstamped = attempt with { Before = before with { Updated = default } };
    Equal(false, unstamped.Confirmed(unstamped.Before with { Position = 15100 }, 100));
    Equal(true, unstamped.Confirmed(unstamped.Before with { Position = 16000 }, 100));
    var sparse = attempt with { Before = before with { Updated = sent.AddSeconds(-25) },
        ShownMs = 35000, TargetMs = 36000 };
    Equal(false, sparse.Confirmed(before with { Position = 40100, Updated = sent.AddMilliseconds(100) }, 100));
    Equal(true, sparse.Confirmed(before with { Position = 41000, Updated = sent.AddMilliseconds(100) }, 100));
    // Seeking back to the initial anchor can change only the timestamp.
    Equal(true, (sparse with { TargetMs = 10000 }).Confirmed(before, 100));
    return Task.CompletedTask;
}

static Task BrowserSeekRetry()
{
    var retry = new BrowserSeekCooldown();
    Equal(false, retry.Blocked("track", 10));
    retry.Reject("track", 100);
    Equal(true, retry.Blocked("track", 500));
    Equal(false, retry.Blocked("next", 500));
    Equal(false, retry.Blocked("track", 10100));
    return Task.CompletedTask;
}

static Task MissingTimestamp()
{
    var clock = new TimelineClock();
    var sample = new TimelineSample(1000, 51000, 2000, 1000, 51000, default);
    long At(int elapsed) => clock.Read(sample, true, .5, elapsed, DateTimeOffset.UnixEpoch)!.Value.PositionMs;
    Equal(1000L, At(0));
    for (int i = 1; i <= 100; i++) At(i);
    Equal(1050L, At(100));
    Equal(3500L, At(5000));
    sample = sample with { Position = 15000 };
    Equal(14000L, At(6000));
    clock.MetadataChanged();
    Equal(14000L, At(8000));
    return Task.CompletedTask;
}

static async Task EndpointChange()
{
    var output = new FakeOutput();
    var volume = output.Create();
    Equal(true, await volume.PollAsync());
    string token = volume.Epoch;
    Equal(false, await volume.PollAsync());
    Equal("staleVolume", await volume.WriteAsync(60, null, default));
    output.Device = "headphones";
    Equal(true, await volume.PollAsync());
    Equal(false, token == volume.Epoch);
    Equal("staleVolume", await volume.WriteAsync(60, token, default));
    output.Device = "speakers";
    Equal(true, await volume.PollAsync());
    Equal("staleVolume", await volume.WriteAsync(60, token, default));
    Equal(0, output.Writes);
    token = volume.Epoch;
    Equal("ok", await volume.WriteAsync(55, token, default));
    Equal(55, volume.Percent);
    Equal(token, volume.Epoch);
    Equal(1, output.Writes);
    output.Device = null;
    Equal(true, await volume.PollAsync());
    Equal(-1, volume.Percent);
    Equal("volumeUnavailable", await volume.WriteAsync(15, volume.Epoch, default));
}

static async Task QueuedVolume()
{
    var output = new FakeOutput();
    var volume = output.Create();
    await volume.PollAsync();
    using var gate = new ManualResetEventSlim();
    output.Barrier = gate;
    var poll = volume.PollAsync();
    var command = volume.WriteAsync(60, volume.Epoch, default);
    output.Device = "headphones";
    gate.Set();
    Equal(true, await poll);
    Equal("staleVolume", await command);
    Equal(0, output.WriteAttempts);
}

static async Task SwappedOnWrite()
{
    var output = new FakeOutput();
    var volume = output.Create();
    await volume.PollAsync();
    var old = volume.Epoch;
    output.Device = "headphones";
    Equal("staleVolume", await volume.WriteAsync(60, old, default));
    Equal(0, output.Writes);
    Equal(false, old == volume.Epoch);
}

static async Task CancelledVolume()
{
    var output = new FakeOutput();
    var volume = output.Create();
    await volume.PollAsync();
    using var phone = new CancellationTokenSource();
    using var gate = new ManualResetEventSlim();
    output.Barrier = gate;
    var poll = volume.PollAsync();
    var queued = volume.WriteAsync(60, volume.Epoch, phone.Token);
    phone.Cancel();
    gate.Set();
    await poll;
    await ExpectCancelled(queued);
    Equal(0, output.Writes);
}

static async Task LocalVolume()
{
    var output = new FakeOutput();
    var volume = output.Create();
    await volume.PollAsync();
    using var phone = new CancellationTokenSource();
    using var gate = new ManualResetEventSlim();
    output.Barrier = gate;
    var poll = volume.PollAsync();
    var local = volume.WriteAsync(40, volume.Epoch, default);
    var revoked = volume.WriteAsync(80, volume.Epoch, phone.Token);
    phone.Cancel();
    await ExpectCancelled(revoked);
    gate.Set();
    await poll;
    Equal("ok", await local);
    Equal(40, output.Value);
    Equal(1, output.Writes);
}

static async Task MetadataTimeout()
{
    var details = new MediaDetails();
    int version = details.Invalidate();
    details.Begin(version);
    int count = 0;
    var hung = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var result = await details.LoadAsync<string>(version, _ =>
        ++count == 1 ? hung.Task : Task.FromResult<string?>("Retried"), default);
    Equal("Retried", result);
    Equal(2, count);
    hung.SetResult("Late");
    Equal(true, details.SetText(version, result, null));
    Equal("Retried", details.Title);
}

static async Task MetadataRetry()
{
    var details = new MediaDetails { Icon = new Artwork([1]) };
    int version = details.Invalidate();
    details.Begin(version);
    string? id = details.MediaId;
    int count = 0;
    var result = await details.LoadAsync<string>(version, _ =>
    {
        Equal(id, details.MediaId);
        Equal(details.Icon, details.Image);
        return ++count switch
        {
            1 => Task.FromResult<string?>(null),
            2 => Task.FromException<string?>(new InvalidOperationException()),
            _ => Task.FromResult<string?>("Recovered title")
        };
    }, default);
    Equal(3, count);
    Equal("Recovered title", result);
    Equal(true, details.SetText(version, result, null));
    Equal(id, details.MediaId);
    Equal("Recovered title", details.Title);
}

static async Task MetadataLimit()
{
    var details = new MediaDetails();
    int version = details.Invalidate();
    details.Begin(version);
    int count = 0;
    Equal(null, await details.LoadAsync<string>(version, _ =>
    {
        count++;
        return Task.FromResult<string?>(null);
    }, default));
    Equal(3, count);
    count = 0;
    Equal(null, await details.LoadAsync<string>(version, _ =>
    {
        count++;
        details.Begin(details.Invalidate());
        return Task.FromResult<string?>("Obsolete");
    }, default));
    Equal(1, count);
    Equal(null, details.Title);
    version = details.Invalidate();
    details.Begin(version);
    using var lifetime = new CancellationTokenSource();
    var pending = details.LoadAsync<string>(version, _ => Task.FromResult<string?>(null), lifetime.Token);
    lifetime.Cancel();
    await ExpectCancelled(pending);
}

static Task IconFallback()
{
    var icon = new Artwork([1, 2, 3]);
    var cover = new Artwork([4, 5, 6]);
    var details = new MediaDetails();
    int version = details.Invalidate();
    Equal(true, details.Begin(version));
    Equal(null, details.Image);
    details.Icon = icon;
    Equal(icon, details.Image);
    Equal(true, details.SetCover(version, cover));
    Equal(cover, details.Image);
    details.Icon = new Artwork([7, 8, 9]);
    Equal(cover, details.Image);
    Equal(true, details.Begin(details.Invalidate()));
    Equal(details.Icon, details.Image);
    Equal(64, cover.Id.Length);
    Equal(cover.Id, new Artwork([4, 5, 6]).Id);
    Equal(false, cover.Id == icon.Id);
    return Task.CompletedTask;
}

static Task DelayedArtwork()
{
    var details = new MediaDetails { Icon = new Artwork([1]) };
    int first = details.Invalidate();
    details.Begin(first);
    string? initial = details.MediaId;
    details.SetText(first, "Track 1", "Artist");
    details.SetCover(first, new Artwork([2]));
    int second = details.Invalidate();
    Equal(null, details.MediaId);
    Equal(details.Icon, details.Image);
    Equal(false, details.Begin(first));
    details.Begin(second);
    Equal(false, initial == details.MediaId);
    Equal(null, details.Title);
    details.SetText(second, "Track 2", null);
    Equal(false, details.SetCover(first, new Artwork([2])));
    Equal(false, details.SetText(first, "Track 1", "Artist"));
    Equal("Track 2", details.Title);
    Equal(details.Icon, details.Image);
    return Task.CompletedTask;
}

sealed class FakeOutput
{
    public string? Device = "speakers";
    public int Value = 32, WriteAttempts, Writes;
    public ManualResetEventSlim? Barrier;
    public VolumeControl Create() => new(Read, Write);
    private VolumeReading Read()
    {
        Barrier?.Wait(TimeSpan.FromSeconds(3));
        return new(Device, Device == null ? -1 : Value);
    }

    private VolumeReading Write(string expected, int value, CancellationToken ct)
    {
        WriteAttempts++;
        if (expected == Device)
        {
            ct.ThrowIfCancellationRequested();
            Value = value;
            Writes++;
        }
        return Read();
    }
}

sealed class Scenario
{
    private readonly List<string> _log = [];
    public string Log => string.Join(' ', _log);
    public FakePlayer A { get; }
    public FakePlayer B { get; }
    public Dictionary<string, IPlayer> Players { get; }
    public MediaControl Control { get; }

    public Scenario()
    {
        A = new FakePlayer("a", "Chrome", _log, playing: true);
        B = new FakePlayer("b", "Spotify", _log);
        Players = new() { ["a"] = A, ["b"] = B, ["c"] = new FakePlayer("c", "Edge", _log) };
        Control = new MediaControl(Players);
        Control.Reconcile("b");
    }

    public Task<string> Do(string action, string target, string? media = null, int? value = null,
        string? mode = null) => Control.ExecuteAsync(action, target, media, value,
            mode ?? (action == "selectSource" ? "autoPlay" : null), default);
}

sealed class FakeLauncher : ILaunchTarget
{
    public Launcher Descriptor { get; } = new("launch:spotify", "Spotify", "");
    public string Result = "ok";
    public int Starts;
    public MediaSource Read() => new() { Id = Descriptor.Id, App = Descriptor.App, LauncherId = Descriptor.Id };
    public Task<bool> SendAsync(string action, int? value, CancellationToken ct) => throw new InvalidOperationException();
    public Task<string> PrepareAsync(CancellationToken ct) { Starts++; return Task.FromResult(Result); }
}

sealed class MusicDirectory : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("soundlink-queue-");
    public string Path => _directory.FullName;
    public string First => System.IO.Path.Combine(Path, "A - One.MP3");
    public string Second => System.IO.Path.Combine(Path, "B - Two.wav");
    public readonly List<FakeAudio> Audio = [];
    public readonly TaskCompletionSource<bool> Barrier = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int WaitOnAudio = -1;
    public MusicDirectory() { File.WriteAllText(First, "1"); File.WriteAllText(Second, "2"); }
    public LocalPlayer Player() => new(() => { }, Path, System.IO.Path.Combine(Path, "bookmark.txt"),
        () =>
        {
            var audio = new FakeAudio(Audio.Count == WaitOnAudio ? Barrier.Task : Task.FromResult(true));
            Audio.Add(audio);
            return audio;
        }, (_, _) => Task.FromResult<Artwork?>(null));
    public void Dispose() => _directory.Delete(true);
}

sealed class FakeAudio(Task<bool> loaded) : ILocalAudio
{
    public event Action? Failed;
    public event Action? Ended;
    public bool Started;
    public Task<bool> OpenAsync(string path, CancellationToken ct) => loaded;
    public long PositionMs { get; set; }
    public long DurationMs => 120_000;
    public void Play() => Started = true;
    public void Pause() { }
    public void Finish() => Ended?.Invoke();
    public void Failure() => Failed?.Invoke();
    public void Dispose() { }
}

sealed class FakePlayer(string id, string name, List<string> log, bool playing = false) : IPlayer
{
    public MediaSource State { get; set; } = new()
    {
        App = name, Id = id, MediaId = "track", CanPlay = true, CanPause = true, CanNext = true,
        CanPrevious = true, CanSeek = true, Playback = playing ? "playing" : "paused",
        DurationMs = 30000
    };

    public bool Result { get; set; } = true;
    public bool Ignore { get; set; }
    public Action? AfterSend { get; set; }
    public Task Delay { get; set; } = Task.CompletedTask;
    public int? Value { get; private set; }
    public MediaSource Read() => State;
    public async Task<bool> SendAsync(string action, int? value, CancellationToken ct)
    {
        log.Add(id + "." + action);
        Value = value;
        await Delay.WaitAsync(ct);
        if (Result && !Ignore)
        {
            if (action == "play") State = State with { Playback = "playing" };
            if (action == "pause") State = State with { Playback = "paused" };
        }
        AfterSend?.Invoke();
        return Result;
    }
}
