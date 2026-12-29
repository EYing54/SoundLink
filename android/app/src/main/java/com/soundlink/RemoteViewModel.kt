package com.soundlink

import android.app.Application
import android.content.Context
import android.os.SystemClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.ImageBitmap
import androidx.core.content.edit
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.soundlink.transport.LinkClient
import com.soundlink.transport.PcDevice
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal enum class Panel { Settings, Devices, Pin }
internal enum class Connection { Offline, Searching, Pairing, Connecting, Connected }
private const val BACKGROUND_GRACE_MS = 15_000L

/** A single owner for the socket and all timed retries. The activity can be recreated freely. */
class RemoteViewModel internal constructor(application: Application, private val client: LinkClient) :
    AndroidViewModel(application) {
    constructor(application: Application) : this(application, LinkClient(application))

    private val settings = application.getSharedPreferences("soundlink.ui", Context.MODE_PRIVATE)
    private val notices = Channel<String>(Channel.CONFLATED)
    internal val messages = notices.receiveAsFlow()
    internal var options by mutableStateOf(Options(
        Palette.entries.firstOrNull { it.name == settings.getString("palette", null) } ?: Palette.System,
        Appearance.entries.firstOrNull { it.name == settings.getString("appearance", null) } ?: Appearance.System,
        settings.getBoolean("auto", true), !settings.getBoolean("autoPlay", false)
    ))
        private set
    internal var panel by mutableStateOf(if (client.lastDevice == null) Panel.Devices else null)
        private set
    internal var connection by mutableStateOf(Connection.Offline)
        private set
    internal var pc by mutableStateOf<PcDevice?>(null)
        private set
    internal var saved by mutableStateOf(client.pairedDevices)
        private set
    internal var nearby by mutableStateOf<List<PcDevice>>(emptyList())
        private set
    internal var pinDevice by mutableStateOf<PcDevice?>(null)
        private set
    internal var pinPending by mutableStateOf(false)
        private set
    internal var pinSeconds by mutableIntStateOf(0)
        private set
    internal var phoneFingerprint by mutableStateOf("")
        private set
    internal var pinned by mutableStateOf<Set<String>>(emptySet())
        private set
    internal var needsPairing by mutableStateOf<String?>(null)
        private set
    internal var searching by mutableStateOf(false)
        private set
    internal var discoveryError by mutableStateOf<String?>(null)
        private set
    internal var connectionError by mutableStateOf<String?>(null)
        private set
    internal var media by mutableStateOf<MediaState?>(null)
        private set
    private data class Selection(
        val requestId: String, val target: String, val refresh: Boolean, val confirmedSeq: Long? = null
    )
    private var selection by mutableStateOf<Selection?>(null)
    private var selectionTimer: Job? = null
    private val supersededSelections = linkedSetOf<String>()
    internal val pendingSourceId: String? get() = selection?.takeUnless { it.refresh }?.target
    internal val switchPending: Boolean get() = pendingSourceId != null
    internal val refreshingLocal: Boolean get() = selection?.refresh == true
    internal val library = LibraryBrowser(viewModelScope, {
        media.takeIf { visible && connection == Connection.Connected && selection == null }
    }, ::send)
    internal var drawerSession by mutableIntStateOf(0)
        private set
    internal var artwork by mutableStateOf<ImageBitmap?>(null)
        private set

    private var visible = false
    private var suspendedByUser = false
    private var resumeDevice: PcDevice? = null
    private var backgroundJob: Job? = null
    private var backgroundUntil = 0L
    private var round: ConnectionRound? = null
    private var attempt = 0
    private var retryJob: Job? = null
    private var timeoutJob: Job? = null
    private var scanJob: Job? = null
    private var decodeJob: Job? = null
    private var pinTimer: Job? = null
    private var snapshot: MediaState? = null
    private var requestedArt: String? = null
    private var artStarted = false
    private val discovery = Discovery(application, ::foundDevices) { message ->
        searching = false
        discoveryError = message
        advanceRound()
    }

    init {
        client.onPinRequired = { device, phone, millis ->
            if (visible && connection == Connection.Pairing && panel == Panel.Pin) {
                pinDevice = device
                pc = device
                phoneFingerprint = phone
                pinPending = false
                timeoutJob?.cancel()
                val until = SystemClock.elapsedRealtime() + millis
                pinTimer = viewModelScope.launch {
                    while (true) {
                        val left = until - SystemClock.elapsedRealtime()
                        if (left <= 0) break
                        pinSeconds = ((left + 999) / 1000).toInt()
                        delay((left - 1) % 1000 + 1)
                    }
                    loseConnection("PAIR:配对已超时，请重新请求")
                }
            }
        }
        client.onConnected = { device ->
            if (visible && (connection == Connection.Connecting || connection == Connection.Pairing)) {
                stopPinTimer()
                pc = device
                pinned = settings.getStringSet("pins.${device.id}", null)?.toSet().orEmpty()
                if (needsPairing == device.id) needsPairing = null
                round = null
                stopScan()
                saved = client.pairedDevices
                pinDevice = null
                if (panel == Panel.Pin) panel = Panel.Devices
                connectionError = null
                requestSnapshot()
            }
        }
        client.onDisconnected = { message ->
            if (connection != Connection.Offline && connection != Connection.Searching) {
                loseConnection(message)
            }
        }
        client.onMessage = ::receive
    }

    internal fun onVisible() {
        if (visible) return
        visible = true
        val reuse = backgroundJob != null && SystemClock.elapsedRealtime() < backgroundUntil
        backgroundJob?.cancel()
        backgroundJob = null
        if (panel == Panel.Devices) scan()
        if (panel == Panel.Pin || suspendedByUser) return
        val target = (resumeDevice ?: client.lastDevice).takeIf { options.autoConnect }
        resumeDevice = null
        if (reuse && connection == Connection.Connected && target != null && target.id == pc?.id &&
            client.isPaired(target.id)) {
            // Background frames were ignored. Require a full snapshot, even
            // when a paused player has not advanced its sequence number.
            requestSnapshot()
            return
        }
        if (connection == Connection.Connected) clearSession()
        if (target != null && client.isPaired(target.id)) reconnect(target, immediate = true)
    }

    internal fun onHidden() {
        if (!visible) return
        visible = false
        // The library is cleared below. A fast hello can hide the entire
        // Connecting interval from Compose, so reset the drawer explicitly.
        drawerSession++
        stopScan()
        // Only keep an authenticated, idle socket. PIN requests, unfinished
        // connections and sessions with automatic reconnect off end immediately.
        resumeDevice = pc?.takeIf {
            options.autoConnect && !suspendedByUser && connection == Connection.Connected && client.isPaired(it.id)
        }
        if (resumeDevice == null) return clearSession()
        clearSelection()
        library.close()
        backgroundUntil = SystemClock.elapsedRealtime() + BACKGROUND_GRACE_MS
        backgroundJob = viewModelScope.launch {
            delay(BACKGROUND_GRACE_MS)
            if (!visible) clearSession()
        }
    }

    private fun requestSnapshot() {
        connection = Connection.Connecting
        setTimeout(if (snapshot == null) 12_000L else 3_000L, "获取电脑播放状态超时")
        if (!client.send(packet("hello").put("queueRefs", true).toString())) {
            loseConnection("电脑无响应，请检查网络")
        }
    }

    override fun onCleared() {
        visible = false
        stopScan()
        clearSession()
        super.onCleared()
    }

    internal fun update(next: Options) {
        val old = options
        options = next
        settings.edit {
            putString("palette", next.palette.name)
            putString("appearance", next.appearance.name)
            putBoolean("auto", next.autoConnect)
            putBoolean("autoPlay", !next.selectOnly)
        }
        if (old.autoConnect && !next.autoConnect && connection != Connection.Connected) {
            retryJob?.cancel()
            if (connection == Connection.Searching || connection == Connection.Connecting) clearSession()
            if (panel != Panel.Devices) stopScan()
        }
        if (!old.autoConnect && next.autoConnect && visible && connection == Connection.Offline) {
            client.lastDevice?.let { reconnect(it, immediate = true) }
        }
    }

    internal fun open(value: Panel?) {
        if (value != Panel.Devices) forgetNotice = null
        if (panel == Panel.Pin && value != Panel.Pin) {
            pinDevice = null
            if (connection == Connection.Pairing || connection == Connection.Connecting) clearSession()
            if (connection == Connection.Offline) suspendedByUser = true
            connectionError = null
        }
        panel = value
        if (value == Panel.Devices) {
            saved = client.pairedDevices
            if (!searching) scan()
        } else if (round == null) stopScan()
    }

    internal fun scan() {
        if (!visible) return
        stopScan()
        nearby = emptyList()
        discoveryError = null
        searching = true
        discovery.start()
        scanJob = viewModelScope.launch {
            delay(18_000L)
            stopScan()
            advanceRound()
        }
    }

    private fun stopScan() {
        scanJob?.cancel()
        discovery.stop()
        searching = false
    }

    private fun foundDevices(devices: List<PcDevice>) {
        nearby = devices
        advanceRound()
    }

    internal fun choose(device: PcDevice) {
        val target = nearby.firstOrNull { it.id == device.id } ?: device
        if (connection == Connection.Connected && pc?.id == target.id) {
            open(null)
        } else if (target.id != needsPairing && target.id.isNotEmpty() && client.isPaired(target.id)) {
            // Preserve the saved endpoint as a fallback if an advertisement
            // for this ID is stale. Discovery candidates are tried first.
            reconnect(saved.firstOrNull { it.id == target.id } ?: target, immediate = true)
        } else {
            requestPin(target)
        }
    }

    internal fun requestPin(device: PcDevice) {
        if (!visible) return
        connectionError = null
        pinDevice = device
        open(Panel.Pin)
        connect(device, pairing = true)
    }

    internal fun pair(pin: String) {
        if (pin.length != 6 || pin.any { it !in '0'..'9' } || connection != Connection.Pairing ||
            pinSeconds <= 0 || pinPending) return
        pinPending = true
        if (!client.providePin(pin)) loseConnection("PAIR:未能验证 PIN，请重新请求")
    }

    private fun stopPinTimer() {
        pinTimer?.cancel()
        pinTimer = null
        pinSeconds = 0
        pinPending = false
        phoneFingerprint = ""
    }

    internal fun disconnect() {
        suspendedByUser = true
        resumeDevice = null
        connectionError = null
        clearSession()
        if (panel == Panel.Devices) scan() else stopScan()
    }

    internal fun forget(device: PcDevice) {
        forgetNotice = null
        // disconnect() may restart discovery and clear nearby. Save the verified route first.
        val target = pc?.takeIf { connection == Connection.Connected && it.id == device.id } ?: device
        val routes = nearby.filter { it.id == device.id }
        if (pc?.id == device.id || resumeDevice?.id == device.id) disconnect()
        if (needsPairing == device.id) needsPairing = null
        settings.edit { remove("pins.${device.id}") }
        client.forget(target, routes) { confirmed ->
            val feedback = if (confirmed) "两端已取消配对" else "手机已取消配对。电脑未确认，可在电脑端移除旧记录"
            if (panel == Panel.Devices) forgetNotice = feedback else notices.trySend(feedback)
        }
        saved = client.pairedDevices
        connectionError = null
    }

    internal var forgetNotice by mutableStateOf<String?>(null)
        private set

    private fun reconnect(device: PcDevice, immediate: Boolean) {
        if (!visible || !client.isPaired(device.id)) return
        if (immediate) {
            attempt = 0
            suspendedByUser = false
            beginRound(device)
            return
        }
        if (!options.autoConnect || suspendedByUser || panel == Panel.Pin) return
        pc = device
        connection = Connection.Searching
        retryJob?.cancel()
        retryJob = viewModelScope.launch {
            // Back off both address retries and rediscovery on a network with no reachable PC.
            val wait = (1000L shl attempt.coerceAtMost(5)).coerceAtMost(30_000L)
            attempt = (attempt + 1).coerceAtMost(5)
            delay(wait)
            if (visible && connection == Connection.Searching && options.autoConnect) {
                beginRound(device)
            }
        }
    }

    private fun beginRound(device: PcDevice) {
        clearSession()
        round = ConnectionRound(device)
        pc = device
        connection = Connection.Searching
        if (!searching) scan()
        advanceRound()
    }

    // A failed cached address must not terminate an in-flight DNS-SD lookup.
    // Try each address once while discovery continues, then back off.
    private fun advanceRound() {
        val current = round ?: return
        if (!visible || connection != Connection.Searching) return
        val next = current.next(nearby)
        when {
            next != null -> connect(next, auto = true)
            searching -> return
            else -> {
                clearSession()
                if (current.mismatch) connectionError = "电脑地址已经变化，未找到身份匹配的设备"
                reconnect(current.saved, immediate = false)
            }
        }
    }

    private fun connect(device: PcDevice, pairing: Boolean = false, auto: Boolean = false) {
        if (!visible) return
        clearSession(keepRound = auto)
        if (!auto) {
            stopScan()
            attempt = 0
        }
        suspendedByUser = false
        pc = device
        connectionError = null
        connection = if (pairing) Connection.Pairing else Connection.Connecting
        pinPending = pairing
        setTimeout(12_000L, "连接超时，请检查电脑是否允许手机连接")
        try {
            if (device.id.isEmpty()) {
                client.resolveManual(device) { target ->
                    connect(target, pairing = target.id == needsPairing || !client.isPaired(target.id))
                }
                return
            }
            val alternatives = if (!pairing) emptyList() else nearby.filter {
                it.id == device.id && (it.host != device.host || it.port != device.port)
            }
            client.connect(device, pairing, alternatives)
        } catch (_: Exception) {
            loseConnection("无法连接，请检查电脑地址与网络")
        }
    }

    private fun setTimeout(millis: Long, message: String) {
        timeoutJob?.cancel()
        timeoutJob = viewModelScope.launch {
            delay(millis)
            loseConnection(message)
        }
    }

    private fun clearSession(keepRound: Boolean = false) {
        backgroundJob?.cancel()
        backgroundJob = null
        stopPinTimer()
        clearSelection()
        supersededSelections.clear()
        library.close()
        if (!keepRound) round = null
        retryJob?.cancel()
        timeoutJob?.cancel()
        decodeJob?.cancel()
        connection = Connection.Offline
        pc = null
        media = null
        snapshot = null
        pinned = emptySet()
        requestedArt = null
        artStarted = false
        artwork = null
        client.disconnect()
    }

    private fun loseConnection(reason: String) {
        val old = pc
        val pairing = connection == Connection.Pairing || reason.startsWith("PAIR:")
        val authorization = reason.startsWith("AUTH:")
        val denied = authorization || pairing || reason.startsWith("PROTOCOL:")
        val message = reason.removePrefix("PAIR:").removePrefix("AUTH:").removePrefix("PROTOCOL:")
            .removePrefix("FINGERPRINT:").removePrefix("UNREACHABLE:").trim().ifEmpty { "电脑已断开" }
        val current = round
        if (!denied && current != null && visible) {
            if (reason.startsWith("FINGERPRINT:")) current.mismatch = true
            clearSession(keepRound = true)
            connectionError = message
            pc = current.saved
            connection = Connection.Searching
            advanceRound()
            return
        }
        clearSession()
        connectionError = message
        saved = client.pairedDevices
        if (old != null && (pairing || (authorization && panel == Panel.Pin))) pinDevice = old
        if (authorization && old != null) needsPairing = old.id
        if (denied) suspendedByUser = true
        if (authorization && visible && panel == null) open(Panel.Devices)
        if (!denied && old != null && visible && options.autoConnect && !suspendedByUser) {
            reconnect(old, immediate = false)
        }
        if (panel == null && attempt == 0) notices.trySend(message)
        if (panel == Panel.Devices && connection == Connection.Offline && !searching) scan()
    }

    private fun receive(text: String) {
        if (!visible || connection !in listOf(Connection.Connected, Connection.Connecting)) return
        try {
            val input = JSONObject(text)
            if (input.optInt("v") != 1) {
                loseConnection("PROTOCOL:版本不兼容，请更新两端的 SoundLink")
                return
            }
            when (input.optString("type")) {
                "state" -> {
                    val syncing = connection == Connection.Connecting
                    if (syncing && input.opt("reuseLocalQueue") == true) return
                    snapshot?.let {
                        if (input.getString("epoch") != it.epoch || input.getLong("seq") < it.seq ||
                            (!syncing && input.getLong("seq") == it.seq)) return
                    }
                    val next = parseUpdate(input, snapshot)
                    if (next == null) requestSnapshot() else acceptState(next)
                }
                "art" -> acceptArtwork(input.optString("artId"), input.opt("data") as? String)
                "library" -> library.receive(input)
                "result" -> if (!library.receive(input)) {
                    if (supersededSelections.remove(input.optString("id"))) return
                    val pending = selection
                    if (pending != null && input.optString("id") == pending.requestId) {
                        // A result can arrive before the corresponding state, or vice versa.
                        // Even an unsuccessful auto-play can have changed the selected source.
                        selection = pending.copy(confirmedSeq = input.optLong("seq", -1L))
                        finishSelection()
                    }
                    if (input.optString("status") != "ok") notices.trySend(errorText(input.optString("code")))
                }
            }
        } catch (_: Exception) {
            loseConnection("PROTOCOL:无法识别电脑端的消息，请检查版本")
        }
    }

    private fun acceptState(next: MediaState) {
        val first = snapshot == null
        val syncing = connection == Connection.Connecting
        if (first || syncing) {
            timeoutJob?.cancel()
            attempt = 0
            connection = Connection.Connected
            connectionError = null
            if (first && (panel == Panel.Devices || panel == Panel.Pin)) open(null)
        }
        snapshot = next
        media = next.withPins(pinned)
        finishSelection()
        val id = next.current?.artId
        if (id != requestedArt || (syncing && artwork == null && id != null)) {
            decodeJob?.cancel()
            artwork = null
            requestedArt = id
            artStarted = false
            if (id != null && !client.send(packet("getArt").put("artId", id).toString())) {
                loseConnection("无法获取封面，正在检查连接")
            }
        }
    }

    private fun acceptArtwork(id: String, data: String?) {
        if (data == null || requestedArt != id || artStarted) return
        artStarted = true
        decodeJob = viewModelScope.launch {
            val decoded = withContext(Dispatchers.Default) { decodeArtwork(data) }
            if (requestedArt == id && media?.current?.artId == id) artwork = decoded
        }
    }

    internal fun setPinned(id: String, enabled: Boolean) {
        val device = pc ?: return
        val raw = snapshot ?: return
        if (raw.launchers.none { it.id == id }) return
        pinned = if (enabled) pinned + id else pinned - id
        settings.edit { putStringSet("pins.${device.id}", pinned) }
        media = raw.withPins(pinned)
        if (enabled && id == "launch:local" && raw.selected == null && selection == null) {
            // Load the only available queue before the first press on Play.
            select(raw, id, selectOnly = true)
        }
    }

    internal fun playQueue(source: Source, item: QueueItem) {
        if (selection != null) return
        val state = media ?: return
        if (state.selected == source.id && state.current?.queue?.any { it.id == item.id } == true) {
            send(commandPacket(state.epoch, "playQueue", source.id, item.id))
        }
    }

    internal fun changeSource(id: String) {
        val state = media ?: return
        // Returning to the previous target is meaningful while its change is in flight.
        if (pendingSourceId == id || state.sources.none { it.id == id }) return
        select(state, id, selectOnly = options.selectOnly)
    }

    internal fun refreshLocal() {
        val state = media ?: return
        if (selection != null || state.current?.id != "launch:local") return
        select(state, "launch:local", selectOnly = true, refresh = true)
    }

    private fun select(state: MediaState, id: String, selectOnly: Boolean, refresh: Boolean = false) {
        if (!visible || connection != Connection.Connected) return
        val command = commandPacket(state.epoch, "selectSource", id, selectOnly = selectOnly)
        val pending = Selection(command.getString("id"), id, refresh)
        clearSelection()
        selection = pending
        library.close()
        selectionTimer = viewModelScope.launch {
            delay(8_000L)
            if (selection?.requestId == pending.requestId) {
                clearSelection()
                notices.trySend("音源响应超时，请检查当前音源后重试")
            }
        }
        send(command)
    }

    private fun finishSelection() {
        val seq = selection?.confirmedSeq ?: return
        if ((snapshot?.seq ?: return) >= seq) clearSelection()
    }

    private fun clearSelection() {
        // An error for an abandoned or timed-out intent must not look like rejection of the new one.
        selection?.takeIf { it.confirmedSeq == null }?.let {
            if (supersededSelections.size >= 32) supersededSelections.remove(supersededSelections.first())
            supersededSelections.add(it.requestId)
        }
        selectionTimer?.cancel()
        selectionTimer = null
        selection = null
    }

    internal fun playback(source: Source, action: String) {
        if (selection != null) return
        val state = media ?: return
        if (source.id != state.selected || source.mediaId != state.current?.mediaId) return
        if (action == "play" && source.id == source.launcherId && snapshot?.selected != source.id) {
            select(state, source.id, selectOnly = false)
            return
        }
        send(commandPacket(state.epoch, action, source.id, source.mediaId))
    }

    internal fun seek(source: Source, position: Long) {
        if (selection != null) return
        val state = media ?: return
        val current = state.current ?: return
        if (current.id != source.id || current.mediaId != source.mediaId ||
            !current.canSeek || current.duration == null) return
        send(commandPacket(state.epoch, "seek", current.id, current.mediaId,
            position.coerceIn(0, current.duration)))
    }

    internal fun volume(epoch: String, value: Int) {
        val state = media ?: return
        volumeCommand(state, epoch, value)?.let(::send)
    }

    private fun send(msg: JSONObject) {
        if (!visible || connection != Connection.Connected) return
        if (!client.send(msg.toString())) loseConnection("电脑已断开，请检查网络")
    }
}
