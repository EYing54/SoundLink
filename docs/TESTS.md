# SoundLink 0.4.1 验证说明

## 复现

在隔离的 Linux 构建环境中使用 .NET SDK 10.0.405、JDK 21、Gradle 8.11.1、Android SDK 35、Build Tools 35.0.0 和 NSIS 3.11。构建步骤见 [README](../README.md)。

| 命令 | 检查范围 |
| --- | --- |
| `dotnet run --project tests/media -c Release` | 55 项媒体策略，含切换竞争、常驻音源、文件筛选、队列、恢复、封面、Chrome 时间线和撤销 |
| `dotnet run --project tests/desktop -c Release` | 23 项桌面策略，含登录启动路径、托盘选项、默认配色、旧版偏好、设备高亮和 PIN 倒计时 |
| `dotnet run --project tests/volume -c Release` | 12 项引擎集成，含默认输出切换、拒绝失效曲目、播放中刷新和外部会话消失后的本地队列恢复 |
| `dotnet run --project tests/protocol -c Release` | 23 项协议检查，含消息长度、错误输入、指令去重、图像大小、固定音源和队列标识 |
| `dotnet run --project tests/library -c Release` | 88 项 Google 本机回调、只读授权、分页、过期凭据、隐私和列表路由检查 |
| `dotnet run --project tests/spotify -c Release` | 71 项 Spotify 授权回调、刷新、设备核对、歌单点播、重复歌曲、受限内容和限流检查 |
| `dotnet run --project tests/youtube -c Release` | 16 项桌面插件授权、队列解析、选曲、插入、撤销和进程归属检查 |
| `bash tests/transport/run.sh` | 真实 TLS WebSocket 环回、Kotlin 与 C# 协议互通、手机请求配对、双端撤销、两种播放器路由和跨连接隔离 |
| `cd android && bash gradlew :app:testDebugUnitTest :app:assembleDebug :app:lintDebug` | 15 项 Android 单元测试、调试 APK 和 Lint |
| `bash tests/preview/run.sh` | 23 项 Android 模拟界面及交互测试。详见[手势测试](../tests/preview/README.md) |

## 0.4.1 的验证范围

- Spotify 和 Google 测试使用实际本机 HTTP 回调和模拟浏览器，外部 OAuth、播放器和云端 HTTP 均使用测试响应。未访问用户账号。WSS 环回测试采用真实桌面路由、手机编码和解析，使用模拟播放器。测试不会验证真实账号、设备名称、插件版本、云端权限或配额。
- 通信测试使用临时证书、JVM 测试密钥和生产握手代码。验证错误证书拒绝、带浏览器 Origin 的升级拒绝、独占配对弹窗请求、真实等待 15 秒超时、错误 PIN、拒绝、60 秒窗口限次、重连、旧握手失效、设备归属和关闭连接时取消在途操作。还验证状态、切换、封面、音量和过期指令。让歌单读取停在等待状态，确认暂停、音量与状态消息依次返回。另测只读请求替换、并发限制与断开时取消。
- 用临时目录模拟凭据删除失败、停用标记读写失败、重启和重试。Google 连续两次返回 401 时验证授权失效。取消导入不影响无关的 Spotify 请求。
- 本地队列使用临时目录和模拟解码器验证。Android 使用 Robolectric 模拟 Android 14 三种尺寸。覆盖拉手限定手势、长标题、原位展开设备菜单、播放键取消与锁定、在线队列随换曲刷新、延迟回执与多设备撤销。测试数据及示例封面不进入正式界面。
- Windows 交叉编译保留 WFO0003 提醒。WPF 清单设置 PerMonitorV2，托盘使用 WinForms。Android Lint 对自定义证书校验器提示复核，另有依赖版本提示。正式连接检查证书有效期和固定指纹。手动探测只提取候选证书并主动拒绝该次握手，之后仍需 PIN 确认。详见[协议说明](PROTOCOL.md)。
- 本次没有安装到真实 Android 手机，也没有实际运行 Windows 安装或卸载、修改开机启动、发送系统音量指令或操控用户的播放器。模拟和环回测试无法证明局域网发现、系统解码、真实播放器对进度跳转的响应或应用重启后能否恢复第三方歌单。本次为实现检查和功能回归，未做独立安全审计。

## 真机复核项目

1. 在同一局域网用手机搜索电脑，检查电脑处于托盘状态时的配对弹窗。分别验证过期、拒绝、正确 PIN、重连和任一端取消配对。
2. 连接两台手机，交替调节音量，确认电脑显示最近发出成功控制指令的设备。验证开机自启动与两个托盘选项的组合。
3. 检查竖屏、横屏、大字体下的点按与连续滑动。关闭自动播放时原播放器应保持原状态。用本地音乐测试点播第二首、自动下一首和重启恢复。
4. 在不同 Chrome 网页、Spotify 和其他播放器测试跳转。记录应用版本、网页是否直播、是否有跳转范围、执行请求后的实际时间及封面原始分辨率。
5. 可选用 `SoundLink.exe --self-test` 在当前目录生成离线自检文件和模拟设备预览。它会读取系统 API 的可用性，使用临时证书验证 DPAPI，不会修改启动项、操作播放或开启局域网服务。
6. 按[授权说明](QUICKSTART.md#连接播放器)连接播放器，核对 Spotify 当前设备、歌单内重复曲目的顺序以及整单播放。YouTube Music 核对插件授权、已加载队列和 Google 频道自建歌单，测试点选队列内外的两首歌曲。断开授权后用旧抽屉点歌，确认不能继续发起操作。
