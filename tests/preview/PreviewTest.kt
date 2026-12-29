package com.soundlink

import android.graphics.*
import android.os.Looper
import android.os.SystemClock
import android.util.Base64
import android.view.InputDevice
import android.view.MotionEvent
import androidx.compose.runtime.MutableState
import androidx.lifecycle.ViewModelProvider
import com.soundlink.transport.PcDevice
import org.json.JSONObject
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import org.robolectric.shadows.ShadowChoreographer
import org.robolectric.shadows.ShadowDialog
import java.io.ByteArrayOutputStream
import java.io.File
import java.time.Duration
import kotlin.random.Random

private val frameInterval = Duration.ofMillis(16)

// A playing source schedules another frame forever. Advance virtual time only
// when a test asks for it, so draining the main looper can finish.
internal fun useManualFrameClock() {
    ShadowChoreographer.setPaused(true)
    ShadowChoreographer.setFrameDelay(frameInterval)
}

// A single large time jump can deliver just the first frame of a transition.
internal fun advanceFrames(count: Int) {
    val clock = shadowOf(Looper.getMainLooper())
    repeat(count) { clock.idleFor(frameInterval) }
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w412dp-h915dp-port-xhdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class PortraitPreviewTest : Preview() {
    @Test fun portrait() = render("portrait")
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w320dp-h600dp-port-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class CompactPreviewTest : Preview() {
    @Test fun compact() = render("compact")
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "zh-rCN-w800dp-h390dp-land-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class LandscapePreviewTest : Preview() {
    @Test fun landscape() = render("landscape")
}

open class Preview {
    // Restrict simulated devices and server messages to this isolated test APK.
    // There is no preview mode or sample data in the shipped app.
    @Suppress("UNCHECKED_CAST")
    private fun RemoteViewModel.fixture(field: String, value: Any?) {
        val property = javaClass.getDeclaredField(field + "\$delegate")
        property.isAccessible = true
        (property.get(this) as MutableState<Any?>).value = value
    }

    fun render(path: String) {
        useManualFrameClock()
        val activity = Robolectric.buildActivity(MainActivity::class.java).setup()
        val act = activity.get()
        val vm = ViewModelProvider(act)[RemoteViewModel::class.java]
        val dir = File(requireNotNull(System.getProperty("preview.out")))
        fun settle() = advanceFrames(42)
        fun capture(name: String) {
            settle()
            val root = act.window.decorView.rootView
            val bitmap = Bitmap.createBitmap(root.width, root.height, Bitmap.Config.ARGB_8888)
            val canvas = Canvas(bitmap)
            root.draw(canvas)
            ShadowDialog.getLatestDialog()?.takeIf { it.isShowing }?.window?.decorView?.draw(canvas)
            File(dir, "$path-$name.png").outputStream().use {
                check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it))
            }
        }
        val pc = PcDevice("Studio PC", "192.168.1.12", 42818, "a".repeat(64))
        vm.fixture("nearby", listOf(pc))
        vm.fixture("discoveryError", null)
        capture("devices")
        // Pairing is phone-initiated. Supply the challenge directly to avoid opening a socket.
        vm.fixture("pinDevice", pc)
        vm.fixture("phoneFingerprint", "23c6f9")
        vm.fixture("pinSeconds", 13)
        vm.open(Panel.Pin)
        capture("pin")
        vm.open(null)
        capture("home")

        val state = parseState(JSONObject("""
            {"v":1,"type":"state","epoch":"e7","seq":43,"selected":"s2",
             "sources":[{"id":"s1","app":"Chrome","playback":"paused"},
                        {"id":"s2","app":"音乐播放器","title":"夜航","artist":"南岸乐队","playback":"playing",
                         "queue":[{"id":"01","title":"夜航","artist":"南岸乐队","current":true},
                                  {"id":"02","title":"晨岛","artist":"林荫"},
                                  {"id":"03","title":"薄雾","artist":"南岸乐队"},
                                  {"id":"04","title":"晴朗的夏日","artist":"林荫"},
                                  {"id":"05","title":"落日航线","artist":"南岸乐队"},
                                  {"id":"06","title":"松林","artist":"原野"},
                                  {"id":"07","title":"雨后","artist":"南岸乐队"}],
                         "mediaId":"t2","canSeek":true,"positionMs":127000,"durationMs":212400,
                         "canPause":true,"canNext":true,"canPrevious":true},
                        {"id":"s3","app":"Edge","playback":"paused"}],
             "launchers":[{"id":"launch:spotify","app":"Spotify","hint":"启动并尝试恢复上次会话"}],
             "volume":42,"volumeEpoch":"speakers-1"}
        """))
        val accept = RemoteViewModel::class.java.getDeclaredMethod("acceptState", MediaState::class.java)
        accept.isAccessible = true
        vm.fixture("pc", pc)
        accept.invoke(vm, state)
        val cover = album()
        if (path == "portrait") {
            File(dir, "album.jpg").writeBytes(Base64.decode(cover, Base64.NO_WRAP))
        }
        vm.fixture("artwork", checkNotNull(decodeArtwork(cover)))
        capture("player")
        val root = act.window.decorView.rootView
        val density = act.resources.displayMetrics.density
        // The grip is 47 dp from the bottom of the safe player viewport.
        val insets = androidx.core.view.ViewCompat.getRootWindowInsets(root)
            ?.getInsets(androidx.core.view.WindowInsetsCompat.Type.systemBars())
        val bottom = root.height - (insets?.bottom ?: 0)
        val top = bottom - (bottom - (insets?.top ?: 0)) * .57f
        fun swipe(from: Float, to: Float) {
            val start = SystemClock.uptimeMillis()
            fun touch(action: Int, position: Float) {
                val event = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action,
                    root.width / 2f, position * root.height, 0)
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                act.dispatchTouchEvent(event)
                event.recycle()
                shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(24))
            }
            touch(MotionEvent.ACTION_DOWN, from)
            for (i in 1..12) touch(MotionEvent.ACTION_MOVE, from + (to - from) * i / 12f)
            touch(MotionEvent.ACTION_UP, to)
        }
        swipe((bottom - 47f * density) / root.height, .30f)
        capture("playlist")
        swipe((top + 12f * density) / root.height, .94f)
        settle()
        val paused = state.copy(seq = state.seq + 1, sources = state.sources.map {
            if (it.id == "s2") it.copy(playing = false, canPlay = true, title = "漫长的告别 · 月光下最后一趟列车开往海边的那天") else it
        })
        accept.invoke(vm, paused)
        capture("paused")
        fun tapDevices() {
            val start = SystemClock.uptimeMillis()
            for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
                val event = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action,
                    76f * density, (insets?.top ?: 0) + 23f * density, 0)
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                act.dispatchTouchEvent(event)
                event.recycle()
                shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(24))
            }
        }
        tapDevices()
        check(vm.panel == Panel.Devices)
        vm.fixture("saved", listOf(pc))
        vm.fixture("nearby", listOf(pc))
        vm.fixture("discoveryError", null)
        capture("connected-devices")
        tapDevices()
        check(vm.panel == null)
        settle()
        vm.update(vm.options.copy(palette = Palette.Green, appearance = Appearance.Dark))
        capture("night")
        vm.open(Panel.Settings)
        capture("settings")
        activity.pause().stop().destroy()
    }

    // A deterministic, original JPEG fixture to exercise the production artwork decoder.
    private fun album(): String {
        val bitmap = Bitmap.createBitmap(768, 768, Bitmap.Config.ARGB_8888)
        val c = Canvas(bitmap)
        val p = Paint(Paint.ANTI_ALIAS_FLAG)
        val random = Random(950)
        fun gradient(top: Float, bottom: Float, vararg colors: String) {
            p.shader = LinearGradient(0f, top, 0f, bottom, colors.map { Color.parseColor(it) }.toIntArray(),
                null, Shader.TileMode.CLAMP)
            c.drawRect(0f, top, 768f, bottom, p)
            p.shader = null
        }
        gradient(0f, 485f, "#1E225C", "#7568C0", "#DA99BF", "#FFC28D")
        p.color = Color.parseColor("#FFF0D0")
        repeat(75) {
            c.drawCircle(random.nextFloat() * 768, random.nextFloat() * 270, random.nextFloat() * 1.8f, p)
        }
        c.drawCircle(475f, 301f, 99f, p)
        fun ridge(color: String, vararg y: Int) {
            val path = Path().apply {
                moveTo(0f, 768f)
                y.forEachIndexed { i, v -> lineTo(i * 768f / (y.size - 1), v.toFloat()) }
                lineTo(768f, 768f)
                close()
            }
            p.color = Color.parseColor(color)
            c.drawPath(path, p)
        }
        ridge("#AA79A7", 355, 311, 337, 369, 351, 378, 402, 386, 405, 380, 369, 357, 348)
        ridge("#685193", 301, 325, 365, 372, 396, 410, 432, 455, 421, 406, 362, 335, 281)
        ridge("#383761", 342, 376, 394, 429, 454, 471, 477, 483, 455, 419, 389, 380, 359)
        gradient(482f, 768f, "#FABDA5", "#A478B0", "#4D4782", "#1E2656")
        p.color = Color.parseColor("#BFFFEAC2")
        repeat(150) {
            val dy = random.nextFloat() * 216
            val dx = (random.nextFloat() - .5f) * (56 + dy * .69f)
            c.drawRect(471 + dx, 483 + dy, 479 + dx + random.nextFloat() * 29, 485 + dy, p)
        }
        ridge("#23284D", 408, 452, 490, 509, 531, 552, 571, 606, 632, 672, 695, 724, 766)
        ridge("#141C39", 763, 757, 729, 713, 691, 667, 658, 620, 595, 559, 538, 504, 441)
        return ByteArrayOutputStream().use {
            check(bitmap.compress(Bitmap.CompressFormat.JPEG, 93, it))
            Base64.encodeToString(it.toByteArray(), Base64.NO_WRAP)
        }
    }
}
