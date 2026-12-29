# SoundLink 0.4.2 使用指南

## 安装

在 [GitHub Releases](https://github.com/EYing54/SoundLink/releases) 中展开对应版本的 **Assets**。手机选 `.apk`，电脑选 `Setup.exe` 或 `Windows-x64.zip`。云端构建的 APK 使用临时调试签名，若与旧版签名不同，Android 会拒绝覆盖安装。卸载会清除本机设置和配对记录。

从源码构建时，文件位于 `dist/0.4.2/` 下，文件名带版本号。

- 电脑使用 `Installers/Windows/SoundLink-0.4.2-Windows-x64-Setup.exe`，支持 Windows 10 2004 及以上 x64。安装到当前用户的 `%LOCALAPPDATA%\Programs\SoundLink`，从开始菜单打开。在 Windows 的“已安装的应用”中可以卸载。卸载保留本机数据。需要清除授权时请先在应用内断开各项播放器授权并取消配对。
- 也可以把 `SoundLink-0.4.2-Windows-x64.zip` 完整解压后启动 `SoundLink-Windows-x64\SoundLink.exe`。不要单独移动其中的 EXE。升级或替换版本前，请先从托盘右键菜单退出旧实例。
- 手机使用 `Installers/Android/SoundLink-0.4.2-Android-debug.apk`，支持 Android 8.0 及以上。此版为调试签名，Windows 安装程序未进行代码签名。只安装来源可信且校验匹配的文件。
- 旧版用户请同步更新两端。已保存的身份和配对继续使用。切换后自动播放默认关闭，升级时保留已保存的选项。已保存的主题色继续使用，可在设置中改回系统色。

## 0.4.2 使用提示

- 开启“自动连接上次的电脑”时，切到后台最多保留已连接的会话 15 秒。短时间内返回会先显示“正在同步”，同步完成后可以继续操作。超时或断网后，回到前台会尝试重新连接。关闭自动连接后，切到后台立即断开。未完成的配对不会保留。
- 手动输入电脑地址时，若电脑指纹与已保存的记录匹配且授权仍然有效，可跳过下方“连接电脑”的第 3 步。新电脑或已撤销授权的电脑仍需配对。
- 音源栏中间的高亮表示当前控制的音源。每个正在播放的音源名称前都有小波形，暂停后消失。只想切换控制目标时，保持“切换音源后自动播放”关闭即可。

## 连接电脑

1. 两端连接到能互访的局域网。打开电脑端，在设置确认“允许手机连接”已开启。仅在可信网络使用。
2. 手机打开应用或点击左上角设备名，选择附近的电脑。若发现失败，在电脑设置查看局域网 IPv4 地址和端口，再在手机上手动输入，例如 `192.168.1.12:42818`。
3. 电脑独立弹出 PIN 窗口。核对两端显示的电脑和手机指纹，在 **15 秒内** 将六位数字输入手机并点“配对并连接”。没来得及完成时，点“重新请求配对码”。电脑每分钟最多发起五次有效请求。没有发起过请求时，请在电脑点“拒绝配对”。
4. 手机返回前台时可以自动重连。点“断开连接”保留授权。手机点左上角电脑名称，设备菜单会在原位展开。可在这里取消配对，或在电脑设备列表移除手机。手机优先通过当前已验证的地址通知电脑，最多等待 8 秒，然后删除本机密钥。期间可正常连接其他电脑。电脑离线、地址过期或通知失败时，可在电脑上移除残留的记录。电脑撤销后，手机再次连接需要重新配对。

电脑只显示设备和使用状态。只有一台在线时标记该设备，多台在线时标记最近一次成功发出控制指令的在线设备。标记不会禁止其他已配对手机控制电脑。

## 播放与列表

- 在手机上左右滑动音源栏或点音源名称。等待新音源确认时，播放、跳转和点播会暂时锁定。默认只切换控制目标，原音源继续播放。要开始播放新音源，点播放键。若想联动切换，在设置打开“切换音源后自动播放”。此模式会尝试暂停原音源并播放目标。如果已有多个其他音源同时播放，请先手动暂停多余的音源。
- 打开设置，在“常驻音源”勾选电脑检测到的播放器。关闭软件后名称会保留在该台电脑对应的音源栏中。点名称或滑到它时，电脑尝试启动。刚安装播放器后需重启电脑端 SoundLink 以刷新列表。
- **按住底部横杠向上拖**，横杠随抽屉展开逐渐变长，完全展开时回弹。轻点横杠或在封面上滑动不会展开。点某一首立即播放。向下拖横杠、点外部或按返回键可收起。只有提供队列的音源能点播。系统音量条控制电脑当前默认输出设备的总音量。
- 在 Windows 文件资源管理器打开“音乐”，在里面新建 `SoundLink` 文件夹并放入音频，例如 `歌手 - 曲名.mp3`。在手机勾选“本地音乐”并切换过去。按文件名排序，扫描目录中的前 5000 个文件，显示其中按名称排列的前 100 首。不会扫描子目录、网络目录、重解析点或离线文件。支持 MP3、WAV、M4A、FLAC、WMA，能否解码取决于系统。抽屉右上角可刷新文件列表。当前文件未变时保留播放状态和进度。关闭最后一个外部播放器后，已加载的本地队列仍可操作。
- 本地音乐记住当前曲目和位置，播放中约每 15 秒记录一次，暂停、拖动和正常退出时也会记录。修改、替换或删除文件会让旧曲目标识失效。退出 SoundLink 会停止本地音乐。

## 连接播放器

建议将两端都更新到 0.4.2。电脑打开 SoundLink 的「设置 → 播放列表与授权」。下列三项独立连接，只开需要的项即可。连接后，**每台已配对的手机都能请求对应的私密歌单或队列**，请先移除不再信任的设备。切换音源本身不会读取歌单。按住横杠上滑后可切换「当前队列」「我的歌单」，点歌单名称打开，点歌曲播放。在列表末尾点「加载更多」，停在「当前队列」时换曲会自动刷新。其他变化可点右上角手动刷新。位置不足时标签会缩写成「队列」「歌单」。

### Spotify

1. 登录 [Spotify Developer Dashboard](https://developer.spotify.com/dashboard)，创建或选择自己的 Web API 应用。[个人应用的所有者需要 Premium](https://developer.spotify.com/personal/documentation/web-api/concepts/access-tiers)。按 [Spotify 回调地址要求](https://developer.spotify.com/personal/documentation/web-api/concepts/redirect_uri)，在 Redirect URIs 添加并保存 `http://127.0.0.1:43819/callback`，不要附加斜杠。可在电脑端一键复制。若使用别人的应用，需由应用所有者将账号加入允许列表。
2. 仅把 **Client ID** 填入电脑端，点击「连接」，在系统浏览器批准读取播放状态、操作播放和读取私密及协作歌单。无需输入 Client Secret。回调端口被占用时请稍后重试。
3. 在本机 Spotify 桌面版开始播放一首歌，确保 Spotify Connect 的活跃设备为本机。设备类型须为电脑，名称须与 Windows 设备名一致。存在重名电脑、私密会话或受限设备时不发起点播。手机切到 Spotify 后展开抽屉。

[播放操作需要 Spotify Premium](https://developer.spotify.com/personal/documentation/web-api/reference/start-a-users-playback)。歌单右侧按钮可播放整张歌单，从歌单内点歌则从该位置开始。部分[官方编辑歌单](https://developer.spotify.com/personal/documentation/web-api/reference/get-playlists-items)、本地文件、播客或受地区限制的内容可能无法点播。Spotify [队列接口](https://developer.spotify.com/personal/documentation/web-api/reference/get-queue)只返回当前及部分后续曲目，未提供直接按队列序号跳转的操作。点选队列项会从该曲目起用返回的可播曲目重新开始播放，可能改变原来的播放上下文。希望保留整张歌单顺序时，建议从「我的歌单」点歌。

### YouTube Music 当前队列

1. 在本机 **YouTube Music 桌面版 3.12** 的插件菜单找到 API Server。根据[插件配置](https://github.com/pear-devs/pear-desktop/blob/v3.12.0/src/plugins/api-server/config.ts)将主机设为 `127.0.0.1`，端口默认 `26538`，鉴权设为首次授权（AUTH_AT_FIRST）。仅在配置好本机地址和鉴权后启用。不要使用 `0.0.0.0` 或免认证模式。此插件使用 HTTP，不能暴露到局域网。
2. 在播放器中打开一首歌。在 SoundLink 的「YouTube Music · 队列」填相同端口，点「连接」，在播放器弹窗批准本次 SoundLink 请求。只在自己发起连接时批准。如插件配置更改后尚未生效，请重启播放器。仅接受常规安装目录下、只监听本机 IPv4 的播放器进程。
3. 手机切到 YouTube Music，按住横杠上滑查看已加载队列。点击已加载的曲目时，先复核索引和曲目标识，再请求跳转。此功能无需另开 Google Cloud 项目。网页版、Chrome 标签页和不含兼容插件的客户端无法通过此方式读取队列。

### YouTube Music 自建歌单

1. [桌面版 3.12 的队列接口](https://github.com/pear-devs/pear-desktop/blob/v3.12.0/src/plugins/api-server/backend/routes/control.ts)没有账号歌单目录。要浏览自己的歌单，请在 [Google Cloud](https://console.cloud.google.com/apis/library/youtube.googleapis.com) 选择或新建项目，启用 YouTube Data API v3。配置 Google Auth Platform 的应用信息、受众和 YouTube 只读权限 `youtube.readonly`。若处于外部测试模式，将自己的 Google 账号添加为测试用户。
2. 在 [客户端](https://console.cloud.google.com/auth/clients) 创建 OAuth 客户端 ID，选择「桌面应用」，下载 JSON。电脑端点击「Google · 自建歌单 → 导入并授权」，在本机选择该文件，在系统浏览器选择与桌面播放器相同的账号和频道并批准只读访问。无需配置固定回调端口，见 [Google 桌面应用授权](https://developers.google.com/identity/protocols/oauth2/native-app)。请妥善保管 JSON，勿发送给他人或提交到仓库。
3. 手机打开「我的歌单」。[两款应用共享自建歌单](https://support.google.com/youtubemusic/answer/7205933?hl=zh-Hans)，[Google 的 mine 筛选](https://developers.google.com/youtube/v3/docs/playlists/list)只返回当前频道拥有的歌单，可能含普通 YouTube 视频，无法完整还原其他人分享后自己收藏的歌单、电台或自动推荐。两端账户不会自动比对。
4. Google 授权只负责浏览。点歌仍需桌面插件。优先复用队列中的歌曲，缺少时尝试插入当前曲目后再播放，保留其余队列。此方式只播放所选单曲，不会把整张 Google 歌单复制进播放器。部分视频无法在 YouTube Music 播放。

### 断开授权

在电脑设置的对应行点击「断开连接」以删除本机保存的凭据，手机下次请求时须重新授权。若提示「重试清除」，请检查电脑文件权限并再次清除。若停用标记也无法保存，重启后旧授权可能恢复。若要同时撤销服务方许可，请前往 [Spotify 已授权应用](https://www.spotify.com/account/apps/)、[Google 账号连接](https://myaccount.google.com/connections) 或桌面播放器的 API Server 授权管理。已显示的标题可能留在打开的手机抽屉中，收起即清空。账户授权和手机配对相互独立。

## 软件兼容表

| 音源 | 常驻和启动 | 歌单与进度 |
| --- | --- | --- |
| 本地音乐 | 内置，使用电脑“音乐”中的 `SoundLink` 文件夹 | 完整队列、点播、顺序续播、恢复位置和拖动进度 |
| Spotify 桌面版 | 检测 `%APPDATA%\Spotify\Spotify.exe`，不含仅商店安装的版本 | Web API 提供当前队列、账号歌单和点播。系统进度控制仍取决于播放器 |
| YouTube Music 桌面版、Pear Desktop | 检测本机用户 Programs 下的 youtube-music 或 pear-desktop，另支持 Program Files 下的 YouTube Music | 兼容的 API Server 插件提供队列和点歌，Google 只读授权提供自建歌单 |
| 网易云音乐、QQ 音乐 | 检测 Program Files 或其 x86 目录下的 NetEase\CloudMusic、Tencent\QQMusic 默认安装位置 | 恢复由客户端处理。若软件未注册 Windows 系统媒体会话，需先在电脑点播 |
| Chrome、Edge、其他浏览器和网页播放器 | 不自动打开浏览器、网页或历史标签。可控制已公开的媒体会话 | 只显示系统提供的曲目信息。直播、没有跳转范围、页面拒绝系统跳转等情况不能拖动 |
| 其他软件和非标准安装路径 | 已提供 Windows 媒体会话时可作为临时音源。未列入启动清单的程序不能由手机启动 | 只提供软件公开的操作 |

外部应用的最近歌单由它们自己保存和恢复。[Windows 系统媒体会话](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssession)提供当前项目、时间线和部分控制操作，未提供统一的队列读取及恢复接口。若应用启动后还没有可控会话，请在电脑打开一首歌，再从手机操作。

Chrome 播放时长和是否接受系统跳转是两回事。[Chromium Windows 实现](https://github.com/chromium/chromium/blob/main/components/system_media_controls/win/system_media_controls_win.cc)分别处理时间线和位置请求。旧版严格依赖系统能力标记。新版在 Chrome 有明确跳转范围且能辨认曲目时，会请求系统跳转，最多等 1.5 秒，核对新上报的位置并排除自然播放的进度变化。若未能确认，5 秒后可再试。播放器只提供低分辨率图片时，应用无法恢复原图细节。

## 电脑端偏好

三个开关可独立使用。开机自启动在当前用户登录后生效。启动后最小化至托盘可隐藏主窗口。开启点击关闭后最小化至托盘，点关闭时连接将继续运行。要彻底退出，请右键托盘图标点“退出”。便携版移动后如设置显示旧路径，请重新启用开机自启动。
