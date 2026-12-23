package com.soundlink.transport

import okhttp3.Dns
import okhttp3.HttpUrl
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import org.json.JSONObject
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.Socket
import java.security.KeyPair
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLException
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

data class PcDevice(val name: String, val host: String, val port: Int, val id: String)

// NSD records are supplied by anyone on the LAN. Never follow one to an
// arbitrary internet address or perform a DNS lookup on their behalf.
internal fun isLanAddress(ip: InetAddress): Boolean {
    if (ip.isAnyLocalAddress || ip.isMulticastAddress || ip.isLoopbackAddress) return false
    val bytes = ip.address
    val uniqueLocal = bytes.size == 16 && (bytes[0].toInt() and 0xfe) == 0xfc
    val carrierNat = bytes.size == 4 && bytes[0].toInt() == 100 && bytes[1].toInt() in 64..127
    return ip.isSiteLocalAddress || ip.isLinkLocalAddress || uniqueLocal || carrierNat
}

private fun PcDevice.localAddress(): InetAddress {
    require(port in 1..65535)
    require(host.matches(Regex("[0-9]{1,3}(\\.[0-9]{1,3}){3}")) ||
        (':' in host && host.matches(Regex("[a-fA-F0-9:.]+(%[a-zA-Z0-9_.-]+)?"))))
    val ip = InetAddress.getByName(host)
    // The isolated JVM transport tests use loopback. Discovery excludes it.
    require(isLanAddress(ip) || ip.isLoopbackAddress)
    return ip
}

private class PcTrust(private val expected: String?) : X509TrustManager {
    var observed: String? = null
        private set

    override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {
        val leaf = chain.firstOrNull() ?: throw CertificateException()
        leaf.checkValidity()
        observed = digest(leaf.encoded)
        // A manual probe has no pin. It must always abort the handshake.
        if (expected == null || observed != expected) throw CertificateException("Unrecognized PC")
    }

    override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) {
        throw CertificateException()
    }

    override fun getAcceptedIssuers() = emptyArray<X509Certificate>()

    fun factory() = SSLContext.getInstance("TLS").apply {
        init(null, arrayOf(this@PcTrust), null)
    }.socketFactory
}

// Only for first pairing by IP. The result, like DNS-SD, is an untrusted candidate
// until BOTH PAKE confirmations have bound this certificate and the phone key.
internal fun probeCertificate(device: PcDevice): String {
    val trust = PcTrust(null)
    Socket(Proxy.NO_PROXY).use { raw ->
        raw.connect(InetSocketAddress(device.localAddress(), device.port), 5_000)
        raw.soTimeout = 5_000
        try {
            (trust.factory().createSocket(raw, device.host, device.port, true) as SSLSocket)
                .use { it.startHandshake() }
        } catch (e: SSLException) {
            return trust.observed ?: throw e
        }
    }
    throw CertificateException("Probe did not reject certificate")
}

