package com.soundlink

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.spring
import androidx.compose.ui.semantics.collapse
import androidx.compose.ui.semantics.expand
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.graphics.graphicsLayer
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
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.KeyboardArrowRight
import androidx.compose.material.icons.automirrored.rounded.QueueMusic
import androidx.compose.material.icons.rounded.GraphicEq
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.KeyboardArrowUp
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

internal val DrawerPeek = 48.dp
internal val DrawerMargin = 10.dp

// Only the small central grip owns vertical drags. A page or list never
// hands an unconsumed gesture over to the drawer.
@Stable
private class DrawerMotion(
    private val scope: CoroutineScope,
    private val range: Float,
    private val flingSpeed: Float
) {
    var fraction by mutableFloatStateOf(0f)
        private set
    var opened by mutableStateOf(false)
        private set
    private var animation: Job? = null
    val bounce = Animatable(1f)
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
        val target = if (open) 1f else 0f
        if (open || fraction == 0f) opened = open
        animation = scope.launch {
            bounce.snapTo(1f)
            if (fraction != target) {
                animate(fraction, target, animationSpec = tween(225)) { value, _ -> fraction = value }
            }
            opened = open
            if (open) {
                bounce.animateTo(1.13f, tween(75))
                bounce.animateTo(1f, spring(dampingRatio = .42f, stiffness = 540f))
            }
        }
    }

    fun dispose() { animation?.cancel() }
}

internal fun drawerWidth(cover: Dp, viewportWidth: Dp): Dp {
    val cap = (viewportWidth - if (viewportWidth < 360.dp) 28.dp else 36.dp).coerceAtLeast(1.dp)
    // Leave room for the title, artist and action on shorter phones.
    return minOf(cap, maxOf(cover + 38.dp, minOf(302.dp, cap)))
}

@Composable
internal fun PlaylistDrawer(
    enabled: Boolean, edge: Dp, viewport: Dp, source: Source?,
    onPlay: (Source, QueueItem) -> Unit, library: LibraryBrowser? = null,
    onRefresh: (() -> Unit)? = null, refreshing: Boolean = false,
    drawerSession: Int = 0,
    content: @Composable () -> Unit
) {
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    val range = (viewport * .57f - DrawerMargin - DrawerPeek).coerceAtLeast(1.dp)
    val motion = remember(scope, enabled, range, density, drawerSession) {
        with(density) { DrawerMotion(scope, range.toPx(), 440.dp.toPx()) }
    }
    DisposableEffect(motion) { onDispose { motion.dispose() } }
    val fraction = motion.fraction
    val expanded = fraction > .5f
    val provider = source?.libraryName
    // A cancelled drag, timeline updates and ordinary recompositions do not fetch pages.
    DisposableEffect(library, motion.opened, source?.id, provider) {
        if (motion.opened && source != null && provider != null) library?.show(source)
        onDispose { library?.close() }
    }
    LaunchedEffect(motion.opened, source?.id, source?.mediaId, provider) {
        if (motion.opened && source != null && provider != null) library?.mediaChanged(source)
    }
    val dragState = rememberDraggableState { motion.drag(it) }
    val c = MaterialTheme.colorScheme
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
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
                Box(Modifier.fillMaxWidth().height(DrawerPeek), contentAlignment = Alignment.TopCenter) {
                    Row(Modifier.align(Alignment.BottomCenter).height(30.dp).padding(horizontal = 38.dp),
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text(if (expanded && provider != null) provider else "播放列表",
                            Modifier.weight(1f, fill = false), style = MaterialTheme.typography.labelLarge,
                            maxLines = 1, overflow = TextOverflow.Ellipsis)
                        val count = if (provider == null) source?.queue?.size ?: 0 else 0
                        if (count > 0) Text("· $count", style = MaterialTheme.typography.labelMedium, color = c.primary)
                        Icon(if (expanded) Icons.Rounded.KeyboardArrowDown else Icons.Rounded.KeyboardArrowUp,
                            null, Modifier.size(18.dp), tint = c.onSurfaceVariant)
                    }
                    // A small touch halo around the visible bar. Taps never open the drawer.
                    val grip = minOf(edge * .41f, 32.dp + 68.dp * fraction)
                    Box(Modifier.width(grip + 28.dp).height(if (expanded) 40.dp else 28.dp)
                        .semantics {
                            contentDescription = "播放列表拉手"
                            stateDescription = if (expanded) "已展开" else "已收起"
                            if (expanded) collapse { motion.settle(false); true }
                            else expand { motion.settle(true); true }
                        }
                        .draggable(dragState, Orientation.Vertical,
                            onDragStarted = { motion.begin() }, onDragStopped = { motion.release(it) }),
                        contentAlignment = Alignment.TopCenter) {
                        Box(Modifier.padding(top = 9.dp).size(grip, 5.dp)
                            .graphicsLayer { scaleX = motion.bounce.value }
                            .background(c.onSurfaceVariant.copy(alpha = .54f), CircleShape))
                    }
                    if (expanded && onRefresh != null && source?.launcherId == "launch:local") {
                        IconButton(onClick = onRefresh, enabled = !refreshing,
                            modifier = Modifier.align(Alignment.CenterEnd).size(44.dp)) {
                            if (refreshing) CircularProgressIndicator(Modifier.size(17.dp), strokeWidth = 2.dp)
                            else Icon(Icons.Rounded.Refresh, "刷新本地音乐", Modifier.size(20.dp))
                        }
                    }
                }
                if (fraction > 0f) key(source?.id) {
                    if (source != null && provider != null && library != null) {
                        if (motion.opened && library.belongsTo(source)) LibraryContents(library, edge)
                    } else QueueContents(source, onPlay, refreshing)
                }
            }
        }
    }
}

