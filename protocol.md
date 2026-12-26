# TVToDesk 通信协议（v1）

面向受信任局域网的明文协议。所有端口号均可在主机端配置（`host.json` 或命令行参数），下文使用默认值。

| 用途 | 传输 | 默认端口 | 方向 |
|------|------|----------|------|
| 设备发现 | UDP | 47820 | TV → 广播，主机 → 单播回复 |
| 控制（握手 / 指令 / 心跳） | TCP | 47821 | TV ↔ 主机，换行分隔 JSON |
| 视频（MJPEG） | TCP | 47822 | 主机 → TV，长度前缀 JPEG |
| 音频（PCM） | TCP | 47823 | 主机 → TV，长度前缀 PCM |

字符编码统一为 UTF-8。TCP 均使用 `TCP_NODELAY`。

---

## 1. 设备发现（UDP 47820）

TV 向 `255.255.255.255:47820` 以及本机各非回环 IPv4 网卡的广播地址发送文本（无换行）：

```
TVTODESK_DISCOVER_V1
```

主机收到后向来源地址单播回复一段 JSON（无换行）：

```json
{
  "magic": "TVTODESK_HOST_V1",
  "protocol": 1,
  "version": "1.0.0",
  "name": "My-PC",
  "id": "30fbcb2c517846329f921fd7635bcc25",
  "controlPort": 47821,
  "videoPort": 47822,
  "audioPort": 47823,
  "pinRequired": true,
  "busy": false,
  "audioAvailable": true,
  "screenWidth": 1920,
  "screenHeight": 1080
}
```

- `id` 是主机持久化生成的 32 位十六进制标识（来自 `host.json`），TV 用它缓存配对码。
- `busy` 为 `true` 表示已有其他设备正在控制。
- `pinRequired` 为 `false` 表示主机以 `--no-pin` 运行。
- 超过 256 字节或内容不是 `TVTODESK_DISCOVER_V1` 的 UDP 包会被忽略。

TV 端每约 1.6 秒广播一次，7 秒未再收到同一 `id` 的回复则从列表移除。

---

## 2. 控制通道（TCP 47821）

### 2.1 握手

连接建立后，TV 在 8 秒内发送第一行（单行 JSON，以 `\n` 结尾）：

```json
{"type":"hello","version":1,"name":"Android TV","pin":"1234","localCursor":true,"video":{"width":1280,"height":720,"fps":24,"quality":65}}
```

- `name`：TV 名称（显示在主机日志中）。
- `pin`：配对码（主机 `--no-pin` 时可省略或为空串）。
- `localCursor`（可选，默认 `false`）：为 `true` 时主机不再把鼠标指针画进视频帧，改由电视端在本地按输入事件实时绘制指针（视频只有 15–24 fps，指针跟随视频会明显卡顿）。电视端用与主机相同的归一化坐标定位本地指针并发送 `mouse` `move`，两边始终对齐。旧版主机忽略该字段（仍会绘制指针），旧版电视不发送该字段。
- `video`：期望视频参数；缺省字段沿用主机当前值。
  - `width` 320–3840、`height` 240–2160（自动取偶数）
  - `fps` 1–60（主机端固定截屏 + 编码，帧率受性能限制）
  - `quality` 20–95（JPEG 质量）

成功时主机回复一行 `welcome`：

```json
{
  "type": "welcome",
  "protocol": 1,
  "session": "6f6463290f6c4b0a9c2c5f5c8f9e4b1a",
  "name": "My-PC",
  "id": "30fbcb2c517846329f921fd7635bcc25",
  "hostName": "My-PC",
  "screenWidth": 1920,
  "screenHeight": 1080,
  "videoPort": 47822,
  "audioPort": 47823,
  "audioAvailable": true,
  "audioSampleRate": 48000,
  "audioChannels": 2,
  "audioBits": 16,
  "video": {"width": 1280, "height": 720, "fps": 24, "quality": 65}
}
```

