package com.soundlink

import android.app.Application
import android.content.Context
import android.os.Looper
import com.soundlink.transport.LinkClient
import com.soundlink.transport.PcDevice
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ManualConnectionTest {
    private val original = PcDevice("Studio", "192.168.1.10", 42818, "a".repeat(64))
    private val typed = requireNotNull(localPc("192.168.1.22:49000"))
    private val moved = original.copy(host = typed.host, port = typed.port)

    // Use the real asynchronous address resolution and ViewModel, without TLS or a Keystore.
    private class Client(ctx: Application) : LinkClient(ctx) {
        lateinit var probe: (PcDevice) -> String
        val attempts = mutableListOf<Pair<PcDevice, Boolean>>()

        override fun probeAddress(device: PcDevice) = probe(device)

        override fun connect(device: PcDevice, pairing: Boolean, alternatives: List<PcDevice>) {
            attempts.add(device to pairing)
            if (pairing) onPinRequired(device, "c".repeat(64), 15_000L)
        }
    }

    private fun setup(): Pair<RemoteViewModel, Client> {
        val app: Application = RuntimeEnvironment.getApplication()
        val body = JSONObject().put("host", original.host).put("port", original.port).put("name", original.name)
        app.getSharedPreferences("soundlink.pcs", Context.MODE_PRIVATE).edit()
            .putString("pc." + original.id, body.toString()).putString("last", original.id).commit()
        app.getSharedPreferences("soundlink.ui", Context.MODE_PRIVATE).edit().putBoolean("auto", false).commit()
        val client = Client(app).apply { probe = { original.id } }
        val vm = RemoteViewModel(app, client)
        vm.onVisible()
        return vm to client
    }

    private fun waitFor(condition: () -> Boolean) {
        repeat(300) {
            shadowOf(Looper.getMainLooper()).idle()
            if (condition()) return
            Thread.sleep(5)
        }
        assertTrue(condition())
    }

    @Test fun knownFingerprintUsesTypedRouteAndKeepsSavedNameUntilAuthentication() {
        val (vm, client) = setup()
        vm.choose(typed)
        waitFor { client.attempts.isNotEmpty() }
        assertEquals(moved to false, client.attempts.single())
        assertEquals(original, client.lastDevice)
        assertEquals(Connection.Connecting, vm.connection)
        assertEquals(0, vm.pinSeconds)
        vm.open(Panel.Devices)
        assertEquals(Connection.Offline, vm.connection)
        vm.onHidden()
    }

    @Test fun sameAddressDifferentFingerprintNeedsPin() {
        val (vm, client) = setup()
        val other = "b".repeat(64)
        client.probe = { other }
        val sameAddress = requireNotNull(localPc(original.host))
        vm.choose(sameAddress)
        waitFor { client.attempts.isNotEmpty() }
        assertEquals(sameAddress.copy(id = other) to true, client.attempts.single())
        assertEquals(15, vm.pinSeconds)
        assertEquals(original, client.lastDevice)
        vm.onHidden()
    }

    @Test fun rejectedResumeOffersExplicitPairingAtNewAddress() {
        val (vm, client) = setup()
        vm.choose(typed)
        waitFor { client.attempts.isNotEmpty() }
        client.onDisconnected("AUTH:请重新配对")
        assertEquals(1, client.attempts.size)
        assertEquals(original.id, vm.needsPairing)
        assertEquals(Panel.Pin, vm.panel)
        assertEquals(moved, vm.pinDevice)
        vm.requestPin(requireNotNull(vm.pinDevice))
        assertEquals(moved to true, client.attempts.last())
        assertEquals(15, vm.pinSeconds)
        vm.onHidden()
    }

    @Test fun networkFailureRetriesResumeWithoutForcingPin() {
        val (vm, client) = setup()
        vm.choose(typed)
        waitFor { client.attempts.isNotEmpty() }
        client.onDisconnected("UNREACHABLE:暂时离线")
        assertNull(vm.needsPairing)
        assertEquals(typed, vm.pinDevice)
        vm.requestPin(requireNotNull(vm.pinDevice))
        waitFor { client.attempts.size == 2 }
        assertEquals(moved to false, client.attempts.last())
        vm.onHidden()
    }

    @Test fun cancelledProbeCannotStartAnotherConnection() {
        val (vm, client) = setup()
        val started = CountDownLatch(1)
        val release = CountDownLatch(1)
        val finished = CountDownLatch(1)
        client.probe = {
            started.countDown()
            release.await(3, TimeUnit.SECONDS)
            finished.countDown()
            original.id
        }
        try {
            vm.choose(typed)
            assertTrue(started.await(3, TimeUnit.SECONDS))
            vm.open(Panel.Devices)
        } finally {
            release.countDown()
        }
        assertTrue(finished.await(3, TimeUnit.SECONDS))
        client.probe = { "invalid" }
        vm.choose(typed)
        waitFor { vm.connectionError != null }
        assertTrue(client.attempts.isEmpty())
        assertEquals(Connection.Offline, vm.connection)
        vm.onHidden()
    }
}
