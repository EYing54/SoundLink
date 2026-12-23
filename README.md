# SoundLink

[![License: AGPL v3](https://img.shields.io/badge/License-AGPL_v3-blue.svg)](LICENSE)

用 Android 手机控制同一局域网内 Windows 电脑的播放和总音量。音频始终在电脑播放，手机无需登录云端账号。Windows 窗口只负责设备管理、连接与设置，后台通过系统媒体会话执行手机发来的指令。

**0.4.0 测试版**　[安装与使用](docs/QUICKSTART.md) · [协议和安全边界](docs/PROTOCOL.md) · [验证及限制](docs/TESTS.md)

## 使用

1. 在电脑安装 Windows x64 版，或完整解压便携包并运行 `SoundLink.exe`。确认设置中的“允许手机连接”已打开。
2. 在手机安装 APK，打开 SoundLink，点选搜索到的电脑。核对双端显示的指纹，在 15 秒内把电脑独立窗口里的六位 PIN 输入手机。建议两端同时升级。
3. 打开音乐或视频，滑动音源栏切换控制目标。切换时默认保持原音源的播放状态。要联动播放，可在手机设置中打开“切换音源后自动播放”。
4. 在电脑设置的“播放列表与授权”中连接 [Spotify 或 YouTube Music](docs/QUICKSTART.md#连接播放器)。手机切到对应音源，上滑打开抽屉，在“当前队列”和“我的歌单”间切换。手机无需输入音乐账号或开发者凭据。

Android 8.0 及以上，Windows 10 2004 及以上 x64。两台设备需能互相访问，路由器的客户端隔离可能影响连接。生成的 Windows 安装程序目前未做代码签名，APK 使用调试签名。

## 这一版的改动

- Spotify 通过 Web API 获取活跃电脑的播放队列和账号歌单，支持翻页、按歌单位置点播与整张歌单播放。需自备 Spotify 开发者应用 Client ID。播放控制需要 Premium。
- YouTube Music 通过桌面版 API Server 读取和控制已加载队列。另可授权 Google 只读访问，浏览同一 YouTube 频道的自建歌单，通过桌面插件播放其中的单曲。
- 两项浏览器登录均由电脑发起，使用 PKCE 和本机回调。授权材料按当前 Windows 用户加密保存。歌单只按需返回给请求它的已配对手机。

## 其他功能

- 播放页缩小封面并上移控制键。圆角抽屉与封面同宽，最大展开位置约为可用高度的 57%。音源名称按焦点平滑放大、变色，点击切换使用 260 毫秒过渡。启动动画时长 920 毫秒。
- 两端默认跟随系统颜色，另有紫藤、海蓝、松绿、琥珀、蔷薇、靛蓝、珊瑚、青瓷八色。Android 12 以下系统没有 Material 动态配色时使用紫藤。明暗模式单独设置。
- 电脑主界面标出已配对、在线和当前控制设备。可设置登录后自启动、启动后隐藏到托盘、点关闭后隐藏到托盘。支持手机发起配对、指纹核对、限次、到期失效和双端取消授权。
- 提升封面编码质量，长边上限由 640 提至 1280 像素。Chrome 会话在有明确可跳转范围、缺少能力标记时可尝试跳转，客户端按实际结果反馈。
- 本地音乐支持完整队列。外部音源的控制和最近歌单恢复取决于软件本身，详见[软件兼容表](docs/QUICKSTART.md#软件兼容表)。

## 项目结构

| 路径 | 内容 |
| --- | --- |
| `android/` | Kotlin、Jetpack Compose Material 3、Android NSD、OkHttp、Android Keystore |
| `windows/SoundLink/` | .NET 10 WPF、Kestrel、GSMTC、Core Audio、Providers 播放列表服务与本地音乐播放器 |
| `tests/` | 媒体、音量、桌面策略、协议、双端环回通信和界面测试 |
| `scripts/` | 构建、验证、Windows NSIS 安装包及源码归档脚本 |

## 从源码构建

准备 Bash、Python 3.9+、curl、sha256sum、.NET 10 SDK、JDK 21、Android SDK 35、Build Tools 35.0.0、Gradle 8.11.1 和 NSIS 3.11。设置 `ANDROID_HOME`、`GRADLE_HOME`，把 `dotnet`、`java`、`makensis` 加入 PATH。首次构建需要下载依赖。Android 的 JVM 目标为 17。Windows 使用 `net10.0-windows10.0.19041.0` 和 `win-x64`。

在干净的工作目录中执行以下命令。验证脚本运行测试、编译两端、校验 APK 并渲染模拟设备预览。打包脚本生成 Windows 安装程序、便携包、源码包和文件摘要。

```bash
bash scripts/verify.sh
python3 scripts/package.py
cd dist/0.4.0 && sha256sum -c SHA256SUMS.txt
```

`dist/0.4.0/Installers/Android/` 和 `dist/0.4.0/Installers/Windows/` 分别存放两端安装包。Git 仓库只包含源码、文档、构建脚本和测试，不包含安装包、设备身份、用户配对记录或签名密钥。

单独构建时可使用以下命令。

```bash
dotnet publish windows/SoundLink/SoundLink.csproj -c Release -r win-x64 --self-contained true
(cd android && bash gradlew :app:assembleDebug :app:testDebugUnitTest :app:lintDebug)
```

Android APK 位于 `android/app/build/outputs/apk/debug/app-debug.apk`。Windows 下可在 Android 工程目录用 `.\gradlew.bat` 调用 Gradle。

## 开源协议

SoundLink 采用 [GNU Affero General Public License 第 3 版（AGPL v3）](LICENSE)。第三方依赖保留各自的许可证和版权声明。