@Composable
private fun QueueContents(source: Source?, onPlay: (Source, QueueItem) -> Unit, refreshing: Boolean) {
    val c = MaterialTheme.colorScheme
    val items = source?.queue.orEmpty()
    val current = items.indexOfFirst { it.current }
    val state = rememberLazyListState(initialFirstVisibleItemIndex = (current - 1).coerceAtLeast(0))
    LazyColumn(Modifier.fillMaxSize(), state = state,
        contentPadding = PaddingValues(start = 8.dp, end = 8.dp, bottom = 12.dp),
        verticalArrangement = Arrangement.spacedBy(3.dp)) {
        if (items.isEmpty()) {
            if (source?.title != null && !source.isLaunchTarget) item {
                QueueRow(source.title, source.artist, 1, true, onPlay = null)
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
                QueueRow(item.title, item.artist, index + 1, item.current,
                    onPlay = if (refreshing) null else ({ onPlay(source, item) }))
            }
        }
    }
}

@Composable
private fun LibraryContents(library: LibraryBrowser, edge: Dp) {
    val page = library.page
    val c = MaterialTheme.colorScheme
    val queueState = rememberLazyListState()
    val foldersState = rememberLazyListState()
    val tracksState = key(page.playlist?.id) { rememberLazyListState() }
    val state = when (page.view) {
        LibraryView.Queue -> queueState
        LibraryView.Playlists -> foldersState
        LibraryView.Tracks -> tracksState
    }
    val playing = page.loading == LibraryAction.Play
    BackHandler(enabled = page.view == LibraryView.Tracks && !playing) { library.back() }
    LaunchedEffect(page.error, page.loading) {
        if (page.error != null || page.loading == LibraryAction.Queue || page.loading == LibraryAction.Playlists) {
            state.scrollToItem(0)
        }
    }
    Row(Modifier.fillMaxWidth().padding(horizontal = 6.dp).height(40.dp),
        verticalAlignment = Alignment.CenterVertically) {
        if (page.view == LibraryView.Tracks) {
            IconButton(onClick = library::back, enabled = !playing, modifier = Modifier.size(36.dp)) {
                Icon(Icons.AutoMirrored.Rounded.ArrowBack, "返回歌单", Modifier.size(19.dp))
            }
            Text(page.playlist?.title.orEmpty(), Modifier.weight(1f), style = MaterialTheme.typography.titleSmall,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        } else {
            Row(Modifier.weight(1f).height(36.dp).background(c.surfaceContainer, CircleShape).padding(2.dp)) {
                for (view in listOf(LibraryView.Queue, LibraryView.Playlists)) {
                    val active = page.view == view
                    Box(Modifier.weight(1f).fillMaxHeight().clip(CircleShape)
                        .then(if (active) Modifier.background(c.primaryContainer) else Modifier)
                        .semantics { selected = active }
                        .clickable(enabled = !playing, role = Role.Tab) {
                            if (!active) library.switch(view)
                        }, contentAlignment = Alignment.Center) {
                        val roomy = edge >= 244.dp && LocalDensity.current.fontScale <= 1.25f
                        val label = if (view == LibraryView.Queue) {
                            if (roomy) "当前队列" else "队列"
                        } else if (roomy) "我的歌单" else "歌单"
                        Text(label, maxLines = 1,
                            style = MaterialTheme.typography.labelLarge, overflow = TextOverflow.Ellipsis,
                            color = if (active) c.onPrimaryContainer else c.onSurfaceVariant)
                    }
                }
            }
        }
        IconButton(onClick = library::refresh, enabled = page.loading == null, modifier = Modifier.size(36.dp)) {
            if (page.loading != null) CircularProgressIndicator(Modifier.size(17.dp), strokeWidth = 2.dp)
            else Icon(Icons.Rounded.Refresh, "刷新列表", Modifier.size(20.dp))
        }
    }
    val folders = page.view == LibraryView.Playlists
    val message = when {
        page.error != null -> page.error
        page.loading != null && page.items.isEmpty() -> "正在读取…"
        page.items.isEmpty() -> {
            val empty = when (page.view) {
                LibraryView.Queue -> "当前队列为空。"
                LibraryView.Playlists -> "账号中暂无可用歌单。"
                LibraryView.Tracks -> "这张歌单中暂无可用歌曲。"
            }
            listOfNotNull(empty, page.hint).joinToString("\n")
        }
        page.hint != null -> page.hint
        page.items.none { it.canPlay || it.canOpen } -> "播放器仅允许查看，暂不支持点播。"
        else -> null
    }
    LazyColumn(Modifier.fillMaxSize(), state = state,
        contentPadding = PaddingValues(start = 8.dp, end = 8.dp, top = 6.dp, bottom = 12.dp),
        verticalArrangement = Arrangement.spacedBy(3.dp)) {
        if (message != null) item {
            Column(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 6.dp)) {
                Text(message, Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                    style = MaterialTheme.typography.bodySmall,
                    color = if (page.error != null) c.error else c.onSurfaceVariant)
                if (page.error != null) TextButton(onClick = library::refresh) { Text("重新加载") }
            }
        }
        itemsIndexed(page.items) { index, entry ->
            val open = folders && entry.canOpen
            val play = entry.canPlay && page.loading == null
            QueueRow(entry.title, entry.artist, index + 1, entry.current, folders, open,
                narrow = edge < 256.dp, directPlay = if (open && play) ({ library.play(entry) }) else null,
                onPlay = when {
                    open && page.loading == null -> ({ library.open(entry) })
                    play -> ({ library.play(entry) })
                    else -> null
                })
        }
        if (page.more != null) item {
            TextButton(onClick = library::more, enabled = page.loading == null,
                modifier = Modifier.fillMaxWidth()) {
                Text(if (page.loading == LibraryAction.More) "正在加载…" else "加载更多")
            }
        }
    }
}

