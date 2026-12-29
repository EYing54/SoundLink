# SoundLink 通信协议 v1

本文记录当前源码的协议实现。代码入口包括 Windows 的 `Transport/LinkServer.cs`、`Transport/Handshake.cs`、`Protocol.cs` 以及 Android 的 `transport/`、`MediaProtocol.kt`、`RemoteViewModel.kt`。电脑后台保存实际的媒体状态，手机发出播放指令。

## 发现与身份

- Windows DNS-SD 发布 `_soundlink._tcp.local`，TXT 的 `v` 为 `1`，`id` 为 TLS 叶证书原始 DER 的 SHA-256 小写十六进制字符串。默认 TCP 端口 42818，冲突时取动态端口。Android NSD 先过滤不符合局域网策略的地址，同一电脑保留多个候选，优先选局域网 IPv4。缓存地址尝试与发现并行，每轮发现窗口为 18 秒。地址证书不符时继续寻找原指纹，已验证身份的电脑明确拒绝授权时显示重新配对入口。手动地址仅接受局域网 IPv4 和可选端口。
- 客户端直连 `wss://<局域网地址>:<端口>/link/v1`。OkHttp 使用固定逻辑主机名并直接解析到指定 IP，禁用代理与跳转。服务端只处理来自本地地址、不带 Origin 的 HTTPS WebSocket 升级请求。名称、IP 和发现记录均不足以授权。
- 身份验证采用固定电脑证书、手机签名挑战与首次 PIN 配对。与早期方案有一处调整，手机使用 Android Keystore 中不可导出的 P-256 私钥签名，应用层验证签名，无需为手机签发 TLS 客户端证书。Windows 使用当前用户的 DPAPI 加密保存电脑证书及已配对手机的公钥指纹。
- 搜索提供候选证书指纹。手动地址会先探测证书，在得到候选指纹后主动拒绝探测握手，再按指纹发起正式连接。匹配已保存电脑时，手机尝试用原密钥重连，电脑明确拒绝授权时提供重新配对入口。陌生指纹即使来自旧 IP 也要重新配对。首次配对通过 J-PAKE 将候选电脑身份、手机公钥和 PIN 绑定。只有配对通过后才会记住电脑身份，后续重连严格核对固定指纹。

## 握手

所有帧均为 UTF-8 JSON 文本。电脑限制每条上行消息为 16 KiB，握手外层最多 25 秒，PIN 交换另设 15 秒硬截止。每个已认证连接在一秒计数窗口内最多处理 60 条消息，超过上限就断开。握手中的字段 `wire` 与后续媒体消息的 `type` 分开解析。

1. 电脑发 `challenge` 和 Base64 编码的 32 字节随机 `nonce`。手机回 `requestPairing` 或 `resume`、Base64 SPKI 公钥 `key` 和 Base64 DER 签名 `signature`。签名对象为 ASCII 字符串 `soundlink/v1/{电脑证书指纹}/{nonce}/{key}`，算法 SHA256withECDSA。
2. 重连要求签名有效且公钥摘要已获授权。新配对由手机发起。电脑同一时间只接受一个请求，每个服务实例在 60 秒内最多生成五次 PIN。六位随机数字保留前导零，独立弹窗显示 15 秒。电脑发送 `pinRequired` 和剩余毫秒 `expiresInMs`。手机提示用户核对双方指纹，输入 PIN 后发送 `confirm`。配对仅在原连接上有效，一次验证后作废。成功、超时、拒绝、断开和关闭接收都会结束本次请求。
3. 双端使用 Bouncy Castle 的 J-PAKE 实现。参加者分别为 `windows-{电脑证书摘要}` 与 `android-{手机公钥摘要}`。按 `jp1`、`jp2`、`jp3` 交换参数和确认值。`values` 为大端有符号整数的 Base64 数组，长度分别为 6、3、1。PIN 不放入消息，不保存为重连口令。
4. 验证通过后电脑发 `ready`。失败返回 `denied` 或断开。客户端收到 ready 再发 hello。电脑可移除单个公钥或移除全部配对。单独移除会断开该公钥的全部连接并阻止撤销前的握手生效。关闭接收保留许可列表。撤销或停止服务会取消对应连接的命令，取消信号沿 WPF 调度、协议处理、排队等待、播放器确认和音量写入传递。已经交给系统执行的动作无法撤回。
5. 手机撤销时移除保存的连接信息，使用独立的已认证连接发送 `{"v":1,"type":"unpair"}`。电脑只按此连接的公钥撤销，任何传入目标都不能指定其他手机。保存后发送 `unpaired` 并断开。手机按电脑指纹分别处理。优先使用已认证的当前地址，失败后尝试同指纹的其他已知地址，合计最多等待 8 秒，然后尝试删除 Keystore 密钥。期间可连接其他电脑。电脑未确认时手机显示提示，用户可在电脑端清理残留记录。

