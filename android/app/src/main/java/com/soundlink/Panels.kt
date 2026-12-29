package com.soundlink

import android.os.Build
import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.KeyboardArrowRight
import androidx.compose.material.icons.rounded.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.soundlink.transport.PcDevice

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun RemotePanel(vm: RemoteViewModel) {
    val panel = vm.panel ?: return
    if (panel == Panel.Devices) return // The player expands its own device header.
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    fun dismiss() = vm.open(if (panel == Panel.Pin) Panel.Devices else null)
    ModalBottomSheet(
        onDismissRequest = { vm.open(null) },
        sheetState = sheetState,
        containerColor = MaterialTheme.colorScheme.surfaceContainerLow
    ) {
        BackHandler(enabled = panel == Panel.Pin, onBack = ::dismiss)
        key(panel) {
            Column(Modifier.fillMaxWidth().imePadding().verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp).padding(bottom = 24.dp)) {
                Row(Modifier.fillMaxWidth().padding(bottom = 10.dp),
                    verticalAlignment = Alignment.CenterVertically) {
                    if (panel == Panel.Pin) {
                        IconButton(onClick = ::dismiss) { Icon(Icons.AutoMirrored.Rounded.ArrowBack, "返回设备列表") }
                    }
                    Text(when (panel) {
                        Panel.Settings -> "设置"
                        Panel.Devices -> "连接电脑"
                        Panel.Pin -> if (vm.pinDevice?.id?.isEmpty() == true) "连接电脑" else "配对电脑"
                    }, style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Medium,
                        modifier = Modifier.weight(1f))
                    IconButton(onClick = { vm.open(null) }) { Icon(Icons.Rounded.Close, "关闭") }
                }
                when (panel) {
                    Panel.Settings -> Settings(vm)
                    Panel.Devices -> Unit
                    Panel.Pin -> PairDevice(vm)
                }
            }
        }
    }
}

@Composable
private fun Section(label: String) {
    Text(label, Modifier.padding(top = 16.dp, bottom = 8.dp),
        style = MaterialTheme.typography.titleSmall,
        color = MaterialTheme.colorScheme.primary)
}

@Composable
private fun TileGroup(content: @Composable ColumnScope.() -> Unit) {
    Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(22.dp))
        .background(MaterialTheme.colorScheme.surfaceContainerLowest)
        .padding(vertical = 4.dp), content = content)
}

@Composable
private fun SettingRow(
    icon: ImageVector, title: String, detail: String, modifier: Modifier = Modifier,
    trailing: @Composable () -> Unit
) {
    val c = MaterialTheme.colorScheme
    Row(modifier.fillMaxWidth().padding(start = 14.dp, end = 10.dp, top = 12.dp, bottom = 12.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
        Icon(icon, null, Modifier.size(23.dp), tint = c.primary)
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.titleMedium)
            Text(detail, style = MaterialTheme.typography.bodySmall, color = c.onSurfaceVariant)
        }
        trailing()
    }
}

@Composable
private fun ToggleSetting(icon: ImageVector, title: String, detail: String, value: Boolean, onChange: (Boolean) -> Unit) {
    SettingRow(icon, title, detail, Modifier.toggleable(value = value, role = Role.Switch, onValueChange = onChange)) {
        Switch(checked = value, onCheckedChange = null)
    }
}

