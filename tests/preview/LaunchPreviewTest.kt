package com.soundlink

import android.os.Looper
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.lifecycle.ViewModelProvider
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
class LaunchPreviewTest {
    @Test fun deviceMenuCanBeClosedOnFirstRender() {
        tapAtStartup(76f, null)
    }

    @Test fun settingsCanBeOpenedOnFirstRender() {
        tapAtStartup(390f - 48f, Panel.Settings)
    }

    private fun tapAtStartup(x: Float, expected: Panel?) {
        val controller = Robolectric.buildActivity(MainActivity::class.java).setup()
        try {
            val activity = controller.get()
            val vm = ViewModelProvider(activity)[RemoteViewModel::class.java]
            val root = activity.window.decorView.rootView
            val clock = shadowOf(Looper.getMainLooper())
            // Allow layout and input dispatch, without waiting for a launch sequence.
            clock.idleFor(Duration.ofMillis(48))
            assertEquals(Panel.Devices, vm.panel)
            val top = ViewCompat.getRootWindowInsets(root)?.getInsets(WindowInsetsCompat.Type.systemBars())?.top ?: 0
            val start = SystemClock.uptimeMillis()
            for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
                val event = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action, x, top + 24f, 0)
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                activity.dispatchTouchEvent(event)
                event.recycle()
                clock.idleFor(Duration.ofMillis(16))
            }
            assertEquals(expected, vm.panel)
        } finally {
            controller.pause().stop().destroy()
        }
    }
}
