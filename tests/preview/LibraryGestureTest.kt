package com.soundlink

import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Looper
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.*
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.*
import java.io.File
import java.time.Duration

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class LibraryGestureTest : LibraryFixture() {
    @Test fun onlyAnOpenDrawerRequestsTheSelectedLibraryAndUsesOpaqueTickets() = exercise(false)
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w320dp-h600dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class CompactLibraryTest : LibraryFixture() {
    @Test fun compactDrawerKeepsSongAndPlaylistActionsAccessible() = exercise(true)
}

abstract class LibraryFixture {
    protected fun exercise(compact: Boolean) {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val root = activity.window.decorView.rootView
        val scope = MainScope()
        val media = mutableStateOf(parseState(JSONObject("""
            {"epoch":"e","seq":2,"selected":"one","sources":[
             {"id":"one","app":"Spotify","launcherId":"launch:spotify"},
             {"id":"two","app":"YouTube Music","launcherId":"launch:ytmusic"},
             {"id":"web","app":"浏览器"}]}
        """)))
        val requests = mutableListOf<JSONObject>()
        val song = "1".repeat(32)
        val folder = "2".repeat(32)
        val next = "3".repeat(32)
        val tracks = """[{"id":"$song","title":"夜航","artist":"南岸乐队","current":true,"canPlay":true},
            {"id":"$next","title":"晨岛","artist":"林荫","canPlay":true}]"""
        // Reply synchronously so Android's simulated input loop cannot advance the
        // request timeout before we inject the fixture. Timing is checked separately.
        lateinit var library: LibraryBrowser
        library = LibraryBrowser(scope, { media.value }) { request ->
            requests.add(request)
            val response = JSONObject(request.toString()).put("status", "ok").put("code", "OK")
            val rows = when (request.getString("action")) {
                "playlists" -> {
                    response.put("more", next)
                    """[{"id":"$folder","title":"通勤收藏","artist":"示例账号","canOpen":true,"canPlay":true}]"""
                }
                "more" -> """[{"id":"$next","title":"夜晚散步","canPlay":true}]"""
                "play" -> "[]"
                else -> tracks
            }
            if (request.getString("target") == "two") {
                response.put("status","error").put("code","AUTH_REQUIRED").put("items", JSONArray())
            } else response.put("items", JSONArray(rows))
            if (request.getString("target") == "one" && request.getString("action") == "queue") {
                response.put("hint", "示例队列。点播将保留所选曲目之后的可播歌曲。")
            }
            assertTrue(library.receive(response))
        }
        var bounds = Rect.Zero
        activity.setContent {
            MaterialTheme {
                BoxWithConstraints(Modifier.fillMaxSize().onGloballyPositioned { bounds = it.boundsInWindow() }) {
                    val width = if (compact) drawerWidth(173.dp, maxWidth) else 280.dp
                    if (compact) check(width >= 280.dp && width < maxWidth)
                    PlaylistDrawer(true, width, maxHeight, media.value.current, { _, _ -> error("local command") }, library) {
                        Box(Modifier.fillMaxSize())
                    }
                }
            }
        }

        fun waitMs(ms: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(ms))
        waitMs(620)
        val top = bounds.bottom - bounds.height * .57f
        val center = bounds.center.x
        val first = top + 120
        val controls = top + 68
        fun gesture(y: Float, x: Float = center, to: Float = y) {
            val start = SystemClock.uptimeMillis()
            fun event(action: Int, pos: Float) {
                val e = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action, x, pos, 0)
                e.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(e)
                e.recycle()
                waitMs(24)
            }
            event(MotionEvent.ACTION_DOWN, y)
            if (to != y) for (i in 1..12) event(MotionEvent.ACTION_MOVE, y + (to - y) * i / 12f)
            event(MotionEvent.ACTION_UP, to)
            waitMs(350)
        }
        fun capture(name: String) {
            val bitmap = Bitmap.createBitmap(310, (bounds.bottom - top + 16).toInt(), Bitmap.Config.ARGB_8888)
            val canvas = Canvas(bitmap)
            canvas.translate(155f - center, 12f - top)
            root.draw(canvas)
            val prefix = if (compact) "library-compact" else "library"
            File(requireNotNull(System.getProperty("preview.out")), "$prefix-$name.png").outputStream().use {
                check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it))
            }
        }
        assertTrue(requests.isEmpty())
        gesture(bounds.center.y, to = bounds.top + 60)
        assertTrue(requests.isEmpty())
        gesture(bounds.bottom - 47, to = bounds.top + 60)
        assertEquals("queue", requests.single().getString("action"))
        capture("queue")
        media.value = media.value.copy(seq = 3)
        waitMs(250)
        assertEquals(1, requests.size)
        gesture(controls, center + 40)
        assertEquals("playlists", requests.last().getString("action"))
        capture("playlists")
        gesture(first + 57)
        assertEquals("more", requests.last().getString("action"))
        assertEquals(next, requests.last().getString("key"))
        assertEquals(2, library.page.items.size)
        gesture(first)
        assertEquals("open", requests.last().getString("action"))
        assertEquals(folder, requests.last().getString("key"))
        capture("tracks")
        gesture(controls, center - 116)
        assertEquals(LibraryView.Playlists, library.page.view)
        gesture(first, center + 104)
        waitMs(800)
        assertEquals(folder, requests.single { it.getString("action") == "play" }.getString("key"))
        assertEquals("queue", requests.last().getString("action"))
        gesture(controls, center + 40)
        gesture(first)
        gesture(first)
        assertEquals(listOf(folder, song), requests.filter { it.getString("action") == "play" }.map { it.getString("key") })
        waitMs(800)
        assertEquals("queue", requests.last().getString("action"))
        val stale = requests.last()
        media.value = media.value.copy(selected = "two")
        waitMs(400)
        assertEquals("two", requests.last().getString("target"))
        assertFalse(library.receive(stale.put("status","ok")))
        assertTrue(library.page.error!!.contains("授权"))
        capture("auth")
        val before = requests.size
        gesture(controls, center + 116)
        assertEquals(before + 1, requests.size)
        gesture(top + 12, to = bounds.bottom - 25)
        assertNull(library.page.error)
        val count = requests.size
        media.value = media.value.copy(selected = "web")
        waitMs(400)
        gesture(bounds.bottom - 47, to = bounds.top + 60)
        assertEquals(count, requests.size)
        controller.pause().stop().destroy()
        scope.cancel()
    }
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class LibraryTimeoutTest {
    @Test fun droppedResponsesTimeoutAndLateResponsesDoNotReopenTheDrawer() {
        val scope = MainScope()
        val state = parseState(JSONObject("""
            {"epoch":"boot","seq":2,"selected":"one",
             "sources":[{"id":"one","app":"Spotify","launcherId":"launch:spotify"}]}
        """))
        val requests = mutableListOf<JSONObject>()
        val library = LibraryBrowser(scope, { state }) { requests.add(it) }
        val clock = shadowOf(Looper.getMainLooper())
        library.show(requireNotNull(state.current))
        clock.idleFor(Duration.ofMillis(11_999))
        assertNotNull(library.page.loading)
        clock.idleFor(Duration.ofMillis(1))
        assertNull(library.page.loading)
        assertTrue(library.page.error!!.contains("超时"))
        library.refresh()
        assertFalse(library.receive(requests.first().put("status","ok")))
        library.close()
        assertFalse(library.receive(requests.last().put("status","ok")))
        scope.cancel()
    }
}
