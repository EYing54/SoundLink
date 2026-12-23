package com.soundlink

import android.os.Looper
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.unit.dp
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.time.Duration

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class DrawerGestureTest {
    @Test fun only_an_upward_drag_on_the_grip_opens_the_queue() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        var bounds = Rect.Zero
        val requests = mutableListOf<String>()
        val source = checkNotNull(parseState(JSONObject("""
            {"epoch":"e","seq":2,"selected":"x","sources":[{"id":"x","app":"音乐播放器",
            "queue":[{"id":"q1","title":"曲目一","current":true},{"id":"q2","title":"曲目二"}]}]}
        """)).current)
        activity.setContent {
            MaterialTheme {
                BoxWithConstraints(Modifier.fillMaxSize().onGloballyPositioned { bounds = it.boundsInWindow() }) {
                    PlaylistDrawer(true, 270.dp, maxHeight, source, { _, track -> requests.add(track.id) }) {
                        Box(Modifier.fillMaxSize())
                    }
                }
            }
        }
        fun waitMs(ms: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(ms))
        waitMs(620)
        fun gesture(from: Float, to: Float = from, x: Float = bounds.center.x) {
            val start = SystemClock.uptimeMillis()
            fun event(action: Int, y: Float) {
                val e = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action, x, y, 0)
                e.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(e)
                e.recycle()
                waitMs(24)
            }
            event(MotionEvent.ACTION_DOWN, from)
            if (from != to) for (i in 1..12) event(MotionEvent.ACTION_MOVE, from + (to - from) * i / 12f)
            event(MotionEvent.ACTION_UP, to)
            waitMs(450)
        }
        val top = bounds.bottom - bounds.height * .57f
        val secondTrack = top + 48 + 53 + 25
        val grip = bounds.bottom - 47
        gesture(bounds.center.y, bounds.top + 90)
        gesture(secondTrack)
        gesture(grip)
        gesture(secondTrack)
        gesture(grip, bounds.top + 100, bounds.center.x - 90)
        gesture(secondTrack)
        gesture(bounds.bottom - 20, bounds.top + 100)
        gesture(secondTrack)
        assertEquals(emptyList<String>(), requests)
        gesture(grip, bounds.top + 120)
        gesture(secondTrack)
        assertEquals(listOf("q2"), requests)
        gesture(top + 12, bounds.bottom - 24)
        gesture(secondTrack)
        assertEquals(listOf("q2"), requests)
        gesture(grip, bounds.top + 120)
        gesture(secondTrack)
        assertEquals(listOf("q2", "q2"), requests)
        gesture(bounds.top + 32)
        gesture(secondTrack)
        assertEquals(listOf("q2", "q2"), requests)
        controller.pause().stop().destroy()
    }
}
