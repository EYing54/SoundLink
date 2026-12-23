package com.soundlink

import android.app.Application
import android.content.Context
import android.os.Looper
import androidx.compose.runtime.MutableState
import androidx.lifecycle.viewModelScope
import com.soundlink.transport.LinkClient
import com.soundlink.transport.PcDevice
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.launch
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import java.time.Duration
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

/** No sockets, media providers, account data or real keys are used in these tests. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class RemoteLifecycleTest {
    private val pc = PcDevice("Desk", "192.168.1.21", 42818, "a".repeat(64))
    private val ctx: Application get() = RuntimeEnvironment.getApplication()

    private class FakeClient(ctx: Application) : LinkClient(ctx) {
        val sent = mutableListOf<JSONObject>()
        val unpairs = LinkedBlockingQueue<PcDevice>()
        var acknowledge: suspend (PcDevice) -> Boolean = { true }

        override fun connect(device: PcDevice, pairing: Boolean, alternatives: List<PcDevice>) =
            onConnected(device)

        override fun send(json: String): Boolean {
            sent.add(JSONObject(json))
            return true
        }

        override suspend fun requestUnpair(device: PcDevice): Boolean {
            unpairs.add(device)
            return acknowledge(device)
        }

        fun state(seq: Int, selected: String = "one", track: String = "first") {
            onMessage("""
                {"v":1,"type":"state","epoch":"boot","seq":$seq,"selected":"$selected","sources":[
                  {"id":"one","app":"Spotify","launcherId":"launch:spotify","mediaId":"$track",
                   "canSeek":true,"durationMs":10000,"queue":[{"id":"song","title":"Example"}]},
                  {"id":"two","app":"Browser","mediaId":"web"},
                  {"id":"launch:local","app":"Local","launcherId":"launch:local",
                   "mediaId":"localSong","playback":"playing","queue":[{"id":"flac","title":"Local"}]}
                ]}
            """.trimIndent())
        }

        fun result(cmd: JSONObject, seq: Int, success: Boolean = true) {
            onMessage(packet("result").put("id", cmd.getString("id")).put("seq", seq)
                .put("status", if (success) "ok" else "error").put("code", if (success) "OK" else "SOURCE_GONE")
                .toString())
        }
    }

    private fun save(device: PcDevice) {
        val body = JSONObject().put("host", device.host).put("name", device.name).put("port", device.port)
        ctx.getSharedPreferences("soundlink.pcs", Context.MODE_PRIVATE).edit()
            .putString("pc." + device.id, body.toString()).putString("last", device.id).commit()
    }

    private fun connected(client: FakeClient): RemoteViewModel {
        save(pc)
        ctx.getSharedPreferences("soundlink.ui", Context.MODE_PRIVATE).edit().putBoolean("auto", false).commit()
        val vm = RemoteViewModel(ctx, client)
        vm.onVisible()
        vm.requestPin(pc)
        client.state(1)
        assertEquals(Connection.Connected, vm.connection)
        client.sent.clear()
        return vm
    }

    private fun advance(ms: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(ms))

    @Test fun pendingSwitchBlocksOldTransportAndTicketsUntilBothReplyAndStateArrive() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        val old = vm.media!!.current!!
        vm.library.show(old)
        client.sent.clear()
        vm.changeSource("two")
        assertTrue(vm.switchPending)
        assertEquals("two", vm.pendingSourceId)
        assertFalse(vm.library.belongsTo(old))
        val cmd = client.sent.single()
        vm.playback(old, "pause")
        vm.playQueue(old, old.queue.single())
        vm.seek(old, 400)
        vm.library.show(old)
        assertEquals(1, client.sent.size)
        client.result(cmd, 3)
        client.state(2)
        assertTrue(vm.switchPending)
        client.state(3, "two")
        assertFalse(vm.switchPending)
        vm.playback(old, "play")
        assertEquals(1, client.sent.size)
        vm.playback(vm.media!!.current!!, "play")
        assertEquals("two", client.sent.last().getString("target"))
        vm.onHidden()
    }

    @Test fun onlyLatestSwitchCanUnlockEvenOnReturnToOriginalTarget() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        val warnings = mutableListOf<String>()
        val observer = vm.viewModelScope.launch { vm.messages.collect { warnings.add(it) } }
        vm.changeSource("two")
        vm.changeSource("two")
        vm.changeSource("one")
        assertEquals(2, client.sent.size)
        val (first, second) = client.sent
        client.state(2, "two")
        client.result(first, 2, success = false)
        client.state(3, "one")
        assertEquals("one", vm.pendingSourceId)
        client.result(second, 3)
        advance(1)
        assertTrue(warnings.isEmpty())
        assertNull(vm.pendingSourceId)
        vm.changeSource("two")
        client.result(client.sent.last(), 3, success = false)
        advance(1)
        assertEquals(errorText("SOURCE_GONE"), warnings.single())
        assertFalse(vm.switchPending)
        vm.changeSource("two")
        advance(8_000)
        assertFalse(vm.switchPending)
        vm.changeSource("two")
        vm.onHidden()
        assertFalse(vm.switchPending)
        observer.cancel()
    }

    @Test fun localRescanNeverRequestsAutoplayOrClosesTheDrawerAsASwitch() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        vm.update(vm.options.copy(selectOnly = false))
        vm.refreshLocal()
        assertTrue(client.sent.isEmpty())
        client.state(2, "launch:local")
        vm.refreshLocal()
        vm.refreshLocal()
        assertTrue(vm.refreshingLocal)
        assertFalse(vm.switchPending)
        val cmd = client.sent.single()
        assertEquals("selectSource", cmd.getString("action"))
        assertEquals("launch:local", cmd.getString("target"))
        assertEquals("selectOnly", cmd.getString("mode"))
        client.result(cmd, 2)
        assertFalse(vm.refreshingLocal)
        vm.onHidden()
    }

    @Test fun queueFollowsOnlyRealTrackChangesAndRejectsOldTickets() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        val library = vm.library
        fun change(seq: Int, track: String) {
            client.state(seq, track = track)
            library.mediaChanged(vm.media!!.current!!)
        }
        library.show(vm.media!!.current!!)
        val firstRead = client.sent.single()
        change(2, "first")
        advance(700)
        assertEquals(1, client.sent.size)
        change(3, "second")
        advance(450)
        change(4, "third")
        assertFalse(library.receive(firstRead.put("status", "ok")))
        advance(500)
        assertEquals(1, client.sent.size)
        advance(200)
        assertEquals(2, client.sent.size)
        val item = JSONObject().put("id", "f".repeat(32)).put("title", "Song").put("canPlay", true)
        assertTrue(library.receive(client.sent.last().put("status", "ok")
            .put("items", org.json.JSONArray().put(item))))
        library.play(library.page.items.single())
        change(5, "fourth")
        assertTrue(library.receive(client.sent.last().put("status", "ok")))
        change(6, "fifth")
        advance(1500)
        assertEquals(listOf("queue", "queue", "play", "queue"), client.sent.map { it.getString("action") })
        change(7, "sixth")
        library.switch(LibraryView.Playlists)
        change(8, "seventh")
        advance(800)
        assertEquals(5, client.sent.size)
        assertEquals("playlists", client.sent.last().getString("action"))
        library.switch(LibraryView.Queue)
        change(9, "eighth")
        library.close()
        advance(800)
        assertEquals(6, client.sent.size)
        vm.onHidden()
    }

    @Test fun unpairUsesAuthenticatedRouteAndOnlyDistinctMatchingAlternatives() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        val route = pc.copy(host = "192.168.1.22")
        val wrong = route.copy(id = "b".repeat(64))
        val second = route.copy(port = 5555)
        val nearby = vm.javaClass.getDeclaredField("nearby\$delegate").apply { isAccessible = true }
        @Suppress("UNCHECKED_CAST")
        (nearby.get(vm) as MutableState<List<PcDevice>>).value = listOf(wrong, route, pc, route, second)
        client.acknowledge = { it == second }
        vm.forget(route)
        assertFalse(client.isPaired(pc.id))
        assertEquals(pc, client.unpairs.poll(2, TimeUnit.SECONDS))
        assertEquals(route, client.unpairs.poll(2, TimeUnit.SECONDS))
        assertEquals(second, client.unpairs.poll(2, TimeUnit.SECONDS))
        vm.onHidden()
    }

    @Test fun offlineUnpairsDoNotBlockTheIdentityWorkerForOtherDevices() {
        val client = FakeClient(ctx)
        val gate = CompletableDeferred<Boolean>()
        val devices = "abcd".map { pc.copy(id = it.toString().repeat(64)) }
        client.acknowledge = { if (it == devices.last()) true else gate.await() }
        try {
            devices.forEach { save(it); client.forget(it) {} }
            for (device in devices) assertEquals(device, client.unpairs.poll(2, TimeUnit.SECONDS))
            assertTrue(client.pairedDevices.isEmpty())
        } finally {
            gate.complete(false)
        }
    }
}
