package com.soundlink

import androidx.compose.animation.core.tween
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.StartOffset
import androidx.compose.animation.core.StartOffsetType
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.Spring
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.DragInteraction
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.PageSize
import androidx.compose.foundation.pager.PagerDefaults
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.input.key.*
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.roundToInt

internal fun closestPage(page: Int, index: Int, count: Int): Int {
    require(count > 0)
    val forward = (index - page % count + count) % count
    return page + if (forward > count / 2) forward - count else forward
}

internal val Source.isLaunchTarget get() = launcherId == id && mediaId == null

private val WaveSpace = 21.dp // 16 dp of bars and a gap before the name.

@Composable
private fun PlayingWave(space: Dp) {
    val color = MaterialTheme.colorScheme.primary
    val beat = rememberInfiniteTransition(label = "音源播放指示")
    @Composable
    fun bar(height: Float, duration: Int, offset: Int) = beat.animateFloat(
        initialValue = height * .52f, targetValue = height,
        animationSpec = infiniteRepeatable(
            animation = tween(duration), repeatMode = RepeatMode.Reverse,
            initialStartOffset = StartOffset(offset, StartOffsetType.FastForward)
        ), label = "波形高度"
    )
    val bars = listOf(bar(9f, 580, 0), bar(17f, 490, 490), bar(13f, 420, 270), bar(8f, 540, 150))
    // Read animation values only while drawing. At zero system animation scale
    // Compose holds the end values, leaving four distinct static bars.
    Canvas(Modifier.size(space, 17.dp).padding(end = space / 4)) {
        val stroke = size.width * .16f
        bars.forEachIndexed { index, height ->
            val x = stroke / 2 + index * (size.width - stroke) / bars.lastIndex
            val half = (height.value.dp.toPx() - stroke) / 2
            drawLine(color, Offset(x, center.y - half), Offset(x, center.y + half), stroke, StrokeCap.Round)
        }
    }
}

private fun Modifier.sourceStatus(source: Source, active: Boolean) = semantics(mergeDescendants = true) {
    selected = active
    if (source.playing) stateDescription = "正在播放"
}

@Composable
private fun SourceLabel(
    source: Source, modifier: Modifier, style: TextStyle, color: Color, waveSpace: Dp = WaveSpace
) {
    Row(modifier, verticalAlignment = Alignment.CenterVertically) {
        if (source.playing) PlayingWave(waveSpace)
        Text(source.app, maxLines = 1, overflow = TextOverflow.Ellipsis, style = style, color = color)
    }
}