@Composable
private fun Settings(vm: RemoteViewModel) {
    val options = vm.options
    val c = MaterialTheme.colorScheme
    val pc = vm.pc
    val detail = when {
        vm.connection == Connection.Connected -> "已连接 · " + pc?.name.orEmpty()
        vm.saved.isEmpty() -> "添加一台 Windows 电脑"
        else -> "查看、连接或移除已配对的电脑"
    }
    Section("设备")
    TileGroup {
        SettingRow(Icons.Rounded.Computer, "管理电脑", detail,
            Modifier.clickable(role = Role.Button) { vm.open(Panel.Devices) }) {
            Icon(Icons.AutoMirrored.Rounded.KeyboardArrowRight, null)
        }
        ToggleSetting(Icons.Rounded.Sync, "自动连接上次的电脑",
            if (options.autoConnect) "切到后台保留连接 15 秒，超时后回到应用自动重连。"
            else "切到后台即断开，回到应用后手动连接。",
            options.autoConnect) { vm.update(options.copy(autoConnect = it)) }
    }
    Section("播放")
    TileGroup {
        ToggleSetting(Icons.Rounded.PlayArrow, "切换音源后自动播放",
            if (options.selectOnly) "原音源继续播放。切换后点播放键开始播放新音源。"
            else "切换时先暂停原音源，再播放新音源。",
            !options.selectOnly) { vm.update(options.copy(selectOnly = !it)) }
    }
    Section("常驻音源")
    TileGroup {
        val apps = vm.media?.launchers.orEmpty()
        val hint = when {
            vm.connection != Connection.Connected -> "连接电脑后，可选择常驻在音源栏的播放器。"
            apps.isEmpty() -> "电脑上未找到支持远程启动的播放器。浏览器需先在电脑上打开媒体。"
            else -> "选中的播放器会常驻音源栏。切换到尚未运行的播放器时，电脑会尝试将它打开。"
        }
        Text(hint, Modifier.padding(horizontal = 16.dp, vertical = 12.dp),
            style = MaterialTheme.typography.bodySmall, color = c.onSurfaceVariant)
        apps.forEach { app ->
            ToggleSetting(Icons.Rounded.MusicNote, app.app, app.hint, app.id in vm.pinned) {
                vm.setPinned(app.id, it)
            }
        }
    }
    Section("外观")
    TileGroup {
        Column(Modifier.padding(horizontal = 12.dp, vertical = 12.dp)) {
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                Appearance.entries.forEachIndexed { index, appearance ->
                    SegmentedButton(
                        shape = SegmentedButtonDefaults.itemShape(index = index, count = Appearance.entries.size),
                        selected = appearance == options.appearance,
                        onClick = { vm.update(options.copy(appearance = appearance)) },
                        icon = {}
                    ) {
                        Text(appearance.label, style = MaterialTheme.typography.labelLarge)
                    }
                }
            }
            Spacer(Modifier.height(12.dp))
            Column(Modifier.fillMaxWidth().selectableGroup()) {
                val dark = c.surface.luminance() < .5f
                val system = systemColors(dark)
                val automatic = options.palette == Palette.System
                Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp))
                    .selectable(selected = automatic, role = Role.RadioButton,
                        onClick = { vm.update(options.copy(palette = Palette.System)) })
                    .padding(vertical = 8.dp, horizontal = 8.dp),
                    verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Box(Modifier.size(36.dp).background(system.primary, CircleShape), contentAlignment = Alignment.Center) {
                        Icon(Icons.Rounded.Palette, null, Modifier.size(21.dp), tint = system.onPrimary)
                    }
                    Text(if (Build.VERSION.SDK_INT >= 31) "主题色跟随系统" else "跟随系统（默认紫藤）",
                        style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f))
                    RadioButton(selected = automatic, onClick = null)
                }
                Palette.entries.filterNot { it == Palette.System }.chunked(4).forEach { row ->
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly) {
                        row.forEach { palette ->
                            val selected = options.palette == palette
                            val tint = palette.swatch(dark)
                            Column(Modifier.weight(1f).clip(RoundedCornerShape(16.dp)).selectable(
                                selected = selected, role = Role.RadioButton,
                                onClick = { vm.update(options.copy(palette = palette)) }
                            ).padding(vertical = 7.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                                Box(Modifier.size(38.dp).background(tint, CircleShape), contentAlignment = Alignment.Center) {
                                    if (selected) Icon(Icons.Rounded.Check, null, tint = if (dark) Color.Black else Color.White)
                                }
                                Spacer(Modifier.height(5.dp))
                                Text(palette.label, style = MaterialTheme.typography.labelMedium,
                                    color = if (selected) c.primary else c.onSurfaceVariant)
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
internal fun Devices(vm: RemoteViewModel) {
    var manual by remember { mutableStateOf(false) }
    var toForget by remember { mutableStateOf<PcDevice?>(null) }
    val saved = vm.saved
    val seen = vm.nearby.distinctBy { it.id }
    val fresh = seen.filter { pc -> saved.none { it.id == pc.id } }
    val current = vm.pc
    val connected = vm.connection == Connection.Connected
    val c = MaterialTheme.colorScheme

    if (!connected) Text("请在同一局域网内打开电脑端 SoundLink。首次连接时，需在 15 秒内输入配对码。",
        style = MaterialTheme.typography.bodyMedium, color = c.onSurfaceVariant)
    if (current != null && !connected) {
        Row(Modifier.fillMaxWidth().padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            CircularProgressIndicator(Modifier.size(19.dp), strokeWidth = 2.dp)
            Text("正在连接 " + current.name, Modifier.weight(1f), maxLines = 2, overflow = TextOverflow.Ellipsis)
            TextButton(onClick = vm::disconnect) { Text("停止") }
        }
    }
    vm.connectionError?.let { Warning(it) }
    vm.forgetNotice?.let {
        Text(it, color = c.onSurfaceVariant, modifier = Modifier.padding(vertical = 6.dp)
            .semantics { liveRegion = LiveRegionMode.Polite }, style = MaterialTheme.typography.bodyMedium)
    }
    if (saved.isNotEmpty()) {
        Section("已配对")
        TileGroup {
            saved.forEach { old ->
                val latest = seen.firstOrNull { it.id == old.id }
                val active = connected && current?.id == old.id
                val device = if (active) current!! else latest ?: old
                val info = when {
                    active -> "已连接"
                    latest != null -> "可连接"
                    else -> "已保存"
                }
                SettingRow(if (active) Icons.Rounded.CastConnected else Icons.Rounded.Computer,
                    device.name, info + " · " + device.host,
                    Modifier.clickable(role = Role.Button) { vm.choose(device) }) {
                    IconButton(onClick = { toForget = device }) {
                        Icon(Icons.Rounded.LinkOff, "取消与 " + device.name + " 的配对", tint = c.onSurfaceVariant)
                    }
                }
                if (!active && vm.needsPairing == old.id) {
                    TextButton(onClick = { vm.requestPin(device) },
                        modifier = Modifier.align(Alignment.End).padding(end = 10.dp)) {
                        Text("重新配对")
                    }
                }
                if (active) {
                    TextButton(onClick = vm::disconnect,
                        colors = ButtonDefaults.textButtonColors(contentColor = c.error),
                        modifier = Modifier.align(Alignment.End).padding(end = 10.dp)) { Text("断开连接") }
                }
            }
        }
    }
    Row(Modifier.fillMaxWidth().padding(top = 12.dp), verticalAlignment = Alignment.CenterVertically) {
        Text("附近的新电脑", style = MaterialTheme.typography.titleSmall, color = c.primary,
            modifier = Modifier.weight(1f))
        if (vm.searching) CircularProgressIndicator(Modifier.size(17.dp), strokeWidth = 2.dp)
        TextButton(onClick = vm::scan) { Text("重新搜索") }
    }
    TileGroup {
        if (fresh.isEmpty()) {
            val noResults = if (vm.searching) "搜索附近的电脑…" else "未发现新电脑"
            Text(noResults, Modifier.padding(horizontal = 16.dp, vertical = 18.dp),
                style = MaterialTheme.typography.bodyMedium, color = c.onSurfaceVariant)
        }
        fresh.forEach { device ->
            SettingRow(Icons.Rounded.Computer, device.name, device.host,
                Modifier.clickable(role = Role.Button) { vm.choose(device) }) {
                Icon(Icons.AutoMirrored.Rounded.KeyboardArrowRight, null)
            }
        }
    }
    vm.discoveryError?.let { Warning(it) }
    if (!vm.searching && fresh.isEmpty() && vm.discoveryError == null) {
        Text("请检查电脑端接收开关、防火墙或路由器的设备隔离设置。",
            style = MaterialTheme.typography.bodySmall, color = c.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
    }
    TextButton(onClick = { manual = !manual }, modifier = Modifier.padding(top = 6.dp)) {
        Icon(Icons.Rounded.Lan, null, Modifier.size(19.dp))
        Spacer(Modifier.width(8.dp))
        Text(if (manual) "收起手动连接" else "手动输入 IP 地址")
    }
    AnimatedVisibility(visible = manual) { ManualAddress(vm::choose) }
    toForget?.let { pc ->
        AlertDialog(
            onDismissRequest = { toForget = null },
            title = { Text("取消配对？") },
            text = { Text("再次连接「" + pc.name + "」需要重新输入配对码。") },
            confirmButton = {
                TextButton(onClick = { vm.forget(pc); toForget = null }) {
                    Text("取消配对", color = c.error)
                }
            },
            dismissButton = { TextButton(onClick = { toForget = null }) { Text("保留") } }
        )
    }
}

@Composable
private fun ManualAddress(choose: (PcDevice) -> Unit) {
    var address by remember { mutableStateOf("") }
    var error by remember { mutableStateOf(false) }
    val focus = LocalFocusManager.current
    fun submit() {
        val pc = localPc(address)
        if (pc == null) error = true else {
            focus.clearFocus()
            choose(pc)
        }
    }
    Column {
        OutlinedTextField(
            value = address, onValueChange = { address = it.take(24); error = false },
            singleLine = true, label = { Text("电脑局域网 IPv4 地址") },
            placeholder = { Text("192.168.1.12") },
            supportingText = {
                Text(if (error) "请检查局域网 IP 地址及端口" else "默认端口为 42818，也可输入 IP:端口")
            },
            modifier = Modifier.fillMaxWidth(), isError = error,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Ascii, imeAction = ImeAction.Next),
            keyboardActions = KeyboardActions(onNext = { submit() })
        )
        Button(onClick = ::submit, enabled = address.isNotBlank(), modifier = Modifier.align(Alignment.End)) {
            Text("连接电脑")
        }
    }
}

@Composable
private fun PairDevice(vm: RemoteViewModel) {
    val device = vm.pinDevice
    val manual = device?.id?.isEmpty() == true
    val seconds = vm.pinSeconds
    val busy = vm.pinPending || vm.connection == Connection.Connecting
    val ready = !busy && seconds > 0
    val focus = LocalFocusManager.current
    val requester = remember { FocusRequester() }
    var pin by remember(device, ready) { mutableStateOf("") }
    val c = MaterialTheme.colorScheme
    LaunchedEffect(ready) {
        if (ready) requester.requestFocus() else focus.clearFocus()
    }
    fun submit() {
        if (pin.length == 6 && ready) {
            focus.clearFocus()
            vm.pair(pin)
            pin = ""
        }
    }
    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Box(Modifier.size(42.dp).background(c.primaryContainer, CircleShape), contentAlignment = Alignment.Center) {
                Icon(Icons.Rounded.Computer, null, Modifier.size(22.dp), tint = c.onPrimaryContainer)
            }
            Text((device ?: vm.pc)?.name.orEmpty(), style = MaterialTheme.typography.titleMedium,
                maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            if (seconds > 0) Text("${seconds} 秒", color = if (seconds < 5) c.error else c.primary,
                style = MaterialTheme.typography.titleMedium)
        }
        val pcId = device?.id.orEmpty().take(12).uppercase()
        val phoneId = vm.phoneFingerprint.take(6).uppercase()
        if (seconds > 0) {
            LinearProgressIndicator(progress = { (seconds / 15f).coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth())
            Text("核对电脑上的设备指纹，确认一致后输入配对码。",
                color = c.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium)
            Text(listOfNotNull(pcId.takeIf { it.isNotEmpty() }?.let { "电脑  $it" },
                phoneId.takeIf { it.isNotEmpty() }?.let { "手机  $it" }).joinToString("   ·   "),
                color = c.primary, style = MaterialTheme.typography.labelLarge)
            OutlinedTextField(
                value = pin,
                onValueChange = { text -> pin = text.filter { it in '0'..'9' }.take(6) },
                label = { Text("六位配对码") },
                textStyle = TextStyle(textAlign = TextAlign.Center, fontSize = 24.sp,
                    letterSpacing = 5.sp, fontWeight = FontWeight.SemiBold),
                visualTransformation = PasswordVisualTransformation(),
                enabled = ready, singleLine = true, modifier = Modifier.fillMaxWidth().focusRequester(requester),
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword, imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { submit() })
            )
        }
        vm.connectionError?.let { Warning(it) }
        Button(
            onClick = { if (ready) submit() else if (!busy && device != null) vm.requestPin(device) },
            enabled = !busy && device != null && (!ready || pin.length == 6),
            modifier = Modifier.fillMaxWidth().heightIn(min = 54.dp)
        ) {
            if (busy) {
                CircularProgressIndicator(Modifier.size(19.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(10.dp))
            }
            Text(when {
                busy && seconds > 0 -> "正在验证…"
                busy && manual -> "正在连接电脑…"
                busy -> "正在请求配对码…"
                ready -> "配对并连接"
                manual -> "重新连接"
                device != null && vm.needsPairing == device.id -> "重新配对"
                else -> "重新请求配对码"
            })
        }
    }
}

@Composable
private fun Warning(text: String) {
    Text(text, color = MaterialTheme.colorScheme.error,
        style = MaterialTheme.typography.bodyMedium,
        modifier = Modifier.padding(vertical = 8.dp).semantics { liveRegion = LiveRegionMode.Polite })
}
