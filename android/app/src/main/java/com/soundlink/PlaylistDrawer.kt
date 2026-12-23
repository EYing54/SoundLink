package com.soundlink

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.draggable
import androidx.compose.foundation.gestures.rememberDraggableState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.GraphicEq
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.KeyboardArrowUp
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.nestedscroll.NestedScrollConnection
import androidx.compose.ui.input.nestedscroll.NestedScrollSource
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.Velocity
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

internal val DrawerPeek = 48.dp
internal val DrawerMargin = 10.dp

// The handle and the rest of the player share a single offset. A long page or queue
// gets first use of a vertical drag and passes only the unused part at its edge here.
@Stable
private class DrawerMotion(
    private val scope: CoroutineScope,
    private val range: Float,
    private val flingSpeed: Float
) : NestedScrollConnection {
    var fraction by mutableFloatStateOf(0f)
        private set
    private var animation: Job? = null
    private var fromScroll = false
    private var startedOpen = false

    fun begin() {
        animation?.cancel()
        startedOpen = fraction >= .5f
    }

    fun drag(dy: Float) {
        fraction = (fraction - dy / range).coerceIn(0f, 1f)
    }

    fun release(velocity: Float) {
        val open = when {
            velocity <= -flingSpeed -> true
            velocity >= flingSpeed -> false
            startedOpen -> fraction > .75f
            else -> fraction >= .25f
        }
        settle(open)
    }

    fun settle(open: Boolean) {
        animation?.cancel()
        fromScroll = false
        val target = if (open) 1f else 0f
        if (fraction == target) return
        animation = scope.launch {
            animate(fraction, target, animationSpec = tween(245)) { value, _ -> fraction = value }
        }
    }

    override fun onPostScroll(consumed: Offset, available: Offset, source: NestedScrollSource): Offset {
        val dy = available.y
        if (source != NestedScrollSource.UserInput || dy == 0f || (dy > 0 && fraction == 0f)
            || (dy < 0 && fraction == 1f)) return Offset.Zero
        if (!fromScroll) {
            fromScroll = true
            begin()
        }
        val old = fraction
        drag(dy)
        return Offset(0f, (old - fraction) * range)
    }

    override suspend fun onPreFling(available: Velocity): Velocity {
        if (!fromScroll) return Velocity.Zero
        release(available.y)
        return Velocity(0f, available.y)
    }
}

@Composable
internal fun PlaylistDrawer(
    enabled: Boolean, edge: Dp, viewport: Dp, source: Source?,
    onPlay: (Source, QueueItem) -> Unit, content: @Composable () -> Unit
) {
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    val range = (viewport * .57f - DrawerMargin - DrawerPeek).coerceAtLeast(1.dp)
    val motion = remember(scope, enabled, range, density) {
        with(density) { DrawerMotion(scope, range.toPx(), 440.dp.toPx()) }
    }
    val fraction = motion.fraction
    val expanded = fraction > .5f
    val dragState = rememberDraggableState { motion.drag(it) }
    val c = MaterialTheme.colorScheme
    val gesture = if (enabled) Modifier.nestedScroll(motion).draggable(
        state = dragState, orientation = Orientation.Vertical,
        onDragStarted = { motion.begin() }, onDragStopped = { motion.release(it) }
    ) else Modifier
    Box(Modifier.fillMaxSize().then(gesture), contentAlignment = Alignment.TopCenter) {
        content()
        if (!enabled) return@Box
        if (fraction > 0f) {
            BackHandler { motion.settle(false) }
            Box(Modifier.fillMaxSize().background(c.scrim.copy(alpha = .25f * fraction))
                .clickable(onClickLabel = "收起播放列表") { motion.settle(false) })
        }
        Surface(modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = DrawerMargin)
            .width(edge).height(DrawerPeek + range * fraction),
            shape = RoundedCornerShape(19.dp), color = c.surfaceContainerHigh,
            shadowElevation = 1.dp + 7.dp * fraction) {
            Column {
                Column(Modifier.fillMaxWidth().height(DrawerPeek)
                    .semantics { stateDescription = if (expanded) "已展开" else "已收起" }
                    .clickable(role = Role.Button, onClickLabel = if (expanded) "收起" else "展开") {
                        motion.settle(!expanded)
                    }, horizontalAlignment = Alignment.CenterHorizontally) {
                    Spacer(Modifier.height(7.dp))
                    Box(Modifier.size(34.dp, 4.dp).background(c.onSurfaceVariant.copy(alpha = .52f), CircleShape))
                    Row(Modifier.weight(1f), verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text("播放列表", style = MaterialTheme.typography.labelLarge, maxLines = 1)
                        val count = source?.queue?.size ?: 0
                        if (count > 0) Text("· $count", style = MaterialTheme.typography.labelMedium, color = c.primary)
                        Icon(if (expanded) Icons.Rounded.KeyboardArrowDown else Icons.Rounded.KeyboardArrowUp,
                            null, Modifier.size(18.dp), tint = c.onSurfaceVariant)
                    }
                }
                if (fraction > 0f) key(source?.id) { QueueContents(source, onPlay) }
            }
        }
    }
}