## 媒体消息

下列为示例，实际标识符由运行中的程序生成。

```json
{"v":1,"type":"hello","queueRefs":true}
{"v":1,"type":"state","epoch":"bootA","seq":27,"selected":"s1","volume":42,"volumeEpoch":"out1","sources":[{"id":"s1","app":"Spotify","title":"暮色航线","artist":"SoundLink","mediaId":"m1","artId":"art1","isIcon":false,"playback":"playing","positionMs":93000,"durationMs":231000,"rate":1,"canPlay":true,"canPause":true,"canPrevious":true,"canNext":true,"canSeek":true}]}
{"v":1,"type":"command","epoch":"bootA","id":"req1","action":"seek","target":"s1","mediaId":"m1","value":100000}
{"v":1,"type":"result","id":"req1","status":"ok","code":"OK","seq":28}
{"v":1,"type":"getArt","artId":"art1"}
{"v":1,"type":"command","epoch":"bootA","id":"req2","action":"setVolume","value":30,"volumeEpoch":"out1"}
{"v":1,"type":"command","epoch":"bootA","id":"req3","action":"pause","target":"s1","mediaId":"m1"}
```

| 消息或动作 | 字段和行为 |
| --- | --- |
| hello / state | 每次 hello 都返回完整状态。正常推送只应用同一 epoch 下更大的 seq，重新同步时也接受相同 seq 的完整状态。重连丢弃旧快照和未发送动作。 |
| play / pause / previous / next | target 指向当前选中会话。客户端在可用时携带 mediaId，电脑在队列取出后再次验证并检查能力位。已换曲时返回 STALE_MEDIA。 |
| selectSource | target 为新会话。mode 为 autoPlay 或 selectOnly。发送端按自己的设置选择模式。确认结果看 state，两端收到状态后只更新界面。 |
| launchers / launcherId | state 里的 launchers 是电脑本地生成的启动清单。手机保存所选 ID，按 launcherId 合并运行中的会话。未运行的目标也能通过 selectSource 选择，手机不会提供启动路径和参数。 |
| queue / playQueue | source.queue 为曲目标识、标题、歌手和当前项标记。目标必须为当前会话，mediaId 必须属于当前队列。列表为空时只展示可用的当前媒体信息。 |
| seek | target 与 mediaId 均须匹配，value 为相对媒体开头的非负整数毫秒。电脑换算成播放器时间线单位。未知时长或禁止跳转时停用。 |
| setVolume | value 为 0 至 100 的整数，与媒体会话无关。携带该手势开始时的 volumeEpoch。音频输出变化会重新生成标识，即使音量值未变也会推送快照。标识缺失或已过期返回 STALE_VOLUME。volume 为 -1 表示总音量当前不可用。 |
| getArt / art | 仅按当前选中音源的 artId 取图。data 为 Base64 字符串或 null。封面重编码为 JPEG，图标为 PNG，每张最多 512 KiB。过期图像不再显示。 |
| result | status 为 ok 或 error，code 给出原因。seq 表示处理时的状态序号，不能替代新状态。 |

每条 command 使用新的 UUID 和当前 epoch。电脑合并处理中及最近 256 条已完成的同 ID、同原文请求，拒绝复用同 ID 提交不同正文。设备重连时不重放旧播放操作。媒体和选择过期会返回 STALE_MEDIA、STALE_STATE 或 STALE_EPOCH。SOURCE_GONE、UNSUPPORTED、PAUSE_FAILED、PLAY_FAILED、AMBIGUOUS_PLAYBACK、NO_VOLUME、TIMEOUT 等错误分别反馈给操作端。

### 本地队列复用与前台同步

从 0.4.2 起，手机在 hello 中声明 `queueRefs: true`。电脑按连接单独记录已成功发送的本地队列。旧手机未声明支持时，电脑一直发送完整状态。旧电脑忽略该字段，手机照常读取完整状态。

当 `launch:local` 的非空队列与上次一致，且 epoch 相同、seq 递增时，电脑可以在 state 顶层发送 `reuseLocalQueue: true`，同时将该音源的 `queue` 置为 `[]`。手机沿用上次的本地队列，即使当前选中其他音源。曲目、顺序、当前项标记变化或列表清空时发送完整状态。未标记复用时，空数组表示清空。手机缺少对应队列时重新发送 hello 获取完整状态。