internal class LinkSocket(
    private val device: PcDevice,
    keys: KeyPair,
    private val pairing: Boolean,
    private val onReady: () -> Unit,
    private val onText: (String) -> Unit,
    private val onError: (String) -> Unit,
    private val onPinRequired: (Long) -> Unit = {}
) : WebSocketListener() {
    private val closed = AtomicBoolean()
    @Volatile private var handshake: Handshake? = Handshake(device.id, keys, pairing)
    @Volatile private var prompted = false
    @Volatile private var socket: WebSocket? = null
    @Volatile private var ready = false
    @Volatile private var opened = false
    @Volatile private var timeout: ScheduledFuture<*>? = null

    fun start() {
        if (closed.get()) return
        require(device.id.matches(Regex("[0-9a-f]{64}")))
        val trust = PcTrust(device.id)
        val address = device.localAddress()
        val http = client.newBuilder()
            .sslSocketFactory(trust.factory(), trust)
            // Keep the interface scope on link-local IPv6 addresses. URL parsers
            // cannot carry the scope, so resolve our single logical host directly.
            .dns(object : Dns {
                override fun lookup(hostname: String): List<InetAddress> {
                    require(hostname == "soundlink.local")
                    return listOf(address)
                }
            })
            // The IP can change via DHCP. The exact leaf certificate identifies the PC.
            .hostnameVerifier { _, session -> digest(session.peerCertificates.first().encoded) == device.id }
            .build()
        val url = HttpUrl.Builder().scheme("https").host("soundlink.local")
            .port(device.port).addPathSegments("link/v1").build()
        timeout = timer.schedule({ fail("连接超时，请检查电脑和网络") }, 25, TimeUnit.SECONDS)
        val ws = http.newWebSocket(Request.Builder().url(url).build(), this)
        socket = ws
        if (closed.get()) ws.cancel()
    }

    fun send(text: String): Boolean = ready && !closed.get() && socket?.send(text) == true

    fun providePin(pin: String): Boolean {
        if (!prompted || closed.get()) return false
        val reply = runCatching { handshake?.providePin(pin) }.getOrNull() ?: return false
        return socket?.send(reply) == true
    }

    override fun onOpen(webSocket: WebSocket, response: Response) {
        opened = true
    }

    fun cancel() {
        if (closed.compareAndSet(false, true)) {
            timeout?.cancel(false)
            socket?.cancel()
        }
    }

    private fun fail(reason: String) {
        if (closed.compareAndSet(false, true)) {
            timeout?.cancel(false)
            socket?.cancel()
            onError(reason)
        }
    }

    private fun refused() = when {
        !pairing -> "AUTH:电脑身份或授权已变更，请重新配对"
        prompted -> "PAIR:PIN 不匹配、已取消或已过期，请重新请求"
        else -> "PAIR:电脑正忙或请求过于频繁，请稍后重试并确认两端都已升级"
    }

    override fun onMessage(webSocket: WebSocket, text: String) {
        if (closed.get()) return
        val exchange = handshake
        if (exchange == null) {
            if (text.length > 3 * 1024 * 1024) fail("收到的数据过大") else onText(text)
            return
        }
        try {
            require(text.length <= 16 * 1024)
            val message = JSONObject(text)
            val reply = exchange.accept(message)
            if (message.getString("wire") == "pinRequired") {
                val millis = message.getLong("expiresInMs")
                socket = webSocket
                prompted = true
                timeout?.cancel(false)
                timeout = timer.schedule({ fail("PAIR:配对已超时，请重新请求") }, millis, TimeUnit.MILLISECONDS)
                onPinRequired(millis)
                return
            }
            if (reply != null) {
                if (!webSocket.send(reply)) fail("连接已断开")
                return
            }
            timeout?.cancel(false)
            handshake = null
            socket = webSocket
            ready = true
            if (!closed.get()) onReady()
        } catch (_: Exception) {
            fail(refused())
        }
    }

    override fun onMessage(webSocket: WebSocket, bytes: ByteString) = fail("不支持的数据格式")

    override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
        webSocket.close(1000, null)
        fail(if (!ready && code == 1008) refused() else "电脑已断开连接")
    }

    override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
        val certificateError = generateSequence(t) { it.cause }.take(8)
            .any { it is CertificateException || it is javax.net.ssl.SSLPeerUnverifiedException }
        fail(when {
            certificateError -> "FINGERPRINT:此地址的电脑身份不符，已拒绝连接"
            !opened -> "UNREACHABLE:无法连接电脑，请检查局域网和电脑连接设置"
            pairing && !ready -> refused()
            else -> "电脑连接已中断，请检查局域网"
        })
    }

    companion object {
        private val timer = Executors.newSingleThreadScheduledExecutor { task ->
            Thread(task, "soundlink-timeout").apply { isDaemon = true }
        }
        private val client by lazy {
            OkHttpClient.Builder().proxy(Proxy.NO_PROXY)
                .followRedirects(false).followSslRedirects(false)
                .retryOnConnectionFailure(false)
                .connectTimeout(5, TimeUnit.SECONDS)
                .pingInterval(15, TimeUnit.SECONDS).build()
        }
    }
}
