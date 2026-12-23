package com.soundlink

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.unit.dp
import kotlin.math.sin

internal const val LaunchDurationMs = 1500L
internal const val MergeComplete = .714f

@Composable
internal fun LaunchMotion(done: () -> Unit) {
    val complete by rememberUpdatedState(done)
    var phase by remember { mutableFloatStateOf(0f) }
    LaunchedEffect(Unit) {
        runLaunchFrames { phase = it }
        complete()
    }
    LaunchFrame(phase)
}

// The animation follows frame timestamps, independent of system animator scale.
internal suspend fun runLaunchFrames(render: (Float) -> Unit) {
    val start = withFrameNanos { it }
    val duration = LaunchDurationMs * 1_000_000L
    do {
        val elapsed = withFrameNanos { it - start }
        render((elapsed.toFloat() / duration).coerceIn(0f, 1f))
    } while (elapsed < duration)
}

private fun Float.segment(from: Float, to: Float) = ((this - from) / (to - from)).coerceIn(0f, 1f)
private fun Float.ease() = this * this * (3 - 2 * this)

// The monitor falls quickly, then its two sides flow into the phone at
// different rates. The last strand and the first check stroke share an anchor.
@Composable
internal fun LaunchFrame(phase: Float) {
    val colors = MaterialTheme.colorScheme
    val alpha = 1f - phase.segment(.963f, 1f).ease()
    val ink = colors.primary.copy(alpha = alpha)
    val glass = colors.primaryContainer.copy(alpha = alpha)
    Box(Modifier.fillMaxSize().background(colors.surface), contentAlignment = Alignment.Center) {
        Canvas(Modifier.size(200.dp)) {
            val fall = phase.segment(0f, .22f)
            val reveal = phase.segment(.085f, .22f).ease()
            val melt = phase.segment(.22f, MergeComplete).ease()
            val top = 208f - 76f * reveal - 88f * melt
            val crest = sin(Math.PI * melt).toFloat()
            val tick = phase.segment(MergeComplete, .808f)
            val pop = 1f + .138f * phase.segment(.808f, .884f).ease() -
                .061f * phase.segment(.884f, .962f).ease()
            scale(size.minDimension / 200f, pivot = Offset.Zero) {
                clipRect(0f, 0f, 200f, 200f) {
                    if (phase < MergeComplete) drawMeltingMonitor(fall, melt, top, ink, glass)
                    val center = Offset(100f, top + 56f)
                    scale(pop, pivot = center) {
                        val w = 65f + 6f * crest
                        val left = 100f - w / 2f
                        drawRoundRect(ink, Offset(left, top), Size(w, 112f), CornerRadius(15f))
                        drawRoundRect(glass, Offset(left + 5f, top + 5f), Size(w - 10f, 102f), CornerRadius(11f))
                        drawLine(ink, Offset(92f, top + 10f), Offset(108f, top + 10f), 4f, StrokeCap.Round)
                        drawLine(ink, Offset(93f, top + 102f), Offset(107f, top + 102f), 3f, StrokeCap.Round)
                        if (tick > 0f) drawTick(center, tick, ink)
                    }
                    for (side in listOf(-1f, 1f)) {
                        for (n in 0..1) {
                            val t = phase.segment(.814f + .02f * n, .887f + .025f * n).ease()
                            if (t <= 0f) continue
                            val origin = center + Offset(side * (40f + t * (9f + n * 12f)), -5f + n * 8f)
                            val axis = Offset(side * (.29f + .32f * n), -.94f + .2f * n)
                            val tint = (if (n == 0) ink else colors.tertiary).copy(alpha = t * alpha)
                            drawLine(tint, origin + axis * (7f * t),
                                origin + axis * ((23f - 3f * n) * t), 4.5f * t, StrokeCap.Round)
                            drawCircle(tint, 2.6f * t, origin)
                        }
                    }
                }
            }
        }
    }
}

private fun DrawScope.drawMeltingMonitor(fall: Float, melt: Float, phoneTop: Float, ink: Color, glass: Color) {
    val m = melt
    val k = 1f - m
    val bend = sin(Math.PI * m).toFloat()
    val contact = if (fall < 1f) -4f + 136f * fall * fall else phoneTop
    val x = 100f - 8f * bend
    val half = 58f * k + 7f * bend
    val left = x - half
    val right = x + half
    val upper = contact - 92f * k
    val low = contact - 24f * k
    // The right edge softens first. A curved meniscus and the trailing neck
    // meet the phone silhouette while the opposite shoulder is still high.
    val skew = 19f * bend
    val r = 10f * k + 4f * bend
    val tl = upper - 3f * bend
    val tr = upper + skew * 1.24f
    val bl = low - 6f * bend
    val br = low + 12f * bend
    val neck = 5f * k + 9f * bend
    val foot = 23f * k + 7f * bend
    val stream = x + 9f * bend
    val end = contact + 3f * bend
    val body = Path().apply {
        moveTo(left + r, tl)
        cubicTo(x - half * .12f, tl, x + half * .2f, tr, right - r, tr)
        quadraticTo(right, tr, right, tr + r)
        lineTo(right, br - r)
        quadraticTo(right, br, right - r, br)
        cubicTo(right - half * .54f, br, stream + neck, br + 3f * bend, stream + neck, low + 7f * bend)
        cubicTo(stream + neck, end - 6f * k, stream + neck, end - 5f * k, stream + foot, end - 5f * k)
        lineTo(stream + foot, end)
        lineTo(stream - foot, end)
        lineTo(stream - foot, end - 5f * k)
        cubicTo(stream - neck, end - 5f * k, stream - neck, end - 7f * k, stream - neck, low)
        cubicTo(x - half * .52f, low, left + half * .5f, bl, left + r, bl)
        quadraticTo(left, bl, left, bl - r)
        lineTo(left, tl + r)
        quadraticTo(left, tl, left + r, tl)
        close()
    }
    drawPath(body, ink)
    val open = 1f - m.segment(.16f, .78f).ease()
    if (open > 0f) {
        val l = left + 6f * k
        val z = l + (2f * half - 12f * k) * open
        val y = tl + 6f * k
        val base = y + (bl - tl - 12f * k) * open
        val curve = 4f * k * open
        val sag = skew * open
        val screen = Path().apply {
            moveTo(l + curve, y)
            cubicTo(l + (z - l) * .42f, y, l + (z - l) * .66f, y + sag, z - curve, y + sag)
            quadraticTo(z, y + sag, z, y + sag + curve)
            lineTo(z, base + sag * .57f - curve)
            quadraticTo(z, base + sag * .57f, z - curve, base + sag * .57f)
            cubicTo(l + (z - l) * .56f, base + sag * .57f, l + (z - l) * .4f, base, l + curve, base)
            quadraticTo(l, base, l, base - curve)
            lineTo(l, y + curve)
            quadraticTo(l, y, l + curve, y)
            close()
        }
        clipPath(body) { drawPath(screen, glass.copy(alpha = glass.alpha * open)) }
    }
}

private fun DrawScope.drawTick(center: Offset, progress: Float, ink: Color) {
    val start = center + Offset(-13f, 0f)
    val bend = center + Offset(-4f, 9f)
    val end = center + Offset(14f, -10f)
    drawLine(ink, start, start + (bend - start) * progress.segment(0f, .34f), 5f, StrokeCap.Round)
    if (progress > .34f) drawLine(ink, bend, bend + (end - bend) * progress.segment(.34f, 1f), 5f, StrokeCap.Round)
}