`session` 是 32 位十六进制会话令牌，用于视频/音频通道鉴权；会话结束时失效。

失败时主机回复一行 `error` 后关闭连接：

```json
{"type":"error","code":"BAD_PIN","message":"配对码错误，请查看电脑端 TVToDesk Host 显示的配对码"}
```

| `code` | 含义 |
|--------|------|
| `BAD_PIN` | 配对码错误（同一来源 IP 连续错误 5 次后锁定 30 秒） |
| `TOO_MANY_ATTEMPTS` | 该 IP 处于 30 秒锁定中，`message` 含剩余秒数 |
| `BUSY` | 已有其他 TV 正在控制这台电脑（单会话） |
| `BAD_REQUEST` | 握手行不是合法 JSON / 首条消息不是 `hello` |
| `BAD_SESSION`（客户端本地） | 视频/音频握手被拒绝或令牌失效（主机直接断开该连接） |

校验顺序：先检查 IP 锁定 → 校验配对码 → 检查是否已有活动会话。

### 2.2 控制指令（握手成功后）

每条消息是一行 JSON（`\n` 结尾），客户端心跳间隔 4 秒：

| 方向 | 消息 | 说明 |
|------|------|------|
| TV → 主机 | `{"type":"ping"}` | 心跳；主机回复 `{"type":"pong"}` |
| TV → 主机 | `{"type":"config","video":{"width":960,"height":540,"fps":20,"quality":55}}` | 运行时修改视频参数，无需重连；主机回复 `{"type":"configAck","video":{...}}` |
| TV → 主机 | `{"type":"mouse","action":"move","x":0.25,"y":0.25}` | 绝对移动，`x`/`y` 为 0..1（映射到主屏全分辨率，主机用 `SendInput` 绝对坐标）；当前电视端保留 5 位小数，每帧内连续移动会合并为最新位置 |
| TV → 主机 | `{"type":"mouse","action":"moveRel","dx":12,"dy":-5}` | 相对移动（旧版电视端鼠标捕获模式使用；Windows 会按系统指针速度曲线缩放）。新版电视端在捕获模式下把相对位移累加为归一化绝对坐标后改发 `move`，主机仍兼容 `moveRel` |
| TV → 主机 | `{"type":"mouse","action":"button","button":"left","down":true}` | 鼠标按键；`button` ∈ `left` `right` `middle` `x1` `x2` |
| TV → 主机 | `{"type":"mouse","action":"wheel","delta":120}` | 垂直滚轮；`delta` 为 120 的整数倍（正=向上） |
| TV → 主机 | `{"type":"mouse","action":"hwheel","delta":-120}` | 水平滚轮（正=向右） |
| TV → 主机 | `{"type":"key","action":"down","vk":65}` | 键盘按下，`vk` 为 Windows 虚拟键码（1–254）；`action` 为 `down` / `up` |
| TV → 主机 | `{"type":"text","text":"你好，世界"}` | 通过 `KEYEVENTF_UNICODE` 发送任意 Unicode 文本（支持中文）；`\n` → Enter，`\t` → Tab，最多 4096 字符 |

说明：

- `move` / `moveRel` 属于可合并的高频消息：电视端发送队列会合并连续移动，只保留最新位置，但不会越过已排队的按键/按钮事件；主机端顺序逐条处理，鼠标点击前总会先应用同批的移动位置。
- 按键/文本触发 Windows 的自动重复；TV 只需在按下时发一次 `down`、松开时发一次 `up`。
- 主机跟踪尚未松开的按键与鼠标键，会话结束时统一释放，避免粘键。
- 单个控制消息最大 128 KB；无法解析的 JSON 会被忽略并记录警告。
- 连接建立后如果 15 秒收不到主机任何数据，TV 判定控制连接已断开并退出远程界面。
- 主机退出或断开时关闭控制、视频、音频三个连接。

---

## 3. 视频通道（TCP 47822）

连接建立后，TV 发送一行文本握手：

```
TVTODESK_VIDEO_V1 <session>
```

