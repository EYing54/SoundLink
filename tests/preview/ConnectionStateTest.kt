package com.soundlink

import android.content.Context
import android.os.Looper
import androidx.compose.runtime.MutableState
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
import java.time.Duration

/** Drive the same result callbacks as a real socket with no LAN or Keystore access. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ConnectionStateTest {
    private val pc = PcDevice("Studio", "192.168.0.5", 42818, "a".repeat(64))

    private fun RemoteViewModel.field(name: String) = javaClass.getDeclaredField(name)
        .apply { isAccessible = true }

    @Suppress("UNCHECKED_CAST")
    private fun RemoteViewModel.fixture(name: String, value: Any?) {
        (field(name + "\$delegate").get(this) as MutableState<Any?>).value = value
    }

    private fun simulate(reason: String): RemoteViewModel {
        val context = RuntimeEnvironment.getApplication()
        val prefs = context.getSharedPreferences("soundlink.pcs", Context.MODE_PRIVATE)
        val saved = JSONObject().put("host", pc.host).put("name", pc.name).put("port", pc.port)
        prefs.edit().putString("pc." + pc.id, saved.toString()).putString("last", pc.id).commit()
        val client = object : LinkClient(context) {
            override fun connect(device: PcDevice, pairing: Boolean, alternatives: List<PcDevice>) {
                check(pairing)
                onPinRequired(device, "c".repeat(64), 15_000L)
            }
        }
        val vm = RemoteViewModel(context, client)
        vm.field("visible").setBoolean(vm, true)
        vm.fixture("pc", pc)
        vm.fixture("connection", Connection.Connecting)
        vm.fixture("searching", true)
        val round = ConnectionRound(pc)
        assertEquals(pc, round.next(emptyList()))
        vm.field("round").set(vm, round)
        client.onDisconnected(reason)
        return vm
    }

    @Test fun revokedApprovalProvidesANewPinPathWhileKeepingTheSavedDevice() {
        val vm = simulate("AUTH:请重新配对")
        assertEquals(Connection.Offline, vm.connection)
        assertEquals(Panel.Devices, vm.panel)
        assertEquals(pc.id, vm.needsPairing)
        val saved = vm.saved.single()
        vm.choose(saved)
        assertEquals(Panel.Pin, vm.panel)
        assertEquals(pc, vm.pinDevice)
        assertEquals(15, vm.pinSeconds)
        assertEquals("c".repeat(64), vm.phoneFingerprint)
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofSeconds(15))
        assertEquals(0, vm.pinSeconds)
        assertFalse(vm.pinPending)
        assertTrue(vm.connectionError!!.contains("超时"))
        assertEquals(Connection.Offline, vm.connection)
        vm.requestPin(saved)
        assertEquals(15, vm.pinSeconds)
        vm.open(Panel.Devices)
        assertEquals(0, vm.pinSeconds)
        assertTrue(vm.phoneFingerprint.isEmpty())
        vm.onHidden()
    }

    @Test fun newDefaultsAndOptInPersist() {
        val ctx = RuntimeEnvironment.getApplication()
        val vm = RemoteViewModel(ctx)
        assertTrue(vm.options.selectOnly)
        assertEquals(Palette.System, vm.options.palette)
        assertEquals(8, Palette.entries.count { it != Palette.System })
        vm.update(vm.options.copy(selectOnly = false))
        assertFalse(RemoteViewModel(ctx).options.selectOnly)
    }

    @Test fun staleAddressDoesNotInvalidateThePhoneKeyOrStopDiscovery() {
        for (reason in listOf("FINGERPRINT:电脑身份不符", "UNREACHABLE:暂时离线")) {
            val vm = simulate(reason)
            assertNull(vm.needsPairing)
            assertEquals(Connection.Searching, vm.connection)
            assertTrue(vm.searching)
            assertEquals(pc, vm.pc)
            vm.onHidden()
            assertFalse(vm.searching)
            assertEquals(Connection.Offline, vm.connection)
        }
    }
}