@Composable
internal fun SourceDial(
    sources: List<Source>, selectedId: String?, pendingId: String? = null,
    enabled: Boolean = true, onChange: (String) -> Unit
) {
    val ids = sources.map { it.id }
    val selectedIndex = ids.indexOf(pendingId?.takeIf { it in ids } ?: selectedId).coerceAtLeast(0)
    val c = MaterialTheme.colorScheme
    BoxWithConstraints(
        Modifier.fillMaxWidth().height(66.dp),
        contentAlignment = Alignment.Center
    ) {
        Box(Modifier.fillMaxWidth().height(56.dp).background(c.surfaceContainer, CircleShape))
        if (sources.isEmpty()) {
            Text("暂无可用音源", Modifier.padding(horizontal = 18.dp),
                style = MaterialTheme.typography.titleMedium, color = c.onSurfaceVariant)
            return@BoxWithConstraints
        }
        val density = LocalDensity.current
        // Integer page widths keep the snap center and the pill aligned even at fractional densities.
        val itemSize = with(density) { (maxWidth * .36f).roundToPx().toDp() }
        val labelWidth = minOf(itemSize - 16.dp, (maxWidth - itemSize * 2 - 10.dp) / .81f)
            .coerceAtLeast(1.dp)
        val inset = (maxWidth - itemSize) / 2
        val bubble = if (sources.size == 1) maxWidth * .65f else itemSize + 10.dp
        Box(Modifier.width(bubble).fillMaxHeight().background(c.primaryContainer, CircleShape))
        val haptic = LocalHapticFeedback.current
        if (sources.size == 1) {
            val only = sources.single()
            val action = if (only.isLaunchTarget && enabled) Modifier.clickable(
                role = Role.Button, onClickLabel = "打开音源"
            ) {
                haptic.performHapticFeedback(HapticFeedbackType.SegmentTick)
                onChange(only.id)
            } else Modifier
            Box(Modifier.width(bubble).fillMaxHeight().sourceStatus(only, true).then(action),
                contentAlignment = Alignment.Center) {
                SourceLabel(only, Modifier.padding(horizontal = 12.dp),
                    MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold), c.primary)
            }
            return@BoxWithConstraints
        }
        val measurer = rememberTextMeasurer()
        val label = MaterialTheme.typography.titleMedium.copy(fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
        val size = ids.size
        val anchor = size * 2_000
        key(ids, enabled) {
            val pager = rememberPagerState(
                initialPage = anchor + selectedIndex,
                pageCount = { size * 4_000 }
            )
            val latestSelection by rememberUpdatedState(selectedIndex)
            val dispatch by rememberUpdatedState(onChange)
            var tap by remember { mutableStateOf<Int?>(null) }
            fun select(index: Int, tappedPage: Int? = null) {
                if (index == latestSelection) {
                    if (pendingId == null && tappedPage != null && sources[index].isLaunchTarget) {
                        haptic.performHapticFeedback(HapticFeedbackType.SegmentTick)
                        dispatch(ids[index])
                    }
                    return
                }
                tap = tappedPage
                haptic.performHapticFeedback(HapticFeedbackType.SegmentTick)
                dispatch(ids[index])
            }
            // Say which changes came from a finger. Programmatic moves never issue a command.
            LaunchedEffect(pager) {
                var dragged = false
                launch {
                    pager.interactionSource.interactions.collect { interaction ->
                        when (interaction) {
                            is DragInteraction.Start -> dragged = true
                            is DragInteraction.Cancel -> dragged = false
                            else -> Unit
                        }
                    }
                }
                snapshotFlow { pager.isScrollInProgress }.drop(1).collect { moving ->
                    if (moving) return@collect
                    val page = pager.settledPage
                    val index = page % size
                    if (dragged) {
                        dragged = false
                        select(index)
                    }
                    if (page < size * 10 || page > pager.pageCount - size * 10) {
                        pager.scrollToPage(anchor + index)
                    }
                }
            }
            // The VM owns pending intent, including rejection and timeout. A
            // cancelled page animation must never cancel the acknowledgement timer.
            LaunchedEffect(pager, selectedIndex, pendingId, tap) {
                snapshotFlow { pager.isScrollInProgress }.first { !it }
                val current = pager.settledPage
                val page = tap?.takeIf { it % size == selectedIndex && abs(it - current) <= 1 }
                    ?: closestPage(current, selectedIndex, size)
                if (current != page) pager.animateScrollToPage(page,
                    animationSpec = tween(260, easing = FastOutSlowInEasing))
                tap = null
            }
            fun choose(step: Int) {
                val target = (tap ?: pager.currentPage) + step
                if (target in 0 until pager.pageCount) select(target % size, target)
            }
            HorizontalPager(
                state = pager,
                userScrollEnabled = enabled,
                flingBehavior = PagerDefaults.flingBehavior(
                    state = pager, snapPositionalThreshold = .36f,
                    snapAnimationSpec = spring(dampingRatio = Spring.DampingRatioNoBouncy,
                        stiffness = Spring.StiffnessMediumLow)
                ),
                pageSize = PageSize.Fixed(itemSize),
                contentPadding = PaddingValues(horizontal = inset),
                modifier = Modifier.fillMaxSize()
                    .onPreviewKeyEvent {
                        if (!enabled || it.type != KeyEventType.KeyDown) return@onPreviewKeyEvent false
                        when (it.key) {
                            Key.DirectionLeft -> { choose(-1); true }
                            Key.DirectionRight -> { choose(1); true }
                            else -> false
                        }
                    }
                    .semantics {
                        customActions = if (!enabled) emptyList() else listOf(
                            CustomAccessibilityAction("上一个音源") { choose(-1); true },
                            CustomAccessibilityAction("下一个音源") { choose(1); true }
                        )
                    }
            ) { page ->
                val source = sources[page % size]
                val offset = ((pager.currentPage - page) + pager.currentPageOffsetFraction)
                val fraction = 1f - abs(offset).coerceIn(0f, 1f)
                val emphasis = fraction * fraction * (3f - 2f * fraction)
                // Fit the largest rendering once. Swiping never changes the text's available
                // width, so a name cannot pop between an ellipsis and full text at half a page.
                val waveSpace = if (labelWidth < 92.dp) 16.dp else WaveSpace
                val textWidth = if (source.playing) labelWidth - waveSpace else labelWidth
                val fontSize = remember(source.app, label, measurer, textWidth, density) {
                    val measured = measurer.measure(source.app, style = label, maxLines = 1, softWrap = false)
                    val ratio = with(density) { (textWidth - 2.dp).toPx() } / measured.size.width.coerceAtLeast(1)
                    (17f * ratio.coerceIn(.80f, 1f)).sp
                }
                Box(Modifier.fillMaxSize().clipToBounds()
                    .sourceStatus(source, page == pager.currentPage)
                    .clickable(enabled = enabled, role = Role.Button, onClickLabel = "选择音源") {
                        select(page % size, page)
                    }, contentAlignment = Alignment.Center
                ) {
                    SourceLabel(source,
                        modifier = Modifier.widthIn(max = labelWidth).graphicsLayer {
                            scaleX = .81f + emphasis * .19f
                            scaleY = scaleX
                        },
                        color = lerp(c.onSurfaceVariant, c.primary, emphasis), waveSpace = waveSpace,
                        style = label.copy(fontSize = fontSize,
                            fontWeight = FontWeight((420 + 180 * emphasis).roundToInt())))
                }
            }
        }
    }
}
