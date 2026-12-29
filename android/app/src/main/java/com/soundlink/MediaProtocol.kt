package com.soundlink

import android.graphics.BitmapFactory
import android.os.SystemClock
import android.util.Base64
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import org.json.JSONObject
import java.util.UUID

internal data class Launcher(val id: String, val app: String, val hint: String)
internal data class QueueItem(val id: String, val title: String, val artist: String?, val current: Boolean)

internal data class LibraryItem(
    val id: String, val title: String, val artist: String?,
    val current: Boolean, val canOpen: Boolean, val canPlay: Boolean
)

internal data class LibraryResult(
    val items: List<LibraryItem> = emptyList(), val more: String? = null,
    val hint: String? = null, val error: String? = null
)

internal enum class LibraryAction(val wire: String) {
    Queue("queue"), Playlists("playlists"), Open("open"), More("more"), Play("play")
}

// The Windows provider issues short-lived opaque references. Titles, provider
// URLs, file paths and account credentials are never passed back as commands.
private val libraryKey = Regex("[0-9a-fA-F]{32}")
private val sessionId = Regex("[A-Za-z0-9_-]{1,96}")

internal fun libraryPacket(
    epoch: String, target: String, action: LibraryAction, key: String? = null
): JSONObject? {
    if (!sessionId.matches(epoch) || (!sessionId.matches(target)
            && target != "launch:spotify" && target != "launch:ytmusic")) return null
    val needsKey = action != LibraryAction.Queue && action != LibraryAction.Playlists
    if (needsKey != (key != null) || key != null && !libraryKey.matches(key)) return null
    return packet("library").put("id", UUID.randomUUID().toString()).put("epoch", epoch)
        .put("target", target).put("action", action.wire).apply { if (key != null) put("key", key) }
}

internal fun libraryError(code: String, provider: String): String = when (code.uppercase()) {
    "AUTH_REQUIRED" -> "请在电脑端 SoundLink 的设置中授权 $provider，然后刷新。"
    "OFFLINE" -> "请先在电脑上打开 $provider 并确认网络连接。"
    "UNSUPPORTED" -> "$provider 当前不提供此列表或操作。"
    "DENIED" -> "访问被拒绝，请在电脑上检查 $provider 的授权。"
    "STALE_MEDIA" -> "列表已更新，请刷新后重新选择。"
    "STALE_STATE", "STALE_EPOCH", "SOURCE_GONE" -> "音源已改变，请重新选择。"
    "NO_DEVICE" -> "请在电脑的 $provider 上播放一首歌，激活播放设备。"
    "RATE_LIMIT" -> "请求过于频繁，请稍后刷新。"
    "TIMEOUT" -> "$provider 响应超时，请稍后重试。"
    "PREMIUM" -> "此操作需要 $provider Premium 会员。"
    else -> "$provider 暂时无法完成操作，请稍后重试。"
}

internal fun parseLibraryResult(data: JSONObject, provider: String): LibraryResult {
    val hint = data.optionalString("hint")?.take(320)
    if (data.optString("status") != "ok") {
        return LibraryResult(error = hint ?: libraryError(data.optString("code"), provider))
    }
    val rows = data.optJSONArray("items")
    val items = buildList {
        for (i in 0 until (rows?.length() ?: 0).coerceAtMost(1000)) {
            val row = rows?.optJSONObject(i) ?: continue
            val id = row.optionalString("id")?.takeIf { libraryKey.matches(it) }.orEmpty()
            add(LibraryItem(id, row.optionalString("title")?.take(512) ?: "未命名",
                row.optionalString("artist")?.take(256), row.optBoolean("current"),
                id.isNotEmpty() && row.optBoolean("canOpen"), id.isNotEmpty() && row.optBoolean("canPlay")))
        }
    }
    return LibraryResult(items, data.optionalString("more")?.takeIf { libraryKey.matches(it) }, hint)
}