手机开启自动连接且已连上电脑时，进入后台最多保留连接 15 秒，期间忽略推送。返回前台会发送 hello，等到完整状态后恢复操作。3 秒内未同步成功则断开并按正常流程重连。

## 播放器队列与账号歌单

0.4.0 在已认证的同一条 WSS 连接增加 `type=library` 的按需请求。手机提供 v、id、epoch、target 和 action。target 必须是当前会话，或尚无活动会话时电脑声明的启动项。Windows 按本机识别的 launcherId 路由至 Spotify 或 YouTube Music。账号接口不可通过手机配置，歌单内容不加入 state 广播。

| action | 参数和行为 |
| --- | --- |
| queue | 读取当前已加载队列 |
| playlists | Spotify 账号歌单或 Google 当前频道拥有的歌单 |
| open | key 是歌单行的 id，返回歌单中的曲目 |
| more | key 是上次返回的 more，读取下一页 |
| play | key 是可播放行的 id，执行本机绑定的操作。只把成功的点播计入最近控制者 |

回复带原 id、target、action、status、code、可选 hint 和 more，以及 items 数组。行字段为 id、title、artist、current、canOpen、canPlay。id 和 more 均为随机 32 位十六进制操作编号。桌面内存保存其对应的操作，绑定到已认证连接和音源，15 分钟有效，最多保留 4096 个。切换目标时旧目标的操作失效。授权变更仅使依赖该账户或插件的操作失效。每分钟最多受理 90 次列表请求，单次预算为 10 秒。每条连接最多保留 4 个在途只读请求，新查询可取消同连接的旧查询。控制指令按序处理，无需等待只读查询完成。成功点播按连接和请求 id 去重，保留最近 512 条。常见错误有 AUTH_REQUIRED、NO_DEVICE、DENIED、PREMIUM、OFFLINE、STALE_MEDIA、STALE_STATE、TIMEOUT 和 RATE_LIMIT。手机只接受对应的请求，在 12 秒后停止等待，关闭抽屉时清除浏览状态。当前队列的曲目标识变化时，手机等待 650 毫秒合并连续更新。浏览歌单时保留当前位置。

Spotify、Google 登录仅从 Windows 界面发起，浏览器授权使用随机 state、PKCE S256、本机临时监听和三分钟截止时间。Spotify 使用固定的 `127.0.0.1:43819/callback`，Google 使用随机本机端口。只信任代码内固定的厂商端点，忽略导入文件中的 URL。桌面插件连接校验本机 IPv4 监听地址、已连接套接字所属进程和播放器安装位置，拒绝匿名访问模式。账户和插件凭据分别以当前用户 DPAPI 保护，保存在 `%LOCALAPPDATA%\SoundLink\*.dpapi`。删除凭据前先尝试写入 `.dpapi.revoked` 标记，重启时跳过已标记的凭据。删除失败时提供重试，无法持久停用时在界面警告。Google 令牌刷新后再次收到 401 会停用该授权。应用不向手机发送令牌、文件路径、播放器设备 ID 或外部歌单 URI。已配对手机仍可浏览已连接账号的私密歌单，Windows 本机同用户进程不在这个隔离边界内。

## 升级兼容

沿用 v1、原有证书、已配对身份和应用 ID。0.3.0 设备可沿用配对，但使用在线列表需同步升级两端。0.2.0 与新版不能混用新配对握手。设备备注保留在电脑，常驻音源偏好按电脑指纹保存在手机。

## 切换和隐私边界

手机在最新切换结果和对应序号的状态都到达前，暂时禁用针对旧媒体的操作。8 秒未完成则超时。默认 selectOnly 只选择目标，必要时启动指定应用或加载本地队列，不发送自动暂停或播放指令。开启 autoPlay 时，先确认原音源暂停再播放新目标。多个其他应用同时播放时不任意选择其中之一暂停。播放器自行启动时的行为由其自己的设置决定。

已授权手机能看到系统媒体会话摘要、受支持的应用清单和加载的本地音乐标题，并能启动清单内的软件、控制播放和默认输出设备总音量。目录名与绝对路径不作为队列字段发送。服务不转发音频或浏览历史，不提供任意文件读取和命令执行。请只在可信局域网使用。局域网内其他设备仍可能发起请求，限流不能彻底防止干扰。此次检查参考 [OWASP WebSocket 指南](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html) 和 [Android Keystore 文档](https://developer.android.com/privacy-and-security/keystore)，验证范围见 [测试说明](TESTS.md)。