@Composable
private fun QueueContents(source: Source?, onPlay: (Source, QueueItem) -> Unit) {
    val c = MaterialTheme.colorScheme
    val items = source?.queue.orEmpty()
    val current = items.indexOfFirst { it.current }
    val state = rememberLazyListState(initialFirstVisibleItemIndex = (current - 1).coerceAtLeast(0))
    LazyColumn(Modifier.fillMaxSize(), state = state,
        contentPadding = PaddingValues(start = 8.dp, end = 8.dp, bottom = 12.dp),
        verticalArrangement = Arrangement.spacedBy(3.dp)) {
        if (items.isEmpty()) {
            if (source?.title != null && !source.isLaunchTarget) item {
                QueueRow(source.title, source.artist, 1, true, null)
            }
            item {
                val message = when {
                    source == null -> "选择音源后，可在这里查看播放列表。"
                    source.isLaunchTarget -> "收起列表，点按音源名称打开${source.app}。"
                    source.title == null -> "播放后，可在这里查看播放器提供的曲目。"
                    else -> "${source.app} 未提供完整播放列表，目前只能显示当前曲目。"
                }
                Text(message, Modifier.padding(horizontal = 10.dp, vertical = 12.dp),
                    style = MaterialTheme.typography.bodySmall, color = c.onSurfaceVariant)
            }
        } else if (source != null) {
            itemsIndexed(items) { index, item ->
                QueueRow(item.title, item.artist, index + 1, item.current) { onPlay(source, item) }
            }
        }
    }
}

@Composable
private fun QueueRow(title: String, artist: String?, number: Int, current: Boolean, onPlay: (() -> Unit)?) {
    val c = MaterialTheme.colorScheme
    val active = if (current) Modifier.background(c.primaryContainer) else Modifier
    val play = if (onPlay != null) Modifier.clickable(role = Role.Button, onClickLabel = "播放", onClick = onPlay)
        else Modifier
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(13.dp)).then(active).then(play)
        .heightIn(min = 50.dp).padding(horizontal = 10.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Box(Modifier.widthIn(min = 20.dp), contentAlignment = Alignment.Center) {
            if (current) Icon(Icons.Rounded.GraphicEq, "当前曲目", Modifier.size(19.dp), tint = c.primary)
            else Text(number.toString(), style = MaterialTheme.typography.labelSmall, color = c.onSurfaceVariant)
        }
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyMedium, maxLines = 1,
                overflow = TextOverflow.Ellipsis, fontWeight = FontWeight.Medium,
                color = if (current) c.onPrimaryContainer else c.onSurface)
            if (!artist.isNullOrBlank()) Text(artist, style = MaterialTheme.typography.bodySmall,
                color = if (current) c.onPrimaryContainer else c.onSurfaceVariant,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}