@Composable
private fun QueueRow(
    title: String, artist: String?, number: Int, current: Boolean,
    playlist: Boolean = false, canOpen: Boolean = false, narrow: Boolean = false, directPlay: (() -> Unit)? = null,
    onPlay: (() -> Unit)?
) {
    val c = MaterialTheme.colorScheme
    val active = if (current) Modifier.background(c.primaryContainer) else Modifier
    val play = if (onPlay != null) Modifier.clickable(role = Role.Button,
        onClickLabel = if (canOpen) "查看歌单" else "播放", onClick = onPlay)
        else Modifier
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(13.dp)).then(active).then(play)
        .heightIn(min = 50.dp).padding(horizontal = if (narrow) 4.dp else 10.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        if (!narrow || !playlist) Box(Modifier.widthIn(min = 20.dp), contentAlignment = Alignment.Center) {
            if (playlist) Icon(Icons.AutoMirrored.Rounded.QueueMusic, null, Modifier.size(19.dp), tint = c.primary)
            else if (current) Icon(Icons.Rounded.GraphicEq, "当前曲目", Modifier.size(19.dp), tint = c.primary)
            else Text(number.toString(), style = MaterialTheme.typography.labelSmall, color = c.onSurfaceVariant)
        }
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyMedium, maxLines = if (narrow) 2 else 1,
                overflow = TextOverflow.Ellipsis, fontWeight = FontWeight.Medium,
                color = if (current) c.onPrimaryContainer else c.onSurface)
            if (!artist.isNullOrBlank()) Text(artist, style = MaterialTheme.typography.bodySmall,
                color = if (current) c.onPrimaryContainer else c.onSurfaceVariant,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        if (directPlay != null) {
            IconButton(onClick = directPlay, modifier = Modifier.size(36.dp)) {
                Icon(Icons.Rounded.PlayArrow, "播放歌单 $title", tint = c.primary)
            }
        } else if (canOpen) {
            Icon(Icons.AutoMirrored.Rounded.KeyboardArrowRight, null, Modifier.size(18.dp), tint = c.onSurfaceVariant)
        } else if (playlist && onPlay != null) {
            Icon(Icons.Rounded.PlayArrow, null, Modifier.size(18.dp), tint = c.primary)
        }
    }
}
