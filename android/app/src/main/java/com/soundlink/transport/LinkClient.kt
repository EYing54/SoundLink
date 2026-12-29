package com.soundlink.transport

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import androidx.core.content.edit
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.PrivateKey
import java.security.spec.ECGenParameterSpec
import java.util.concurrent.Executors

// Public methods and callbacks run on the main thread. Keystore and network work
// runs off the UI thread. A new connection invalidates all older queued callbacks.
open class LinkClient(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences("soundlink.pcs", Context.MODE_PRIVATE)
    private val main = Handler(Looper.getMainLooper())
    @Volatile private var generation = 0L
    private var socket: LinkSocket? = null
    private var connectingId: String? = null
    // Worker thread only. Cleanup is queued before the next connection starts.
    private var candidateKey: String? = null

    var onConnected: (PcDevice) -> Unit = {}
    var onDisconnected: (String) -> Unit = {}
    var onMessage: (String) -> Unit = {}
    var onPinRequired: (PcDevice, String, Long) -> Unit = { _, _, _ -> }

    val lastDevice: PcDevice?
        get() = prefs.getString("last", null)?.let(::read)

    val pairedDevices: List<PcDevice>
        get() = prefs.all.keys.filter { it.startsWith("pc.") }
            .mapNotNull { read(it.removePrefix("pc.")) }
            .sortedByDescending { it.id == prefs.getString("last", null) }

    fun isPaired(id: String): Boolean = id.matches(fingerprint) && prefs.contains("pc.$id")

    private fun read(id: String): PcDevice? = runCatching {
        val data = JSONObject(requireNotNull(prefs.getString("pc.$id", null)))
        PcDevice(data.getString("name"), data.getString("host"), data.getInt("port"), id)
    }.getOrNull()

    private fun remember(device: PcDevice) {
        val data = JSONObject().put("name", device.name)
            .put("host", device.host).put("port", device.port)
        // Only public connection metadata is stored in preferences.
        prefs.edit {
            putString("pc." + device.id, data.toString())
            putString("last", device.id)
        }
    }

    fun forget(device: PcDevice, alternatives: List<PcDevice> = emptyList(), done: (Boolean) -> Unit) {
        val id = device.id
        if (!isPaired(id)) return done(false)
        // The last authenticated endpoint may be different from the first DNS-SD address.
        val routes = (listOfNotNull(device, read(id)) + alternatives)
            .filter { it.id == id }.distinctBy { it.host to it.port }
        if (connectingId == id) disconnect()
        prefs.edit {
            remove("pc.$id")
            if (prefs.getString("last", null) == id) remove("last")
        }
        // Suspend only this PC's work while the pinned connection is in flight.
        // Both the key and the in-flight map are owned by the identity worker.
        identity.launch {
            revoking[id] = coroutineContext.job
            var acked = false
            try {
                acked = withTimeoutOrNull(8_000L) {
                    routes.any { route ->
                        val budget = if (route == routes.last()) 6_000L else 2_000L
                        withTimeoutOrNull(budget) { requestUnpair(route) } == true
                    }
                } == true
            } finally {
                deleteKey(id)
                revoking.remove(id)
                main.post { done(acked) }
            }
        }
    }

    internal open suspend fun requestUnpair(device: PcDevice): Boolean {
        val completed = CompletableDeferred<Boolean>()
        var request: LinkSocket? = null
        return try {
            val key = getKey(device.id, false)
            val listener = LinkSocket(device, key, false, onReady = {
                if (request?.send("""{"v":1,"type":"unpair"}""") != true) completed.complete(false)
            }, onText = { text ->
                if (runCatching { JSONObject(text).optString("type") }.getOrNull() == "unpaired") completed.complete(true)
            }, onError = { completed.complete(false) })
            request = listener
            listener.start()
            completed.await()
        } catch (cancelled: kotlinx.coroutines.CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            false
        } finally {
            request?.cancel()
        }
    }

    fun disconnect() {
        generation++
        socket?.cancel()
        socket = null
        connectingId = null
        worker.execute {
            candidateKey?.let { if (!isPaired(it)) deleteKey(it) }
            candidateKey = null
        }
    }

    open fun send(json: String): Boolean = socket?.send(json) == true

    fun providePin(pin: String): Boolean = socket?.providePin(pin) == true

    internal open fun probeAddress(device: PcDevice): String = probeCertificate(device)

    // A probe supplies only a candidate fingerprint, just like discovery. The real
    // socket still pins that certificate and authenticates before remember() runs.
    internal fun resolveManual(device: PcDevice, resolved: (PcDevice) -> Unit) {
        require(device.id.isEmpty())
        disconnect()
        val ticket = generation
        // A slow IP probe must not hold up another device's keystore operations.
        identity.launch(Dispatchers.IO) {
            if (ticket != generation) return@launch
            val id = try { probeAddress(device).takeIf { it.matches(fingerprint) } }
                catch (_: Exception) { null }
            main.post {
                if (ticket != generation) return@post
                if (id == null) {
                    onDisconnected("无法验证电脑地址，请检查 IP、端口及电脑连接设置")
                    return@post
                }
                val savedName = read(id)?.takeUnless { it.name == it.host }?.name
                resolved(device.copy(id = id, name = savedName ?: device.name))
            }
        }
    }

    open fun connect(device: PcDevice, pairing: Boolean = false, alternatives: List<PcDevice> = emptyList()) {
        disconnect()
        val ticket = generation
        connectingId = device.id.takeIf { it.matches(fingerprint) }
        fun current(action: () -> Unit) {
            main.post { if (generation == ticket) action() }
        }
        fun failed(reason: String) = current {
            // Retry only before a pairing exchange starts, for the same advertised key.
            if (pairing && device.id.isNotEmpty() && alternatives.isNotEmpty() &&
                (reason.startsWith("UNREACHABLE:") || reason.startsWith("FINGERPRINT:")) &&
                alternatives.first().id == device.id) {
                connect(alternatives.first(), true, alternatives.drop(1))
            } else {
                disconnect()
                onDisconnected(reason)
            }
        }

        identity.launch {
            if (ticket != generation) return@launch
            if (!pairing && !isPaired(device.id)) {
                failed("AUTH:请先与这台电脑配对")
                return@launch
            }
            val id = device.id
            if (!id.matches(fingerprint)) {
                failed("无法验证电脑地址，请检查 IP、端口及电脑连接设置")
                return@launch
            }
            // Never let deletion of an old key race with re-pairing the same PC.
            revoking[id]?.join()
            if (ticket != generation) return@launch
            if (pairing && !isPaired(id)) candidateKey = id
            val key = try {
                getKey(id, pairing)
            } catch (_: Exception) {
                failed(if (!pairing) "AUTH:手机密钥不可用，请重新配对" else "PAIR:无法使用手机的安全密钥")
                return@launch
            }
            val link = LinkSocket(device, key, pairing, onReady = {
                current {
                    remember(device)
                    // A completed key is owned by the paired device. A later
                    // disconnect must not delete it ahead of the signed unpair.
                    worker.execute { candidateKey = null }
                    onConnected(device)
                }
            }, onText = { text -> current { onMessage(text) } }, onError = ::failed,
                onPinRequired = { millis -> current { onPinRequired(device, digest(key.public.encoded), millis) } })
            // Serialize publication with disconnect(), even for slow keystore access.
            current {
                connectingId = id
                socket = link
                worker.execute {
                    try { link.start() }
                    catch (_: Exception) { failed("UNREACHABLE:无法建立安全连接，请检查电脑地址") }
                }
            }
        }
    }

    companion object {
        private val fingerprint = Regex("[0-9a-f]{64}")
        private val worker = Executors.newSingleThreadExecutor { task ->
            Thread(task, "soundlink-identity").apply { isDaemon = true }
        }
        private val identity = CoroutineScope(SupervisorJob() + worker.asCoroutineDispatcher())
        private val revoking = mutableMapOf<String, Job>()

        private fun store() = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }

        private fun deleteKey(id: String) {
            runCatching { store().deleteEntry("soundlink.v1.$id") }
        }

        private fun getKey(id: String, pairing: Boolean): KeyPair {
            val alias = "soundlink.v1.$id"
            val ks = store()
            if (ks.containsAlias(alias)) {
                return KeyPair(ks.getCertificate(alias).publicKey, ks.getKey(alias, null) as PrivateKey)
            }
            check(pairing)
            val spec = KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_SIGN)
                .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256).build()
            return KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore").run {
                initialize(spec)
                generateKeyPair()
            }
        }
    }
}
