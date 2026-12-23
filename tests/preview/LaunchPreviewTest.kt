package com.soundlink

import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Looper
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.BroadcastFrameClock
import kotlinx.coroutines.*
import androidx.compose.foundation.layout.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.*
import java.io.File
import java.time.Duration

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w1400dp-h320dp-land-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class LaunchPreviewTest {
    @Test fun launch_finishes_on_the_first_frame_at_1500ms() = runBlocking {
        val clock = BroadcastFrameClock()
        var phase = 0f
        val job = launch(clock, start = CoroutineStart.UNDISPATCHED) { runLaunchFrames { phase = it } }
        suspend fun frame(ms: Long) {
            clock.sendFrame((270L + ms) * 1_000_000L)
            yield()
        }
        frame(0)
        frame(1071)
        assertTrue(kotlin.math.abs(phase - MergeComplete) < .001f)
        frame(1499)
        assertTrue(phase < 1f && job.isActive)
        frame(1500)
        assertTrue(phase == 1f && job.isCompleted)
    }

    @Test fun render_fall_melt_and_check() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val root = activity.window.decorView.rootView
        activity.setContent {
            SoundLinkTheme(Options()) {
                Row(Modifier.fillMaxSize(), verticalAlignment = Alignment.CenterVertically) {
                    for (step in listOf(.18f, .22f, .39f, .46f, .57f, MergeComplete, .922f)) {
                        Box(Modifier.weight(1f).height(200.dp)) { LaunchFrame(step) }
                    }
                }
            }
        }
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(300))
        val bit = Bitmap.createBitmap(root.width, root.height, Bitmap.Config.ARGB_8888)
        root.draw(Canvas(bit))
        File(requireNotNull(System.getProperty("preview.out")), "launch.png").outputStream().use {
            check(bit.compress(Bitmap.CompressFormat.PNG, 100, it))
        }
        controller.pause().stop().destroy()
    }
}
