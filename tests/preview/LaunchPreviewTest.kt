package com.soundlink

import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Looper
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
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
@Config(sdk = [34], qualifiers = "zh-rCN-w920dp-h320dp-land-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class LaunchPreviewTest {
    @Test fun animation_finishes_within_one_second_and_renders_the_merge() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        val activity = controller.get()
        val root = activity.window.decorView.rootView
        var completed = false
        activity.setContent {
            SoundLinkTheme(Options()) {
                LaunchMotion { completed = true }
                Row(Modifier.fillMaxSize(), verticalAlignment = Alignment.CenterVertically) {
                    for (step in listOf(.23f, .32f, .46f, .56f, .93f)) {
                        Box(Modifier.weight(1f).height(184.dp)) { LaunchFrame(step) }
                    }
                }
            }
        }
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(1000))
        assertTrue(completed)
        val bit = Bitmap.createBitmap(root.width, root.height, Bitmap.Config.ARGB_8888)
        root.draw(Canvas(bit))
        File(requireNotNull(System.getProperty("preview.out")), "launch.png").outputStream().use {
            check(bit.compress(Bitmap.CompressFormat.PNG, 100, it))
        }
        controller.pause().stop().destroy()
    }
}
