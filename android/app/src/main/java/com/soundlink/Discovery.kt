@file:Suppress("DEPRECATION")

package com.soundlink

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Handler
import android.os.Looper
import com.soundlink.transport.PcDevice
import com.soundlink.transport.isLanAddress
import java.net.Inet4Address
import java.net.InetAddress
import java.util.ArrayDeque

internal fun localCandidates(addresses: List<InetAddress>): List<String> = addresses
    .filter(::isLanAddress).sortedBy { it !is Inet4Address }.mapNotNull { it.hostAddress }.distinct()

/** A round can receive new addresses for its full scan duration. A changed IP
 * is a new route, never permission to connect to a different certificate. */
internal class ConnectionRound(val saved: PcDevice) {
    private val tried = mutableSetOf<Pair<String, Int>>()
    var mismatch = false

    fun next(devices: List<PcDevice>): PcDevice? =
        (devices.asSequence() + saved).firstOrNull {
            it.id == saved.id && tried.add(it.host to it.port)
        }
}

/**
 * One bounded browse at a time. Android 8–13 only allows one concurrent resolve.
 * Keep resolution on the system service and serialize listener state on main.
 */
internal class Discovery(
    context: Context,
    private val onDevices: (List<PcDevice>) -> Unit,
    private val onError: (String) -> Unit
) {
    private val manager = context.getSystemService(NsdManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    private var active: Browse? = null

    fun start() {
        if (active != null) return
        val listener = Browse()
        active = listener
        try {
            manager.discoverServices("_soundlink._tcp.", NsdManager.PROTOCOL_DNS_SD, listener)
        } catch (_: SecurityException) {
            listener.fail("需要局域网访问权限，请在系统设置中允许后再试")
        } catch (_: Exception) {
            listener.fail("暂时无法搜索电脑，可输入电脑的 IP 地址")
        }
    }

    fun stop() {
        val previous = active ?: return
        active = null
        runCatching { manager.stopServiceDiscovery(previous) }
    }

    private inner class Browse : NsdManager.DiscoveryListener {
        private val pending = ArrayDeque<NsdServiceInfo>()
        private val seen = mutableMapOf<String, NsdServiceInfo>()
        private val found = mutableMapOf<String, List<PcDevice>>()
        private var resolving: NsdServiceInfo? = null

        private fun dispatch(block: () -> Unit) {
            main.post { if (active === this) block() }
        }

        fun fail(message: String) {
            if (active !== this) return
            stop()
            onError(message)
        }

        override fun onStartDiscoveryFailed(type: String, error: Int) =
            dispatch { fail("搜索失败，请检查局域网权限或输入 IP 地址") }

        override fun onStopDiscoveryFailed(type: String, error: Int) = Unit
        override fun onDiscoveryStarted(type: String) = Unit
        override fun onDiscoveryStopped(type: String) =
            dispatch { fail("局域网搜索已停止，请重新搜索") }

        override fun onServiceFound(info: NsdServiceInfo) = dispatch {
            if (!info.serviceType.trim('.').equals("_soundlink._tcp", ignoreCase = true)) return@dispatch
            if (info.serviceName !in seen && seen.size >= 64) return@dispatch
            pending.removeAll { it.serviceName == info.serviceName }
            seen[info.serviceName] = info
            pending.addLast(info)
            next()
        }

        override fun onServiceLost(info: NsdServiceInfo) = dispatch {
            seen.remove(info.serviceName)
            found.remove(info.serviceName)
            pending.removeAll { it.serviceName == info.serviceName }
            publish()
        }

        private fun publish() {
            onDevices(found.values.flatten().distinctBy { Triple(it.id, it.host, it.port) }.sortedBy { it.name })
        }

        private fun next() {
            if (active !== this || resolving != null) return
            val request = pending.pollFirst() ?: return
            resolving = request
            val resolver = object : NsdManager.ResolveListener {
                override fun onServiceResolved(info: NsdServiceInfo) = dispatch {
                    if (resolving !== request) return@dispatch
                    resolving = null
                    if (seen[request.serviceName] === request) {
                        found[request.serviceName] = devices(info)
                        publish()
                    }
                    next()
                }

                override fun onResolveFailed(info: NsdServiceInfo, code: Int) = dispatch {
                    if (resolving !== request) return@dispatch
                    resolving = null
                    if (code == NsdManager.FAILURE_ALREADY_ACTIVE && seen[request.serviceName] === request) {
                        pending.offerLast(request)
                        main.postDelayed({ next() }, 500)
                    } else next()
                }
            }
            try {
                manager.resolveService(request, resolver)
            } catch (_: SecurityException) {
                fail("局域网权限不可用，请在系统设置中允许访问")
            } catch (_: Exception) {
                resolving = null
                main.post { next() }
            }
        }

        private fun devices(info: NsdServiceInfo): List<PcDevice> {
            if (info.port !in 1..65535) return emptyList()
            val id = info.attributes["id"]?.decodeToString()?.lowercase() ?: return emptyList()
            if (!id.matches(Regex("[0-9a-f]{64}"))) return emptyList()
            val version = info.attributes["v"]?.decodeToString()
            if (version != null && version != "1") return emptyList()
            val addresses = if (android.os.Build.VERSION.SDK_INT >= 34) {
                info.hostAddresses
            } else listOfNotNull(info.host)
            return localCandidates(addresses).map { host ->
                PcDevice(info.serviceName.take(80), host, info.port, id)
            }
        }
    }
}

/** Manual discovery is limited to a direct local address. Never resolve arbitrary names. */
internal fun localPc(input: String): PcDevice? {
    val raw = input.trim()
    val host = raw.substringBefore(':')
    val port = if (':' in raw) raw.substringAfter(':').toIntOrNull() ?: return null else 42818
    val parts = host.split('.').map {
        if (it.length !in 1..3 || it.any { ch -> ch !in '0'..'9' }) return null
        it.toInt()
    }
    if (parts.size != 4 || parts.any { it !in 0..255 } || port !in 1..65535) return null
    val (a, b) = parts
    if (!(a == 10 || a == 172 && b in 16..31 || a == 192 && b == 168 ||
            a == 169 && b == 254 || a == 100 && b in 64..127)) return null
    val ip = parts.joinToString(".")
    return PcDevice(ip, ip, port, "")
}
