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
import androidx.compose.ui.Alignment
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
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
class DialTapTest {
    @Test fun tapping_a_centered_placeholder_launches_the_only_or_selected_app_once() {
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

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w390dp-h840dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class DialGestureTest {
    @Test fun one_command_per_swipe_and_no_remote_feedback() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val requests = mutableListOf<String>()
        val selected = mutableStateOf("x")
        val state = parseState(JSONObject("""
            {"v":1,"type":"state","epoch":"e","seq":2,"selected":"x",
             "sources":[{"id":"x","app":"Chrome"},{"id":"y","app":"Spotify"},{"id":"z","app":"Edge"}],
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