internal data class Source(
    val id: String,
    val app: String,
    val mediaId: String?,
    val title: String?,
    val artist: String?,
    val artId: String?,
    val isIcon: Boolean,
    val playing: Boolean,
    val position: Long?,
    val duration: Long?,
    val rate: Double,
    val canPlay: Boolean,
    val canPause: Boolean,
    val canPrevious: Boolean,
    val canNext: Boolean,
    val canSeek: Boolean,
    val launcherId: String? = null,
    val queue: List<QueueItem> = emptyList()
) {
    val libraryName: String? get() = when (launcherId ?: id) {
        "launch:spotify" -> "Spotify"
        "launch:ytmusic" -> "YouTube Music"
        else -> null
    }
    val progressAvailable get() = position != null && duration != null

    fun estimatedPosition(receivedAt: Long): Long {
        val elapsed = if (playing) (SystemClock.elapsedRealtime() - receivedAt).coerceIn(0L, 4000L) else 0L
        return ((position ?: 0L) + (elapsed * rate).toLong()).coerceIn(0L, duration ?: 0L)
    }
}

internal data class MediaState(
    val epoch: String,
    val seq: Long,
    val sources: List<Source>,
    val selected: String?,
    val volume: Int,
    val volumeEpoch: String?,
    val receivedAt: Long,
    val launchers: List<Launcher> = emptyList()
) {
    val current: Source? get() = sources.firstOrNull { it.id == selected }
}

/** Pins have stable slots. Only the PC's current catalogue can create a launch target. */
internal fun MediaState.withPins(pinned: Set<String>): MediaState {
    val remaining = sources.toMutableList()
    val slots = launchers.filter { it.id in pinned }.map { launcher ->
        val matches = remaining.filter { it.launcherId == launcher.id || it.id == launcher.id }
        val source = matches.firstOrNull { it.id == selected } ?: matches.firstOrNull()
        if (source != null) {
            remaining.remove(source)
            if (source.app == launcher.app) source else source.copy(app = launcher.app)
        } else Source(
            id = launcher.id, app = launcher.app, launcherId = launcher.id, title = null,
            artist = launcher.hint, mediaId = null, artId = null, isIcon = false, playing = false,
            position = null, duration = null, rate = 1.0, canPlay = true, canPause = false,
            canPrevious = false, canNext = false, canSeek = false
        )
    }
    return copy(sources = slots + remaining, selected = selected ?: slots.firstOrNull()?.id)
}

private fun JSONObject.optionalString(key: String): String? =
    (opt(key) as? String)?.takeIf { it.isNotBlank() }

internal fun parseState(data: JSONObject, receivedAt: Long = SystemClock.elapsedRealtime()): MediaState {
    val launchers = data.optJSONArray("launchers")?.let { entries ->
        List(entries.length().coerceAtMost(64)) { index ->
            val item = entries.getJSONObject(index)
            Launcher(item.getString("id"), item.getString("app").take(96), item.optString("hint").take(240))
        }.distinctBy { it.id }
    }.orEmpty()
    val list = data.getJSONArray("sources")
    val sources = (0 until list.length()).map { index ->
        val row = list.getJSONObject(index)
        val mediaId = row.optionalString("mediaId")
        Source(
            id = row.getString("id"), app = row.optString("app", "播放器").take(96),
            mediaId = mediaId,
            title = row.optionalString("title")?.take(512),
            artist = row.optionalString("artist")?.take(256),
            artId = row.optionalString("artId"),
            isIcon = row.optBoolean("isIcon"),
            playing = row.optString("playback") == "playing",
            position = row.optLong("positionMs", -1L).takeIf { it >= 0L },
            duration = row.optLong("durationMs", -1L).takeIf { it > 0L },
            rate = row.optDouble("rate", 1.0).takeIf { it.isFinite() && it in 0.0..32.0 } ?: 1.0,
            canPlay = row.optBoolean("canPlay"), canPause = row.optBoolean("canPause"),
            canNext = row.optBoolean("canNext"), canPrevious = row.optBoolean("canPrevious"),
            canSeek = row.optBoolean("canSeek") && mediaId != null,
            launcherId = row.optionalString("launcherId"),
            queue = row.optJSONArray("queue")?.let { queue ->
                List(queue.length().coerceAtMost(1000)) { i ->
                    val item = queue.getJSONObject(i)
                    QueueItem(item.getString("id"), item.getString("title").take(512),
                        item.optionalString("artist")?.take(256), item.optBoolean("current"))
                }
            }.orEmpty()
        )
    }
    return MediaState(data.getString("epoch"), data.getLong("seq"), sources,
        data.optionalString("selected"), data.optInt("volume", -1).coerceIn(-1, 100),
        data.optionalString("volumeEpoch"), receivedAt, launchers)
}

