package com.soundlink

import android.app.Application
import android.content.Context
import android.os.Looper
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.MutableState
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.lifecycle.viewModelScope
import com.soundlink.transport.LinkClient
import com.soundlink.transport.PcDevice
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.launch
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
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
        var connections = 0
        val unpairs = LinkedBlockingQueue<PcDevice>()
        var acknowledge: suspend (PcDevice) -> Boolean = { true }

        override fun connect(device: PcDevice, pairing: Boolean, alternatives: List<PcDevice>) {
            connections++
            onConnected(device)
        }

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

    @Test
    @Config(qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
    @GraphicsMode(GraphicsMode.Mode.NATIVE)
    fun resumeBeforeNextFrameClosesDrawerAndReopeningLoadsFreshQueue() {
        useManualFrameClock()
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val client = FakeClient(ctx)
        val vm = connected(client)
        vm.update(vm.options.copy(autoConnect = true))
        var bounds = Rect.Zero
        activity.setContent {
            SoundLinkTheme(vm.options) {
                Box(Modifier.fillMaxSize().onGloballyPositioned { bounds = it.boundsInWindow() }) {
                    Player(vm)
                }
            }
        }
        fun openQueue(title: String) {
            val start = SystemClock.uptimeMillis()
            val grip = bounds.bottom - 47
            fun touch(action: Int, y: Float) {
                val event = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action, bounds.center.x, y, 0)
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(event)
                event.recycle()
                advance(24)
            }
            touch(MotionEvent.ACTION_DOWN, grip)
            for (i in 1..12) touch(MotionEvent.ACTION_MOVE, grip + (bounds.top + 60 - grip) * i / 12f)
            touch(MotionEvent.ACTION_UP, bounds.top + 60)
            advanceFrames(25)
            assertTrue(activity.onBackPressedDispatcher.hasEnabledCallbacks())
            val request = client.sent.single()
            assertEquals("queue", request.getString("action"))
            val song = JSONObject().put("id", "f".repeat(32)).put("title", title).put("canPlay", true)
            client.onMessage(request.put("status", "ok").put("items", org.json.JSONArray().put(song)).toString())
            advanceFrames(7)
            assertEquals(title, vm.library.page.items.single().title)
            client.sent.clear()
        }
        try {
            advanceFrames(39)
            openQueue("Before")
            controller.pause()
            vm.onHidden()
            controller.stop()
            advance(1_500)
            controller.restart().start()
            vm.onVisible()
            controller.resume()
            // Deliver the same source and sequence before Compose can observe Connecting.
            assertEquals("hello", client.sent.single().getString("type"))
            client.sent.clear()
            client.state(1)
            advanceFrames(38)
            assertEquals(Connection.Connected, vm.connection)
            assertFalse("An empty drawer stayed open after resume", activity.onBackPressedDispatcher.hasEnabledCallbacks())
            assertTrue(client.sent.isEmpty())
            openQueue("After")
        } finally {
            vm.disconnect()
            controller.pause().stop().destroy()
        }
    }

    @Test fun quickReturnReusesConnectionAndWaitsForFullStateEvenWhenPaused() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        vm.update(vm.options.copy(autoConnect = true))
        val old = vm.media!!.current!!
        vm.onHidden()
        advance(5_000)
        vm.playback(old, "play")
        vm.changeSource("two")
        vm.library.show(old)
        assertTrue(client.sent.isEmpty())
        vm.onVisible()
        assertEquals(1, client.connections)
        assertTrue(client.sent.single().getBoolean("queueRefs"))
        assertEquals(Connection.Connecting, vm.connection)
        vm.playback(old, "play")
        assertEquals(1, client.sent.size)
        // An earlier broadcast in flight must not unlock the controls.
        client.onMessage("""{"v":1,"type":"state","epoch":"boot","seq":2,
            "reuseLocalQueue":true,"sources":[{"id":"launch:local"}]}""")
        assertEquals(Connection.Connecting, vm.connection)
        client.state(1)
        assertEquals(Connection.Connected, vm.connection)
        vm.playback(old, "play")
        assertEquals("play", client.sent.last().getString("action"))
        advance(16_000)
        assertEquals(Connection.Connected, vm.connection)
        vm.disconnect()
    }

    @Test fun backgroundDeadlineDisconnectsAndDoesNotCrossSessions() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        vm.update(vm.options.copy(autoConnect = true))
        vm.onHidden()
        advance(15_001)
        assertEquals(Connection.Offline, vm.connection)
        assertNull(vm.media)
        vm.onVisible()
        assertEquals(2, client.connections)
        client.state(1)
        vm.disconnect()
        vm.onHidden()
        vm.onVisible()
        assertEquals(2, client.connections)
        assertEquals(Connection.Offline, vm.connection)
    }

    @Test fun backgroundNetworkLossWaitsUntilVisibleToReconnect() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        vm.update(vm.options.copy(autoConnect = true))
        vm.onHidden()
        client.onDisconnected("网络中断")
        advance(5_000)
        assertNull(vm.media)
        assertEquals(Connection.Offline, vm.connection)
        assertEquals(1, client.connections)
        vm.onVisible()
        assertEquals(2, client.connections)
        client.state(2)
        advance(15_001)
        assertEquals(Connection.Connected, vm.connection)
        vm.disconnect()
    }

    @Test fun unresponsiveBackgroundSocketFallsBackToNormalReconnect() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        vm.update(vm.options.copy(autoConnect = true))
        vm.onHidden()
        vm.onVisible()
        advance(3_001)
        assertEquals(Connection.Searching, vm.connection)
        assertNull(vm.media)
        advance(1_000)
        assertEquals(2, client.connections)
        assertEquals(listOf("hello", "hello"), client.sent.map { it.getString("type") })
        client.state(1)
        assertEquals(Connection.Connected, vm.connection)
        vm.disconnect()
    }

    @Test fun explicitOptOutAndPinRequestsNeverStayConnectedInBackground() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        vm.onHidden()
        assertEquals(Connection.Offline, vm.connection)
        assertNull(vm.media)
        vm.onVisible()
        assertEquals(1, client.connections)
        val pairing = object : LinkClient(ctx) {
            override fun connect(device: PcDevice, pairing: Boolean, alternatives: List<PcDevice>) =
                onPinRequired(device, "b".repeat(64), 15_000)
        }
        val other = RemoteViewModel(ctx, pairing)
        other.onVisible()
        other.requestPin(pc)
        other.update(other.options.copy(autoConnect = true))
        assertEquals(15, other.pinSeconds)
        other.onHidden()
        assertEquals(0, other.pinSeconds)
        assertEquals(Connection.Offline, other.connection)
    }

    @Test fun missingQueueRequestsOneFreshStateAndClearsAreAuthoritative() {
        val client = FakeClient(ctx)
        val vm = connected(client)
        fun local(seq: Int, reuse: Boolean) {
            client.onMessage("""{"v":1,"type":"state","epoch":"boot","seq":$seq,
                "reuseLocalQueue":$reuse,"selected":"launch:local","sources":[{"id":"launch:local","queue":[]}]}""")
        }
        local(2, true)
        assertEquals("flac", vm.media!!.current!!.queue.single().id)
        local(3, false)
        assertTrue(vm.media!!.current!!.queue.isEmpty())
        local(4, true)
        local(5, true)
        assertEquals("hello", client.sent.single().getString("type"))
        assertEquals(Connection.Connecting, vm.connection)
        client.state(5, "launch:local")
        assertEquals(Connection.Connected, vm.connection)
        assertEquals("flac", vm.media!!.current!!.queue.single().id)
        vm.onHidden()
    }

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
