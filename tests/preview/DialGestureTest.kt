package com.soundlink

import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Looper
import android.os.SystemClock
import android.view.MotionEvent
import android.view.InputDevice
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.mutableStateOf
import androidx.compose.foundation.layout.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.Alignment
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.unit.dp
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.lightColorScheme
import org.json.JSONObject
import org.junit.Test
import org.junit.Assert.assertEquals
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.*
import java.time.Duration

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class DialTapTest {
    @Test fun tapping_a_centered_placeholder_launches_the_only_or_selected_app_once() {
        useManualFrameClock()
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val state = parseState(JSONObject("""
            {"epoch":"e","seq":2,"selected":"app",
             "sources":[{"id":"app","launcherId":"app","app":"音乐播放器"},
                        {"id":"live","app":"浏览器","mediaId":"web"}]}
        """))
        val sources = mutableStateOf(state.sources.take(1))
        val requests = mutableListOf<String>()
        var centerY = 0f
        activity.setContent {
            MaterialTheme {
                Box(Modifier.fillMaxSize().onGloballyPositioned { centerY = it.boundsInWindow().center.y },
                    contentAlignment = Alignment.Center) {
                    SourceDial(sources.value, "app") { requests.add(it) }
                }
            }
        }
        fun waitMs(ms: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(ms))
        val root = activity.window.decorView.rootView
        fun tap(fraction: Float) {
            waitMs(450)
            val start = SystemClock.uptimeMillis()
            for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
                val e = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action,
                    root.width * fraction, centerY, 0)
                e.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(e)
                e.recycle()
                waitMs(24)
            }
        }
        tap(.5f)
        assertEquals(listOf("app"), requests)
        sources.value = state.sources
        tap(.5f)
        assertEquals(listOf("app", "app"), requests)
        tap(.14f)
        waitMs(450)
        assertEquals(listOf("app", "app", "live"), requests)
        controller.pause().stop().destroy()
    }
}

// The preview runner forks per class. Pixel assertions need a fresh Compose
// frame clock, independent of previously dispatched swipe gestures.
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class PlayingMarkerTest {
    @Test fun playing_marker_follows_playback_independently_of_selection() {
        useManualFrameClock()
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        try {
            val activity = controller.get()
            val root = activity.window.decorView.rootView
            val sources = parseState(JSONObject("""
                {"epoch":"e","seq":1,"selected":"b","sources":[
                    {"id":"a","app":"YouTube Music 桌面播放器","playback":"playing"},
                    {"id":"b","app":"I"},{"id":"c","app":"Edge"}]}
            """)).sources
            val shown = mutableStateOf(sources)
            var bounds = Rect.Zero
            // Use the player width of a 320 dp phone and isolate the theme's primary color.
            val colors = lightColorScheme(primary = Color.Red, onSurfaceVariant = Color.Black,
                surfaceContainer = Color.White, primaryContainer = Color.White)
            activity.setContent {
                MaterialTheme(colorScheme = colors) {
                    Box(Modifier.size(284.dp, 66.dp).onGloballyPositioned { bounds = it.boundsInWindow() }) {
                        SourceDial(shown.value, "b") { error("Playback changes must not select a source") }
                    }
                }
            }
            fun containsPrimary(columns: IntRange): Boolean {
                advanceFrames(25)
                val image = Bitmap.createBitmap(284, 66, Bitmap.Config.ARGB_8888)
                val canvas = Canvas(image)
                canvas.translate(-bounds.left, -bounds.top)
                root.draw(canvas)
                return columns.any { x -> (22..44).any { y ->
                    val pixel = image.getPixel(x, y)
                    android.graphics.Color.red(pixel) - android.graphics.Color.blue(pixel) > 100
                } }
            }
            // The long, unselected name is black. Only its playing indicator is red.
            assertEquals(true, containsPrimary(0..78))
            shown.value = sources.map { it.copy(playing = false) }
            assertEquals(false, containsPrimary(0..78))
            // In the single-source layout, sample left of the narrow centered glyph.
            shown.value = listOf(sources[1].copy(playing = true))
            assertEquals(true, containsPrimary(110..135))
            shown.value = listOf(sources[1])
            assertEquals(false, containsPrimary(110..135))
        } finally {
            controller.pause().stop().destroy()
        }
    }
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class DialGestureTest {
    @Test fun one_command_per_swipe_and_no_remote_feedback() {
        useManualFrameClock()
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val requests = mutableListOf<String>()
        val selected = mutableStateOf("x")
        val state = parseState(JSONObject("""
            {"v":1,"type":"state","epoch":"e","seq":2,"selected":"x",
             "sources":[{"id":"x","app":"Chrome","playback":"playing"},
                        {"id":"y","app":"Spotify"},{"id":"z","app":"Edge","playback":"playing"}],
             "volume":17}
        """))
        activity.setContent {
            MaterialTheme {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    SourceDial(state.sources, selected.value) {
                        requests.add(it)
                        selected.value = it
                    }
                }
            }
        }
        fun waitMs(ms: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(ms))
        waitMs(620)
        val root = activity.window.decorView.rootView
        fun swipe(from: Float, to: Float) {
            val start = SystemClock.uptimeMillis()
            fun event(type: Int, fraction: Float) {
                val e = MotionEvent.obtain(start, SystemClock.uptimeMillis(), type,
                    root.width * fraction, root.height * .5f, 0)
                e.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(e)
                e.recycle()
                waitMs(24)
            }
            event(MotionEvent.ACTION_DOWN, from)
            for (i in 1..14) event(MotionEvent.ACTION_MOVE, from + (to - from) * i / 14f)
            event(MotionEvent.ACTION_UP, to)
            waitMs(1200)
        }
        swipe(.72f, .34f)
        assertEquals(listOf("y"), requests)
        selected.value = "z" // Remote state update must not send a select command.
        waitMs(750)
        assertEquals(listOf("y"), requests)
        swipe(.72f, .34f)
        assertEquals(listOf("y", "x"), requests)
        swipe(.34f, .72f)
        assertEquals(listOf("y", "x", "z"), requests)
        controller.pause().stop().destroy()
    }
}