internal fun packet(type: String): JSONObject = JSONObject().put("v", 1).put("type", type)

// Only an explicit reference may inherit a queue. A missing or empty queue on
// an ordinary state (including a legacy PC's reply) always clears the list.
internal fun parseUpdate(
    data: JSONObject, previous: MediaState?, receivedAt: Long = SystemClock.elapsedRealtime()
): MediaState? {
    val next = parseState(data, receivedAt)
    if (data.opt("reuseLocalQueue") != true) return next
    if (previous == null || previous.epoch != next.epoch || previous.seq >= next.seq) return null
    val queue = previous.sources.singleOrNull { it.id == "launch:local" }?.queue
    if (queue.isNullOrEmpty()) return null
    val local = next.sources.singleOrNull { it.id == "launch:local" } ?: return null
    return next.copy(sources = next.sources.map { if (it === local) it.copy(queue = queue) else it })
}

// Tag a gesture with the output device on which the press began. A second
// gesture may legitimately target the last value reported before the first.
internal fun volumeCommand(state: MediaState, startEpoch: String, value: Int): JSONObject? {
    if (state.volume !in 0..100 || state.volumeEpoch != startEpoch || startEpoch.isBlank()) return null
    return commandPacket(state.epoch, "setVolume", value = value.coerceIn(0, 100).toLong(),
        volumeEpoch = startEpoch)
}

internal fun commandPacket(
    epoch: String, action: String, target: String? = null,
    mediaId: String? = null, value: Long? = null, selectOnly: Boolean = true,
    volumeEpoch: String? = null
): JSONObject {
    val msg = packet("command").put("id", UUID.randomUUID().toString())
        .put("epoch", epoch).put("action", action)
    if (target != null) msg.put("target", target)
    if (value != null) msg.put("value", value)
    if (mediaId != null) msg.put("mediaId", mediaId)
    if (volumeEpoch != null) msg.put("volumeEpoch", volumeEpoch)
    if (action == "selectSource") msg.put("mode", if (selectOnly) "selectOnly" else "autoPlay")
    return msg
}

internal fun errorText(code: String): String = when (code.uppercase()) {
    "SOURCE_GONE", "NO_SOURCE" -> "这个音源已关闭，请选择其他音源"
    "STALE_MEDIA", "STALE_STATE", "STALE_EPOCH" -> "播放内容已改变，请重新操作"
    "STALE_VOLUME" -> "音频输出已切换，请重新调节音量"
    "UNSUPPORTED" -> "当前播放器不支持此操作"
    "TIMEOUT" -> "播放器响应超时，请重试"
    "VERSION_MISMATCH" -> "版本不兼容，请更新两端的 SoundLink"
    "PAUSE_FAILED" -> "无法暂停原音源，已取消切换"
    "PLAY_FAILED" -> "新音源未能开始播放，请重试"
    "LAUNCH_FAILED" -> "电脑未能启动播放器，请检查软件安装位置"
    "SESSION_PENDING" -> "请在电脑播放器中打开一首歌，等待媒体会话就绪"
    "LOCAL_EMPTY" -> "请将音频放入电脑的 音乐\\SoundLink 文件夹"
    "AMBIGUOUS_PLAYBACK" -> "多个音源正在播放，请先暂停其他应用或关闭切换后自动播放"
    "NO_DEVICE", "NO_VOLUME" -> "电脑没有可用的音频输出"
    "BUSY" -> "正在切换音源，请稍后重试"
    else -> "电脑未能完成操作，请检查播放器状态"
}

internal fun decodeArtwork(encoded: String): ImageBitmap? {
    if (encoded.isEmpty() || encoded.length > 720_000) return null
    return runCatching {
        val bytes = Base64.decode(encoded, Base64.DEFAULT)
        if (bytes.size > 512 * 1024) return null
        val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)
        if (options.outWidth !in 1..2048 || options.outHeight !in 1..2048) return null
        options.inJustDecodeBounds = false
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)?.asImageBitmap()
    }.getOrNull()
}
