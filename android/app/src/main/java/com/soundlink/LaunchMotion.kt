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
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.unit.dp
import kotlin.math.sin

internal const val LaunchDurationMs = 920L

@Composable
internal fun LaunchMotion(done: () -> Unit) {
    val complete by rememberUpdatedState(done)
    var phase by remember { mutableFloatStateOf(0f) }
    // Use elapsed frame time to cap the animation even when animator scale is above 1.
    LaunchedEffect(Unit) {
        val start = withFrameNanos { it }
        do {
            phase = withFrameNanos { (it - start) / (LaunchDurationMs * 1_000_000f) }.coerceIn(0f, 1f)
        } while (phase < 1f)
        complete()
    }
    LaunchFrame(phase)
}

private fun Float.segment(from: Float, to: Float) = ((this - from) / (to - from)).coerceIn(0f, 1f)
private fun Float.ease() = this * this * (3 - 2 * this)

@Composable
internal fun LaunchFrame(phase: Float) {
    val colors = MaterialTheme.colorScheme
    val alpha = 1f - phase.segment(.94f, 1f).ease()
    Box(Modifier.fillMaxSize().background(colors.surface.copy(alpha = alpha)),
        contentAlignment = Alignment.Center) {
        Canvas(Modifier.size(184.dp)) {
            val factor = size.minDimension / 184f
            val ink = colors.primary.copy(alpha = alpha)
            val glass = colors.primaryContainer.copy(alpha = alpha)
            val falling = phase.segment(0f, .32f)
            val reveal = phase.segment(.17f, .34f).ease()
            val merge = phase.segment(.32f, .72f).ease()
            val rise = phase.segment(.41f, .73f).ease()
            val top = 186f - 55f * reveal - 92f * rise
            val mid = 92f
            val cx = Offset(mid, top)
            scale(factor, factor, pivot = Offset.Zero) {
                clipRect(0f, 0f, 184f, 184f) {
                    // The stand contracts to a liquid neck as the screen rounds into a drop.
                    if (merge < 1f) {
                        val w = 108f * (1f - merge) * (1f - .40f * merge)
                        val h = 63f * (1f - merge)
                        val base = if (falling < 1f) -21f + 131f * falling * falling
                            else top - 21f + 27f * merge
                        val y = base - h
                        val neck = minOf(w * .39f, 5f + 7f * sin(merge * Math.PI).toFloat())
                        val join = (base + 20f + 38f * merge).coerceAtMost(top + 4f)
                        if (join > base && base <= top + 4f) {
                            val path = Path().apply {
                                moveTo(mid - neck, base - 3f)
                                cubicTo(mid - neck, join - 8f, mid - neck, join - 5f, mid - 22f, join - 5f)
                                lineTo(mid - 22f, join)
                                lineTo(mid + 22f, join)
                                lineTo(mid + 22f, join - 5f)
                                cubicTo(mid + neck, join - 5f, mid + neck, join - 8f, mid + neck, base - 3f)
                                close()
                            }
                            drawPath(path, ink)
                        }
                        drawRoundRect(ink, Offset(mid - w / 2, y), Size(w, h), CornerRadius(9f + 28f * merge))
                        if (w > 12f && h > 12f) {
                            drawRoundRect(glass.copy(alpha = alpha * (1f - merge)), Offset(mid - w / 2 + 6f, y + 6f),
                                Size(w - 12f, h - 12f), CornerRadius(4f + 22f * merge))
                        }
                    }
                    val ripple = sin(phase.segment(.38f, .72f) * Math.PI).toFloat()
                    val width = 62f + 9f * ripple
                    val x = mid - width / 2
                    drawRoundRect(ink, Offset(x, top), Size(width, 106f), CornerRadius(14f))
                    drawRoundRect(glass, Offset(x + 5f, top + 5f), Size(width - 10f, 96f), CornerRadius(10f))
                    drawLine(ink, Offset(mid - 8f, top + 10f), Offset(mid + 8f, top + 10f), 4f, StrokeCap.Round)
                    drawLine(ink, Offset(mid - 7f, top + 96f), Offset(mid + 7f, top + 96f), 3f, StrokeCap.Round)
                    if (ripple > 0f) {
                        drawCircle(ink, ripple * 4f, cx + Offset(34f + 14f * ripple, -ripple * 14f))
                        drawCircle(ink, ripple * 3f, cx + Offset(-32f - 13f * ripple, -ripple * 10f))
                    }
                    val tick = phase.segment(.71f, .89f)
                    if (tick > 0f) drawTick(cx + Offset(0f, 53f), tick, ink)
                }
            }
        }
    }
}

private fun DrawScope.drawTick(center: Offset, progress: Float, ink: androidx.compose.ui.graphics.Color) {
    val start = center + Offset(-13f, 0f)
    val bend = center + Offset(-4f, 9f)
    val end = center + Offset(14f, -10f)
    drawLine(ink, start, start + (bend - start) * progress.segment(0f, .34f), 5f, StrokeCap.Round)
    if (progress > .34f) drawLine(ink, bend, bend + (end - bend) * progress.segment(.34f, 1f), 5f, StrokeCap.Round)
}
