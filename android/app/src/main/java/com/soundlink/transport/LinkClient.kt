package com.soundlink.transport

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import androidx.core.content.edit
import org.json.JSONObject
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.PrivateKey
import java.security.spec.ECGenParameterSpec
import java.util.concurrent.Executors
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit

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

    fun forget(device: PcDevice, done: (Boolean) -> Unit) {
        val id = device.id
        if (!isPaired(id)) return done(false)
        if (connectingId == id) disconnect()
        prefs.edit {
            remove("pc.$id")
            if (prefs.getString("last", null) == id) remove("last")
        }
        // Use an independent, pinned connection so forgetting a different PC
        // does not interrupt playback. Never keep a key to retry offline.
        worker.execute {
            val completed = CompletableFuture<Boolean>()
            var request: LinkSocket? = null
            val acked = try {
                val key = getKey(id, false)
                val listener = LinkSocket(device, key, false, onReady = {
                    if (request?.send("""{"v":1,"type":"unpair"}""") != true) completed.complete(false)
                }, onText = { text ->
                    if (runCatching { JSONObject(text).optString("type") }.getOrNull() == "unpaired") completed.complete(true)
                }, onError = { completed.complete(false) })
                request = listener
                listener.start()
                // Serialize key deletion ahead of any new pairing for this PC.
                // Only the worker waits, never the Android main thread.
                completed.get(6, TimeUnit.SECONDS)
            } catch (_: Exception) {
                false
            } finally {
                request?.cancel()
                deleteKey(id)
            }
            main.post { done(acked) }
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

    fun send(json: String): Boolean = socket?.send(json) == true

    fun providePin(pin: String): Boolean = socket?.providePin(pin) == true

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

        worker.execute {
            if (ticket != generation) return@execute
            if (!pairing && !isPaired(device.id)) {
                failed("AUTH:请先与这台电脑配对")
                return@execute
            }
            val id = try {
                device.id.ifEmpty { probeCertificate(device) }.also { require(it.matches(fingerprint)) }
            } catch (_: Exception) {
                failed("无法验证电脑地址，请检查 IP、端口及电脑连接设置")
                return@execute
            }
            if (ticket != generation) return@execute
            val target = device.copy(id = id)
            if (pairing && !isPaired(id)) candidateKey = id
            val key = try {
                getKey(id, pairing)
            } catch (_: Exception) {
                failed(if (!pairing) "AUTH:手机密钥不可用，请重新配对" else "PAIR:无法使用手机的安全密钥")
                return@execute
            }
            val link = LinkSocket(target, key, pairing, onReady = {
                current {
                    remember(target)
                    // A completed key is owned by the paired device. A later
                    // disconnect must not delete it ahead of the signed unpair.
                    worker.execute { candidateKey = null }
                    onConnected(target)
                }
            }, onText = { text -> current { onMessage(text) } }, onError = ::failed,
                onPinRequired = { millis -> current { onPinRequired(target, digest(key.public.encoded), millis) } })
            // Serialize publication with disconnect(), even for a slow manual probe.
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
