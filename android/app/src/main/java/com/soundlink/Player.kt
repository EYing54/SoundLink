package com.soundlink

import android.os.Build
import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.foundation.interaction.PressInteraction
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.layout.layout
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.semantics.stateDescription
import kotlinx.coroutines.flow.collectLatest
import kotlin.math.hypot
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.VolumeDown
import androidx.compose.material.icons.automirrored.rounded.VolumeOff
import androidx.compose.material.icons.automirrored.rounded.VolumeUp
import androidx.compose.material.icons.rounded.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.FilterQuality
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import kotlin.math.roundToInt
import kotlin.math.roundToLong

@Composable
internal fun Player(vm: RemoteViewModel) {
    val media = vm.media
    val source = media?.current
    // A brief return keeps the last cover and layout while controls resync.
    val offline = media == null
    val roomyText = LocalDensity.current.fontScale > 1.2f
    BoxWithConstraints(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        val wide = maxWidth >= 630.dp && maxWidth > maxHeight
        val h = maxHeight
        val compact = h < 680.dp || roomyText
        val padding = if (maxWidth < 360.dp) 18.dp else 24.dp
        val width = minOf(maxWidth, if (wide) 1056.dp else 580.dp)
        val available = width - padding * 2
        val reserve = if (offline) 265.dp else if (compact) 408.dp else 470.dp
        val previousEdge = if (wide) minOf((available - 32.dp) * .475f, (h - 164.dp).coerceIn(136.dp, 430.dp))
            else minOf(available, (h - reserve).coerceIn(if (compact) 144.dp else 205.dp, 456.dp))
        // Apply the 10% reduction after constraining the cover to the actual screen width.
        val edge = (previousEdge * .90f).coerceAtLeast(1.dp)
        val bottom = if (offline) 12.dp else DrawerPeek + DrawerMargin + 4.dp
        val scroll = rememberScrollState()
        val expanded = vm.panel == Panel.Devices
        val bodyHeight = (h - 48.dp).coerceAtLeast(1.dp)
        PlaylistDrawer(vm.connection == Connection.Connected && !expanded && !vm.switchPending, drawerWidth(edge, width),
            h, source, vm::playQueue, vm.library, vm::refreshLocal, vm.refreshingLocal,
            drawerSession = vm.drawerSession) {
            Column(Modifier.fillMaxSize().clipToBounds(), horizontalAlignment = Alignment.CenterHorizontally) {
                DeviceBar(vm, expanded, width, padding, h)
                // Keep the resting geometry while the menu pushes the whole player down.
                Box(Modifier.weight(1f).fillMaxWidth().clipToBounds()
                    .wrapContentHeight(Alignment.Top, unbounded = true).height(bodyHeight),
                    contentAlignment = Alignment.TopCenter) {
                    Column(
                        Modifier.width(width).padding(bottom = bottom)
                            .verticalScroll(scroll)
                            .heightIn(min = (bodyHeight - bottom).coerceAtLeast(1.dp))
                            .padding(horizontal = padding),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = if (wide) Arrangement.Center else Arrangement.SpaceEvenly
                    ) {
                        if (wide) {
                            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(32.dp),
                                verticalAlignment = Alignment.CenterVertically) {
                                Column(Modifier.weight(.95f), horizontalAlignment = Alignment.CenterHorizontally) {
                                    TrackName(source, offline, compact, edge)
                                    Artwork(vm.artwork, source, edge)
                                }
                                Column(Modifier.weight(1.05f), horizontalAlignment = Alignment.CenterHorizontally) {
                                    Controls(vm, media, compact)
                                }
                            }
                        } else {
                            TrackName(source, offline, compact, edge)
                            Artwork(vm.artwork, source, edge)
                            Controls(vm, media, compact)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun DeviceBar(vm: RemoteViewModel, expanded: Boolean, width: Dp, padding: Dp, viewport: Dp) {
    val c = MaterialTheme.colorScheme
    val label = when (vm.connection) {
        Connection.Connected -> vm.pc?.name ?: "已连接"
        Connection.Connecting -> if (vm.media == null) "正在连接" else "正在同步"
        Connection.Searching -> "正在重连"
        Connection.Pairing -> "正在配对"
        Connection.Offline -> "选择电脑"
    }
    val reveal by animateFloatAsState(if (expanded) 1f else 0f,
        tween(if (expanded) 380 else 265, easing = FastOutSlowInEasing), label = "设备菜单展开")
    var anchorWidth by remember { mutableIntStateOf(0) }
    BackHandler(expanded) { vm.open(null) }
    Column(Modifier.width(width).padding(horizontal = padding)
        .drawBehind {
            val inset = 4.dp.toPx() * (1f - reveal)
            val chipWidth = anchorWidth.toFloat().coerceAtMost(size.width)
            val w = chipWidth + (size.width - chipWidth) * (reveal * 1.65f).coerceAtMost(1f)
            val r = 21.dp.toPx()
            drawRoundRect(c.surfaceContainerHigh, Offset(0f, inset), Size(w, size.height - inset * 2),
                CornerRadius(r))
        }) {
        Row(Modifier.fillMaxWidth().height(48.dp), horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.weight(1f)) {
                TextButton(
                    onClick = { vm.open(if (expanded) null else Panel.Devices) },
                    modifier = Modifier.onSizeChanged { anchorWidth = it.width }
                        .semantics { stateDescription = if (expanded) "设备菜单已展开" else "设备菜单已收起" },
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                    colors = ButtonDefaults.textButtonColors(contentColor = c.onSurfaceVariant)
                ) {
                    Icon(Icons.Rounded.Computer, null, Modifier.size(17.dp))
                    Spacer(Modifier.width(7.dp))
                    Text(label, style = MaterialTheme.typography.labelLarge,
                        modifier = Modifier.weight(1f, fill = false), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Spacer(Modifier.width(5.dp))
                    Icon(Icons.Rounded.ExpandMore, if (expanded) "收起设备菜单" else "连接电脑",
                        Modifier.size(17.dp).graphicsLayer { rotationZ = 180f * reveal })
                }
            }
            IconButton(onClick = { vm.open(Panel.Settings) }) {
                Icon(Icons.Rounded.Settings, "设置", tint = c.onSurface)
            }
        }
        if (expanded || reveal > 0f) {
            // The menu is measured at full size. Animate its occupied height
            // while a radial mask grows out from the original device chip.
            Column(Modifier.fillMaxWidth().clipToBounds().layout { measurable, constraints ->
                val full = measurable.measure(constraints.copy(minHeight = 0))
                layout(full.width, (full.height * reveal).roundToInt()) { full.placeRelative(0, 0) }
            }.drawWithContent {
                val center = Offset(anchorWidth / 2f, -24.dp.toPx())
                val radius = anchorWidth / 2f + hypot(size.width, size.height) * reveal
                val mask = Path().apply { addOval(Rect(center, radius)) }
                clipPath(mask) { this@drawWithContent.drawContent() }
            }.heightIn(max = (viewport * .70f).coerceIn(120.dp, 560.dp))
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 14.dp).padding(bottom = 10.dp)) {
                Devices(vm)
            }
        }
    }
}

@Composable
private fun TrackName(source: Source?, offline: Boolean, compact: Boolean, edge: Dp) {
    val title = when {
        offline -> "SoundLink"
        source == null -> "等待播放"
        else -> source.title ?: source.app
    }
    val subtitle = when {
        offline -> "通过局域网控制电脑播放"
        source == null -> "在电脑上播放音乐或视频"
        else -> source.artist ?: source.app.takeIf { it != title }
    }
    Column(Modifier.width(edge).padding(top = if (compact) 2.dp else 6.dp, bottom = if (compact) 5.dp else 10.dp)) {
        Text(title, maxLines = if (compact) 1 else 2, overflow = TextOverflow.Ellipsis,
            color = MaterialTheme.colorScheme.onSurface, fontWeight = FontWeight.SemiBold,
            style = if (compact) MaterialTheme.typography.headlineSmall else MaterialTheme.typography.headlineMedium)
        if (subtitle != null) {
            Spacer(Modifier.height(3.dp))
            Text(subtitle, color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

private data class ArtworkFrame(val bitmap: ImageBitmap?, val icon: String?, val empty: Boolean)

@Composable
private fun Artwork(bitmap: ImageBitmap?, source: Source?, edge: Dp) {
    val c = MaterialTheme.colorScheme
    val curve = RoundedCornerShape(if (edge < 200.dp) 24.dp else 32.dp)
    Box(Modifier.width(edge).aspectRatio(1f).clip(curve)
        .background(Brush.linearGradient(listOf(c.primaryContainer, c.secondaryContainer))),
        contentAlignment = Alignment.Center) {
        AnimatedContent(
            targetState = ArtworkFrame(bitmap, source?.takeIf { it.isIcon }?.app, source == null),
            transitionSpec = {
                (fadeIn(tween(250)) + scaleIn(tween(270), initialScale = .982f)) togetherWith
                    fadeOut(tween(150))
            },
            contentAlignment = Alignment.Center,
            label = "封面过渡"
        ) { frame -> CoverLayer(frame) }
    }
}

@Composable
private fun CoverLayer(frame: ArtworkFrame) {
    val c = MaterialTheme.colorScheme
    val bitmap = frame.bitmap
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        if (bitmap == null || frame.icon != null) {
            // A quiet record motif also fills the empty state when no player has registered.
            Canvas(Modifier.fillMaxSize()) {
                val r = size.minDimension / 2
                drawCircle(c.primary.copy(alpha = .06f), r * .83f)
                repeat(6) { i ->
                    drawCircle(c.primary.copy(alpha = .09f), r * (.58f + i * .043f),
                        style = Stroke(width = 1.dp.toPx()))
                }
                drawCircle(c.surface.copy(alpha = .76f), r * .48f)
                drawCircle(c.primary.copy(alpha = .07f), r * .35f,
                    center = Offset(r * .08f, r * 1.94f))
            }
        }
        when {
            bitmap == null -> Icon(
                if (frame.empty) Icons.Rounded.GraphicEq else Icons.Rounded.MusicNote,
                if (frame.empty) null else "无可用封面",
                Modifier.fillMaxSize(.26f), tint = c.primary
            )
            frame.icon != null -> Image(bitmap, frame.icon + " 图标",
                Modifier.fillMaxSize(.33f), contentScale = ContentScale.Fit)
            else -> {
                if (bitmap.width != bitmap.height && Build.VERSION.SDK_INT >= 31) {
                    Image(bitmap, null, Modifier.fillMaxSize().blur(26.dp),
                        contentScale = ContentScale.Crop, alpha = .65f)
                }
                Image(bitmap, "当前媒体封面", Modifier.fillMaxSize(), contentScale = ContentScale.Fit,
                    filterQuality = FilterQuality.High)
            }
        }
    }
}

@Composable
private fun Controls(vm: RemoteViewModel, media: MediaState?, compact: Boolean) {
    if (media == null) {
        Offline(vm)
        return
    }
    val source = media.current
    val space = if (compact) 3.dp else 10.dp
    val synced = vm.connection == Connection.Connected
    val locked = !synced || vm.switchPending || vm.refreshingLocal
    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(space)) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            key(media.epoch, source?.id, source?.mediaId, locked) {
                Progress(source, media.receivedAt, vm::seek, locked)
            }
            Transport(source, vm::playback, compact, locked)
        }
        SourceDial(media.sources, media.selected, vm.pendingSourceId, synced, vm::changeSource)
        key(media.epoch) { OutputVolume(media.volume, media.volumeEpoch, synced, vm::volume) }
    }
}

@Composable
private fun Offline(vm: RemoteViewModel) {
    val busy = vm.connection != Connection.Offline
    val pc = vm.pc?.name.orEmpty()
    val detail = when (vm.connection) {
        Connection.Searching -> "正在重新查找 " + pc
        Connection.Pairing -> "正在验证配对码"
        Connection.Connecting -> "正在连接 " + pc
        else -> vm.connectionError ?: if (vm.saved.isEmpty()) "让手机和电脑接入同一局域网" else "尚未连接电脑"
    }
    Column(Modifier.fillMaxWidth().padding(vertical = 12.dp),
        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Text(detail, color = MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
        Button(onClick = { vm.open(Panel.Devices) }, modifier = Modifier.heightIn(min = 52.dp)) {
            if (busy) {
                CircularProgressIndicator(Modifier.size(18.dp), color = MaterialTheme.colorScheme.onPrimary,
                    strokeWidth = 2.dp)
            } else Icon(Icons.Rounded.Devices, null, Modifier.size(20.dp))
            Spacer(Modifier.width(9.dp))
            Text(if (busy) "选择其他电脑" else "连接电脑")
        }
        if (busy) TextButton(onClick = vm::disconnect) { Text("停止连接") }
    }
}

@Composable
internal fun Transport(source: Source?, onTap: (Source, String) -> Unit, compact: Boolean, locked: Boolean = false) {
    val haptics = LocalHapticFeedback.current
    fun perform(action: String) {
        if (source == null || locked) return
        haptics.performHapticFeedback(HapticFeedbackType.VirtualKey)
        onTap(source, action)
    }
    val playing = source?.playing == true
    val enabled = if (playing) source?.canPause == true else source?.canPlay == true
    val side = if (compact) 66.dp else 80.dp
    val radius by animateDpAsState(if (playing) side / 2 else side * .22f, tween(240), label = "播放按钮形状")
    val c = MaterialTheme.colorScheme
    val color by animateColorAsState(if (playing) c.primaryContainer else c.primary, label = "播放按钮颜色")
    Row(horizontalArrangement = Arrangement.spacedBy(if (compact) 18.dp else 26.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Skip(Icons.Rounded.SkipPrevious, "上一曲", !locked && source?.canPrevious == true, compact) { perform("previous") }
        val interaction = remember { MutableInteractionSource() }
        FilledIconButton(
            onClick = { perform(if (playing) "pause" else "play") }, interactionSource = interaction,
            modifier = Modifier.size(side).jelly(interaction),
            enabled = !locked && enabled, shape = RoundedCornerShape(radius),
            colors = IconButtonDefaults.filledIconButtonColors(
                containerColor = color, contentColor = if (playing) c.onPrimaryContainer else c.onPrimary
            )
        ) {
            AnimatedContent(playing, label = "播放状态", transitionSpec = {
                (fadeIn(tween(140, 55)) + scaleIn(tween(180), initialScale = .76f)) togetherWith
                    (fadeOut(tween(95)) + scaleOut(tween(110), targetScale = .8f))
            }) {
                Icon(if (it) Icons.Rounded.Pause else Icons.Rounded.PlayArrow,
                    if (it) "暂停" else "播放", Modifier.size(if (compact) 34.dp else 40.dp))
            }
        }
        Skip(Icons.Rounded.SkipNext, "下一曲", !locked && source?.canNext == true, compact) { perform("next") }
    }
}

@Composable
private fun Modifier.jelly(interaction: MutableInteractionSource): Modifier {
    val compression = remember(interaction) { Animatable(0f) }
    LaunchedEffect(interaction) {
        interaction.interactions.collectLatest { event ->
            when (event) {
                is PressInteraction.Press -> compression.animateTo(1f, tween(95))
                is PressInteraction.Release -> {
                    // Even a very short tap gets a visible compression frame.
                    if (compression.value < .64f) compression.snapTo(.64f)
                    compression.animateTo(0f, spring(dampingRatio = .39f, stiffness = 555f))
                }
                is PressInteraction.Cancel -> compression.animateTo(0f, tween(125))
            }
        }
    }
    return graphicsLayer {
        scaleX = 1f - compression.value * .085f
        scaleY = 1f - compression.value * .135f
    }
}

@Composable
private fun Skip(icon: ImageVector, label: String, enabled: Boolean, compact: Boolean, onClick: () -> Unit) {
    val interaction = remember { MutableInteractionSource() }
    val c = MaterialTheme.colorScheme
    FilledIconButton(onClick, Modifier.size(if (compact) 48.dp else 56.dp).jelly(interaction),
        enabled = enabled, interactionSource = interaction,
        colors = IconButtonDefaults.filledIconButtonColors(containerColor = c.surfaceContainerHigh,
            contentColor = c.onSurfaceVariant)) {
        Icon(icon, label, Modifier.size(if (compact) 26.dp else 30.dp))
    }
}

internal fun timestamp(value: Long): String {
    val secs = value.coerceAtLeast(0L) / 1000
    val hours = secs / 3600
    val minutes = (secs / 60) % 60
    val prefix = if (hours > 0) hours.toString() + ":" + minutes.toString().padStart(2, '0') else minutes.toString()
    return prefix + ":" + (secs % 60).toString().padStart(2, '0')
}

@Composable
private fun Progress(source: Source?, at: Long, seek: (Source, Long) -> Unit, locked: Boolean) {
    val c = MaterialTheme.colorScheme
    if (source == null || !source.progressAvailable) {
        Box(Modifier.fillMaxWidth().height(60.dp), contentAlignment = Alignment.Center) {
            if (source != null) Text(if (source.isLaunchTarget) "点按音源名称打开播放器" else "此音源未提供播放进度",
                style = MaterialTheme.typography.bodySmall, color = c.onSurfaceVariant)
        }
        return
    }
    val duration = source.duration!!
    var estimate by remember { mutableLongStateOf(source.estimatedPosition(at)) }
    var drag by remember(source.canSeek) { mutableStateOf<Float?>(null) }
    var pending by remember { mutableStateOf<Long?>(null) }
    LaunchedEffect(at) {
        do {
            estimate = source.estimatedPosition(at)
            if (source.playing) delay(200L)
        } while (source.playing && estimate < duration)
    }
    LaunchedEffect(pending) {
        if (pending != null) { delay(1300L); pending = null }
    }
    val current = (drag?.let { (it * duration).roundToLong() } ?: pending ?: estimate).coerceIn(0L, duration)
    Column(Modifier.fillMaxWidth()) {
        if (source.canSeek) {
            Slider(
                value = current.toFloat() / duration, enabled = !locked,
                modifier = Modifier.fillMaxWidth().semantics { contentDescription = "播放进度" },
                onValueChange = { drag = it },
                onValueChangeFinished = {
                    drag?.let { value ->
                        val target = (value * duration).roundToLong()
                        pending = target
                        seek(source, target)
                    }
                    drag = null
                }
            )
        } else {
            Box(Modifier.fillMaxWidth().height(48.dp), contentAlignment = Alignment.Center) {
                LinearProgressIndicator(progress = { current.toFloat() / duration },
                    modifier = Modifier.fillMaxWidth())
            }
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            Text(timestamp(current), style = MaterialTheme.typography.labelMedium,
                color = if (drag == null) c.onSurfaceVariant else c.primary)
            if (!source.canSeek) Text("此音源不支持拖动", modifier = Modifier.weight(1f),
                textAlign = TextAlign.Center, style = MaterialTheme.typography.labelSmall,
                color = c.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(timestamp(duration), style = MaterialTheme.typography.labelMedium, color = c.onSurfaceVariant)
        }
    }
}

@Composable
internal fun OutputVolume(volume: Int, epoch: String?, enabled: Boolean = true, setVolume: (String, Int) -> Unit) {
    // Discard the old Slider, its active pointer and optimistic value together.
    key(epoch) {
        Volume(volume, enabled && epoch != null) { value -> epoch?.let { setVolume(it, value) } }
    }
    if (volume in 0..100 && epoch == null) {
        Text("调节音量需要更新手机和电脑两端的 SoundLink",
            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
private fun Volume(volume: Int, knownOutput: Boolean, setVolume: (Int) -> Unit) {
    val c = MaterialTheme.colorScheme
    val enabled = knownOutput && volume in 0..100
    var drag by remember(enabled) { mutableStateOf<Float?>(null) }
    var pending by remember(enabled) { mutableStateOf<Int?>(null) }
    LaunchedEffect(pending, volume) {
        if (pending != null && pending != volume) delay(1150L)
        pending = null
    }
    val shown = drag?.roundToInt() ?: pending ?: volume
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        val icon = when {
            !enabled || shown == 0 -> Icons.AutoMirrored.Rounded.VolumeOff
            shown < 50 -> Icons.AutoMirrored.Rounded.VolumeDown
            else -> Icons.AutoMirrored.Rounded.VolumeUp
        }
        Icon(icon, "电脑总音量", Modifier.size(23.dp), tint = c.onSurfaceVariant)
        Slider(
            value = drag ?: shown.coerceAtLeast(0).toFloat(),
            enabled = enabled, valueRange = 0f..100f,
            modifier = Modifier.weight(1f).semantics { contentDescription = "调节电脑总音量" },
            onValueChange = { drag = it },
            onValueChangeFinished = {
                drag?.let { pending = it.roundToInt(); setVolume(it.roundToInt()) }
                drag = null
            },
            colors = SliderDefaults.colors(thumbColor = c.secondary, activeTrackColor = c.secondary,
                inactiveTrackColor = c.surfaceContainerHighest)
        )
        Text(if (volume in 0..100) shown.toString() + "%" else "—",
            style = MaterialTheme.typography.labelLarge, color = c.onSurfaceVariant,
            modifier = Modifier.widthIn(min = 39.dp), maxLines = 1)
    }
}
