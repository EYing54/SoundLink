package com.soundlink

import android.os.Looper
import android.os.SystemClock
import android.view.MotionEvent
import android.view.InputDevice
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.mutableStateOf
import androidx.compose.foundation.layout.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.Alignment
import androidx.compose.material3.MaterialTheme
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
class OutputGestureTest {
    @Test fun changing_audio_output_during_a_drag_cannot_write_to_the_new_device() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val requests = mutableListOf<Pair<String, Int>>()
        val output = mutableStateOf<String?>("headphones")
        var centerY = 0f
        val state = parseState(JSONObject("""{"epoch":"e","seq":1,"sources":[],"volume":50}"""))
        activity.setContent {
            MaterialTheme {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    Column(Modifier.fillMaxWidth().onGloballyPositioned {
                        centerY = it.boundsInWindow().center.y
                    }) {
                        OutputVolume(50, output.value) { id, value ->
                            if (volumeCommand(state.copy(volumeEpoch = output.value), id, value) != null) {
                                requests.add(id to value)
                            }
                        }
                    }
                }
            }
        }
        fun waitMs(ms: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(ms))
        waitMs(620)
        val root = activity.window.decorView.rootView
        fun swipe(from: Float, to: Float, during: () -> Unit = {}) {
            val start = SystemClock.uptimeMillis()
            fun event(type: Int, x: Float) {
                val e = MotionEvent.obtain(start, SystemClock.uptimeMillis(), type,
                    root.width * x, centerY, 0)
                e.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(e)
                e.recycle()
                waitMs(24)
            }
            event(MotionEvent.ACTION_DOWN, from)
            for (i in 1..8) event(MotionEvent.ACTION_MOVE, from + (to - from) * i / 8f)
            during()
            waitMs(90)
            event(MotionEvent.ACTION_UP, to)
            waitMs(80)
        }
        swipe(.5f, .32f)
        assertEquals("root height " + root.height + ", control center " + centerY,
            listOf("headphones"), requests.map { it.first })
        swipe(.32f, .74f) { output.value = "speakers" }
        assertEquals(listOf("headphones"), requests.map { it.first })
        requests.clear()
        swipe(.5f, .72f)
        swipe(.72f, .47f)
        assertEquals(listOf("speakers", "speakers"), requests.map { it.first })
        check(requests.first().second > requests.last().second)
        output.value = null
        waitMs(200)
        swipe(.5f, .7f)
        assertEquals(2, requests.size)
        controller.pause().stop().destroy()
    }

}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class TransportGestureTest {
    @Test fun allThreeButtonsRespectPressCancelAndPendingSource() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val source = requireNotNull(parseState(JSONObject("""
            {"epoch":"e","seq":1,"selected":"x","sources":[{"id":"x","app":"Test",
            "playback":"paused","canPlay":true,"canPause":true,"canNext":true,"canPrevious":true}]}
        """)).current)
        val playing = mutableStateOf(false)
        val locked = mutableStateOf(false)
        val commands = mutableListOf<String>()
        var cx = 0f
        var cy = 0f
        activity.setContent {
            MaterialTheme {
                Box(Modifier.fillMaxSize().onGloballyPositioned {
                    val center = it.boundsInWindow().center
                    cx = center.x
                    cy = center.y
                }, contentAlignment = Alignment.Center) {
                    Transport(source.copy(playing = playing.value), { _, action -> commands.add(action) },
                        compact = false, locked = locked.value)
                }
            }
        }
        fun waitMs(ms: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(ms))
        fun press(offset: Int, cancel: Boolean = false) {
            val start = SystemClock.uptimeMillis()
            for (action in listOf(MotionEvent.ACTION_DOWN,
                if (cancel) MotionEvent.ACTION_CANCEL else MotionEvent.ACTION_UP)) {
                val e = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action, cx + offset, cy, 0)
                e.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(e)
                e.recycle()
                waitMs(135)
            }
        }
        waitMs(620)
        val positions = listOf(-94, 0, 94)
        for (x in positions) press(x, cancel = true)
        assertEquals(emptyList<String>(), commands)
        for (x in positions) press(x)
        assertEquals(listOf("previous", "play", "next"), commands)
        playing.value = true
        waitMs(320)
        press(0)
        locked.value = true
        waitMs(200)
        for (x in positions) press(x)
        assertEquals(listOf("previous", "play", "next", "pause"), commands)
        controller.pause().stop().destroy()
    }
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class DelayedEchoTest {
    @Test fun rapid_return_to_previous_source_survives_delayed_acknowledgement() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val requests = mutableListOf<String>()
        val selected = mutableStateOf("x")
        val pending = mutableStateOf<String?>(null)
        val state = parseState(JSONObject("""
            {"v":1,"type":"state","epoch":"e","seq":2,"selected":"x",
             "sources":[{"id":"x","app":"Chrome"},{"id":"y","app":"Spotify"},{"id":"z","app":"Edge"}],
             "volume":17}
        """))
        activity.setContent {
            MaterialTheme {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    SourceDial(state.sources, selected.value, pending.value) {
                        pending.value = it
                        requests.add(it)
                        // No state echo until both gestures have completed.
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
            waitMs(350)
        }
        swipe(.72f, .34f)
        assertEquals(listOf("y"), requests)
        swipe(.34f, .72f)
        selected.value = "y" // late confirmation for the previous request
        waitMs(200)
        selected.value = "x"
        pending.value = null
        waitMs(500)
        assertEquals(listOf("y", "x"), requests)
        controller.pause().stop().destroy()
    }
}