主机校验令牌与会话有效后开始推送帧；令牌不匹配或会话不存在则直接关闭连接（TV 每约 1 秒自动重连，令牌失效时会一直失败直到控制连接断开）。

随后是连续的二进制帧：

```
+----------------------------+---------------------------+
| 4 字节大端 int32: JPEG 长度 | JPEG 数据（完整 JFIF 文件） |
+----------------------------+---------------------------+
```

- 主机按当前 `config` 逐帧截取 Windows 主屏（GDI `BitBlt`），等比缩小到不超过 `width × height` 的偶数尺寸，然后编码为 JPEG。`hello.localCursor` 为 `false` / 未提供时把鼠标指针叠加进画面；为 `true` 时画面不含指针，由电视端绘制本地指针。
- 帧内容没有序号或时间戳；同一连接重复发起握手将替换旧视频流。
- 若同时存在旧视频连接，主机在新连接接入时关闭旧连接。

---

## 4. 音频通道（TCP 47823）

连接建立后，TV 发送一行文本握手：

```
TVTODESK_AUDIO_V1 <session>
```

主机校验通过后开始推送 PCM 帧：

```
+----------------------------+--------------------------------------------+
| 4 字节大端 int32: PCM 长度  | PCM S16LE，48000 Hz，立体声（2 声道）      |
+----------------------------+--------------------------------------------+
```

- 每帧目标 20 ms（3840 字节），但帧长度以头部为准（可能更小或略有变化），TV 原样写入 `AudioTrack` 即可。
- 主机通过 NAudio `WasapiLoopbackCapture` 采集默认播放设备的系统声音，下混为双声道并重采样为 48 kHz / 16-bit。
- 电脑没有声音播放时回环采集不会产生数据（TV 端表现为静音）。
- 主机启动时没有可用音频输出设备时，`welcome.audioAvailable` 为 `false`，TV 显示“声音: 不可用”。
- 同一会话重新连接音频通道会替换旧音频流。

---

## 5. 典型时序

```
TV                                  主机
 |-- UDP 广播 TVTODESK_DISCOVER_V1 -->|
 |<-- 单播 TVTODESK_HOST_V1 JSON -----|
 |-- TCP 47821 connect --------------|
 |-- {"type":"hello",...} ----------->|
 |<-- {"type":"welcome","session":S} -|
 |-- TCP 47822 connect --------------|
 |-- "TVTODESK_VIDEO_V1 S\n" -------->|
 |<-- [len][JPEG] [len][JPEG] ... ----|   （并行）
 |-- TCP 47823 connect --------------|
 |-- "TVTODESK_AUDIO_V1 S\n" -------->|
 |<-- [len][PCM] [len][PCM] ... ------|   （并行）
 |-- {"type":"mouse",...} ----------->|
 |-- {"type":"key",...} / text ------>|
 |-- {"type":"ping"} ---------------->|
 |<-- {"type":"pong"} ----------------|
 |-- 关闭控制连接 ------------------->|  → 主机关闭视频/音频连接并结束会话
```

---

## 6. 测试脚本

`tests/integration-test.mjs` 是协议级端到端测试（需要 Node.js 18+ 与 Windows PowerShell，用于读取光标位置与播放测试音）：

```powershell
# 带配对码主机（同时验证 BAD_PIN 与 5 次失败锁定）
node tests\integration-test.mjs - 2468 frame.jpg

# 无配对码主机（--no-pin）；参数 "-" 表示忽略 IP 自动发现 / 不使用配对码
# 注意：PowerShell 5.1 会丢弃空字符串参数，所以占位请用 "-" 而不是 ""。
node tests\integration-test.mjs - - frame.jpg
```

第二个参数 `-` 表示不使用配对码（`--no-pin`）。第一个参数为 `-` 表示使用 UDP 发现的第一个主机地址，也可以直接填主机 IP。测试会真实移动本机鼠标（含相对移动）并播放约 3.5 秒测试音，请勿在重要操作期间运行。
