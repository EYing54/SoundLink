# SoundLink

[![License: AGPL v3](https://img.shields.io/badge/License-AGPL_v3-blue.svg)](LICENSE)

用 Android 手机控制同一局域网内 Windows 电脑的播放和总音量。音频始终在电脑播放，手机无需登录云端账号。Windows 窗口只负责设备管理、连接与设置，后台通过系统媒体会话执行手机发来的指令。

**0.4.2 测试版**　[安装与使用](docs/QUICKSTART.md) · [协议和安全边界](docs/PROTOCOL.md) · [验证及限制](docs/TESTS.md)

## 下载

**[下载最新版](https://github.com/EYing54/SoundLink/releases/latest)**　·　[全部版本与更新记录](https://github.com/EYing54/SoundLink/releases)

展开版本下的 **Assets**，按设备下载。首次发布成功后才会出现安装包，实际可下载的版本以 Releases 页面为准。

| 设备 | 下载文件 |
| --- | --- |
| Android 8.0 及以上 | `SoundLink-Android-debug.apk` |
| Windows x64 安装版 | `SoundLink-Windows-x64-Setup.exe` |
| Windows x64 便携版 | `SoundLink-Windows-x64.zip`，完整解压后运行 |

发布页的 `SHA256SUMS.txt` 列出了上表三个文件的校验值。需要源码时，可下载 GitHub 自动生成的 **Source code** 压缩包。

## 使用

1. 在电脑安装 Windows x64 版，或完整解压便携包并运行 `SoundLink.exe`。确认设置中的“允许手机连接”已打开。
2. 在手机安装 APK，打开 SoundLink，点选搜索到的电脑。核对双端显示的指纹，在 15 秒内把电脑独立窗口里的六位 PIN 输入手机。建议两端同时升级。
3. 打开音乐或视频，滑动音源栏切换控制目标。切换时默认保持原音源的播放状态。要联动播放，可在手机设置中打开“切换音源后自动播放”。
4. 在电脑设置的“播放列表与授权”中连接 [Spotify 或 YouTube Music](docs/QUICKSTART.md#连接播放器)。手机切到对应音源，按住底部横杠向上拖出抽屉，在“当前队列”和“我的歌单”间切换。手机无需输入音乐账号或开发者凭据。

Android 8.0 及以上，Windows 10 2004 及以上 x64。两台设备需能互相访问，路由器的客户端隔离可能影响连接。生成的 Windows 安装程序目前未做代码签名，APK 使用调试签名。

## 0.4.2 更新

- 手机开启“自动连接上次的电脑”时，短暂切到后台最多保留连接 15 秒。返回后先同步播放状态，再恢复操作。
- 音源栏的高亮表示当前控制目标。正在播放的音源名称前显示动态波形，暂停后波形消失。切换时是否自动播放仍由原设置决定。
- 手动输入已配对电脑的新地址时，手机核对证书指纹并尝试用已有授权重连。
- 两端都支持时，本地音乐队列没有变化的进度更新只传播放状态，省去重复的曲目列表。

## 0.4.1 更新

- 播放页的歌名与封面等宽，三个播放键向上移动，按下收缩、松手回弹。暂停时播放键为圆角方形，播放时为圆形。左上角的电脑菜单从原位展开，向下推开播放页。
- 播放列表略宽于封面，顶部最高到屏幕可用高度的约 57%。只有从横杠起手上拖才能拉开。横杠随拖动变长，到位后回弹。启动后直接显示主界面，尚未配对时自动展开设备菜单。
- 音源切换确认前暂时锁定旧播放器的操作。播放队列在换曲后自动刷新。浏览歌单时，加载缓慢的查询不会挡住暂停、音量和取消配对。本地音乐支持播放中刷新。
- 分别管理三个授权的生命周期。在电脑上清除凭据失败时可重试。手机撤销配对优先尝试当前已验证地址，等待期间仍可连接其他电脑。

## 播放列表与授权

- Spotify 通过 Web API 获取活跃电脑的播放队列和账号歌单，支持翻页、按歌单位置点播与整张歌单播放。需自备 Spotify 开发者应用 Client ID。播放控制需要 Premium。
- YouTube Music 通过桌面版 API Server 读取和控制已加载队列。另可授权 Google 只读访问，浏览同一 YouTube 频道的自建歌单，通过桌面插件播放其中的单曲。
- 两项浏览器登录均由电脑发起，使用 PKCE 和本机回调。授权材料按当前 Windows 用户加密保存。歌单只按需返回给请求它的已配对手机。

## 其他功能

- 加高音源栏，名称按焦点平滑放大、变色，点击切换使用 260 毫秒过渡。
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
cd dist/0.4.2 && sha256sum -c SHA256SUMS.txt
```

构建完成后，两端安装包分别保存在 `dist/0.4.2/Installers/Android/` 和 `dist/0.4.2/Installers/Windows/`。Git 仓库只包含源码、文档、构建脚本和测试，不包含安装包、设备身份、用户配对记录或签名密钥。

单独构建时可使用以下命令。

```bash
dotnet publish windows/SoundLink/SoundLink.csproj -c Release -r win-x64 --self-contained true
(cd android && bash gradlew :app:assembleDebug :app:testDebugUnitTest :app:lintDebug)
```

Android APK 位于 `android/app/build/outputs/apk/debug/app-debug.apk`。Windows 下可在 Android 工程目录用 `.\gradlew.bat` 调用 Gradle。

## 发布新版本

维护者将两端版本号和打包脚本更新到同一版本，递增 Android 的 `versionCode`，把改动提交到 `main`。打开 [Publish SoundLink](https://github.com/EYing54/SoundLink/actions/workflows/release.yml)，点 **Run workflow** 并选择 `main`。也可以推送同版本的标签，例如 `v0.4.2`。两种方式任选其一。

工作流通过测试和校验后，会在 Releases 中创建对应版本并上传安装包、便携版、源码包和校验文件。普通代码提交不会触发发布。每次云端构建使用临时 Android 调试签名，可能无法直接覆盖安装旧版。

## 开源协议

SoundLink 采用 [GNU Affero General Public License 第 3 版（AGPL v3）](LICENSE)。第三方依赖保留各自的许可证和版权声明。
