# TVToDesk

在局域网内用 **Android TV** 远程控制 **Windows 电脑桌面** 的小工具：电视上显示电脑画面、播放电脑声音，接上 USB 鼠标/键盘即可像坐在电脑前一样操作 Windows。

- **Windows 主机端**：C# / .NET 8 WinForms 托盘程序，单文件自包含 exe，无需安装 .NET；常驻系统托盘，可查看/复制/重置配对码、开关开机自启、打开配置与日志。
- **Android TV 端**：纯 Java（无 AndroidX/Kotlin 依赖）原生应用，`minSdk 23`，`targetSdk 34`，支持遥控器、USB 鼠标与键盘、触摸屏。
- **协议**：见 [`protocol.md`](protocol.md)。明文局域网协议，仅用于可信的家庭/办公网络。

---

## 功能

| 模块 | 说明 |
|------|------|
| 设备发现 | TV 通过 UDP 47820 广播自动发现局域网内运行主机端的电脑；也支持手动输入 IP 与配对码连接 |
| 配对码 | 主机首次运行生成 4 位随机数字配对码（保存在 `%AppData%\TVToDesk\host.json`）；TV 按主机缓存配对码；同一 IP 连续错误 5 次锁定 30 秒；可用 `--no-pin` 关闭 |
| 单会话 | 同一时间只允许一台 TV 控制；其他连接返回 `BUSY` |
| 画面传输 | 主机 GDI `BitBlt` 截取主屏，按 TV 请求的最大尺寸等比缩放 + JPEG 编码，TCP 47822 推送；TV 使用 `SurfaceView` 硬解渲染，显示比例保持桌面宽高比（两侧/上下留黑边）。新版 TV 在握手时声明 `localCursor:true`，主机不再把鼠标指针烘焙进 15–24 fps 的视频帧，改由 TV 端以输入/刷新率实时绘制本地指针，避免指针跟随视频帧率而卡顿 |
| 画质档位 | 流畅 960×540@24 q55 · 均衡 1280×720@24 q65（默认）· 高清 1920×1080@20 q72；连接后可在工具栏循环切换，主机实时生效无需重连 |
| 声音回传 | 主机通过 NAudio `WasapiLoopbackCapture` 采集系统正在播放的声音，转 48 kHz / 16-bit / 立体声 PCM，TCP 47823 推送；TV 端 `AudioTrack` 低延迟播放，可在工具栏开关。电视开启声音期间，主机临时静音电脑**内置扬声器**（仅限定为内置/板载扬声器端点，蓝牙耳机/蓝牙音箱、HDMI/DP 显示器音频、USB 音频与虚拟声卡均不受影响），关闭电视声音或断开后恢复该扬声器原来的静音状态（原本已静音则保持静音） |
| 鼠标 | 直接模式（绝对坐标，TV 本地指针浮层实时跟随）；捕获模式（Android 8.0+，系统锁住指针并给出相对位移，TV 端累加历史+当前位移换算成归一化绝对坐标，本地指针与电脑指针始终一致，适合 FPS/3D 或需要连续移动的场景） |
| 键盘 | USB 键盘、电视遥控器按键映射为 Windows 虚拟键码发送到电脑；支持字母数字、方向键、F1–F12、Ctrl/Alt/Shift/Win、编辑键、小键盘、媒体键等 |
| 文本输入 | 工具栏“发送文本”可输入任意文字（含中文）直接键入电脑当前焦点窗口 |
| 控制栏 | 全屏视频上方悬浮控制栏：开始控制、画质、声音、发送文本、鼠标模式、隐藏、断开 |
| 托盘常驻 | 主机端安装后自动驻留 Windows 系统托盘：双击查看状态窗口与配对码；右键复制/重置配对码、开关开机自启、打开配置/日志、退出；托盘图标随连接状态变色并弹出气泡提示 |
| 安装/卸载 | 只需 `TVToDesk.exe` 单文件：双击（或 `--install`）经 UAC 安装到 `C:\Program Files\TVToDesk`，`-PerUser` 安装到 `C:\TVToDesk`（无需管理员）；创建开始菜单/桌面快捷方式、HKCU 开机自启、卸载项与仅限本地子网的防火墙规则，然后启动托盘常驻程序；`TVToDesk.exe --uninstall` 卸载 |

---

## 目录结构

```
TVToDesk/
├─ host/TVToDesk.Host/          Windows 主机端（.NET 8 WinForms 托盘程序）
├─ android/                     Android TV 端（Gradle 8.7 + AGP 8.5.2，纯 Java）
├─ scripts/
│  ├─ Add-FirewallRules.ps1     添加 Windows 防火墙入站规则（管理员）
│  ├─ Remove-FirewallRules.ps1  删除上述规则（管理员）
│  ├─ build-all.ps1             一键构建 TVToDesk.exe 与 APK 到 dist/
│  └─ generate-assets.ps1       重新生成 TV banner 与图标 PNG
├─ tests/
│  ├─ integration-test.mjs      协议级端到端集成测试（Node.js）
│  └─ probe-video.mjs           视频帧到达探针
├─ dist/
│  ├─ TVToDesk-1.0.0.apk        Android TV 安装包
│  └─ TVToDesk.exe              主机端单文件 exe（win-x64，自包含，内置安装/卸载）
├─ protocol.md                  通信协议说明
└─ README.md
```

---

## 快速开始

### 1. 电脑端（Windows 10/11 x64）

**方式 A：安装为托盘常驻程序（推荐）**

双击 `TVToDesk.exe`（或在终端执行 `TVToDesk.exe --install`），在 UAC 提示中点击“是”，exe 自身会完成安装：

- 复制自身到 `C:\Program Files\TVToDesk\TVToDesk.exe`；
- 创建开始菜单快捷方式（`TVToDesk Host`、`卸载 TVToDesk Host`）和桌面快捷方式；
- 设置当前用户登录 Windows 后自动启动（`HKCU\...\Run` → `"...\TVToDesk.exe" --tray`）；
- 添加防火墙入站规则（UDP 47820 发现、TCP 47821–47823 控制/视频/音频，仅允许**本地子网**访问）；
- 注册“应用和功能”卸载项（`UninstallString` = `"...\TVToDesk.exe" --uninstall`），并启动托盘常驻程序。

没有管理员权限（或 UAC 不便确认）时，可以改用当前用户安装，安装到 `C:\TVToDesk`，无需管理员权限：

```powershell
dist\TVToDesk.exe -PerUser
```

当前用户安装会创建当前用户的开始菜单/桌面快捷方式、开机自启与卸载项，然后启动托盘常驻程序；防火墙规则需要管理员权限，若电视搜索不到/连不上电脑，请在 Windows 防火墙提示中允许，或以管理员身份运行 `scripts\Add-FirewallRules.ps1`。

卸载可运行 `TVToDesk.exe --uninstall`（会弹出确认框；`--yes` 跳过确认，`--remove-data` 同时删除 `%AppData%\TVToDesk` 下的配置与日志），也可以从开始菜单“卸载 TVToDesk Host”或 Windows 设置 → 应用 → 已安装的应用中卸载。

**方式 B：直接运行（不安装）**

在 `dist` 目录下带参数运行 `TVToDesk.exe`（如 `dist\TVToDesk.exe --console --pin 2468` 用于调试），或已安装目录内运行 `C:\Program Files\TVToDesk\TVToDesk.exe`（无参数时就是托盘程序）。程序默认驻留系统托盘，不显示控制台窗口；第一次运行（尚无 `host.json`）会自动弹出状态窗口显示配对码。再次运行程序或快捷方式会让已运行的实例显示状态窗口，不会启动第二份服务。

> 注意：从下载目录无参数双击 `TVToDesk.exe` 会被视为安装；如果只想临时运行而不安装，请从终端带上运行参数（例如 `--tray` 或 `--console`）启动。

调试时可在终端加 `--console` 附加输出日志：

```
[11:03:09]  OK  TVToDesk Host 1.0.0 已启动（托盘常驻）
[11:03:09] INFO 电脑名称 : My-PC
[11:03:09] INFO 本机地址 : 192.168.1.10
[11:03:09] INFO 配对码   : 4821
[11:03:09] INFO 端口     : UDP 47820 发现 | TCP 47821 控制 | 47822 视频 | 47823 音频
[11:03:09] INFO 视频默认 : 1280×720 @ 24 fps, JPEG 质量 65
[11:03:09] INFO 声音采集 : 已就绪 (WASAPI 回环 → 48 kHz / 16-bit / 立体声)
[11:03:09] INFO 配置文件 : C:\Users\<你>\AppData\Roaming\TVToDesk\host.json
[11:03:09] INFO 运行日志 : C:\Users\<你>\AppData\Roaming\TVToDesk\host.log
```

**系统托盘与状态窗口**

- 启动后常驻任务栏右下角系统托盘（可能需要点击 `^` 展开隐藏图标）；图标带状态点，电视连接后变绿并弹出气泡通知。
- **双击托盘图标**打开状态窗口（标题栏在连接时显示“正在被控制”）：大号显示配对码，并列出运行状态、电脑名称、本机地址、监听端口、声音采集状态、配置文件与运行日志路径；按钮包括“复制配对码 / 重新生成配对码 / 打开配置文件 / 查看日志 / 退出程序”。
- **右键托盘图标**菜单：状态、配对码（点击复制）、本机地址（点击复制）、显示状态窗口、复制配对码、重新生成配对码、开机自动启动（可勾选）、打开配置文件、打开配置文件夹、查看运行日志、退出 TVToDesk Host。
- **关闭或最小化状态窗口**只是隐藏到托盘，程序继续运行；要彻底停止服务请用状态窗口“退出程序”或托盘菜单“退出 TVToDesk Host”。
- 运行日志写入 `%AppData%\TVToDesk\host.log`（超过 2 MB 自动轮换为 `host.log.1`），可从托盘菜单“查看运行日志”直接打开。
- 首次运行自动生成 4 位随机配对码并保存到 `%AppData%\TVToDesk\host.json`；重置配对码后已配对的电视需要重新输入。

命令行选项（`TVToDesk.exe --help`）：

| 选项 | 说明 |
|------|------|
| `--install` | 安装到 `C:\Program Files\TVToDesk`（自动请求 UAC）；从下载目录无参数双击等价于此选项 |
| `-PerUser` / `--per-user` | 安装到 `C:\TVToDesk`（当前用户，无需管理员权限） |
| `--uninstall` | 卸载（`--yes` 跳过确认，`--remove-data` 同时删除配置与日志） |
| `--install-dir <目录>` | 指定安装目录（用于自定义/测试） |
| `--no-desktop-shortcut` / `--no-autostart` / `--no-firewall` / `--no-launch` | 安装时跳过对应步骤 |
| `--silent` | 安装/卸载时不显示结果或确认对话框 |
| `--show` | 启动时同时显示状态窗口（开始菜单/桌面快捷方式使用此参数；首次运行默认显示） |
| `--tray` / `--minimized` | 仅驻留托盘，不弹出窗口（默认行为；开机自启使用 `--tray`） |
| `--console` | 附加到父终端输出日志（调试/集成测试用；不改变托盘常驻行为） |
| `--pin <4-8位数字>` | 本次运行使用指定配对码（首次运行会写入配置） |
| `--reset-pin` | 重新生成随机配对码并保存 |
| `--no-pin` | 关闭配对码校验（仅限完全可信的局域网；首次运行会写入配置） |
| `--name <名称>` | 电视上显示的电脑名称 |
| `--audio on\|off` | 开启/关闭声音回环采集（默认 `on`） |
| `--width/--height/--fps/--quality` | 默认采集参数 |
| `--discovery-port/--control-port/--video-port/--audio-port` | 自定义端口（1024–65535，互不重复） |
| `--config <路径>` | 指定配置文件（默认 `%AppData%\TVToDesk\host.json`） |
| `--help` | 显示帮助；在终端中运行输出到当前终端，双击运行时弹窗显示 |

**防火墙**

- 管理员安装（双击 `TVToDesk.exe` / `--install`）会自动添加入站规则：UDP 47820、TCP 47821/47822/47823，`-Profile Any -RemoteAddress LocalSubnet`（仅本地子网可访问，公网不可访问）。
- `-PerUser` 安装或直接运行 exe 时：如果进程不是管理员，无法写入防火墙规则；首次监听时 Windows 防火墙可能弹出“允许访问”提示，请勾选当前网络并允许；如果没有弹出或电视仍搜索不到，以管理员身份运行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Add-FirewallRules.ps1
```

- 说明：Windows 防火墙自动放行的规则只针对当前网络配置文件（专用/公用），切换到另一类网络后可能失效；建议用上述脚本写入固定规则。移除规则：`scripts\Remove-FirewallRules.ps1`。

> 安全提示：协议为局域网明文（无加密），配对码仅用于防止误连。请只在受信任的家庭/办公局域网使用，**不要**把上述端口映射到公网。主机端需要保持交互式桌面会话（锁屏/切换用户/UAC 安全桌面期间无法截屏或注入输入）。

### 2. Android TV 端

安装 `dist\TVToDesk-1.0.0.apk`（当前用 Android 调试签名打包，适合侧载/自用；如需上架请换成自己的签名）。

```powershell
# 电视开启“开发者选项 / USB 调试”后，用 adb 安装（局域网 adb 或 USB）
adb connect <电视IP>:5555
adb install -r dist\TVToDesk-1.0.0.apk
```

也可以用 U 盘安装（电视上打开文件管理器点击 APK），或通过 `adb push dist\TVToDesk-1.0.0.apk /sdcard/` 后在本机安装。安装后应用会出现在 Android TV 主屏幕应用列表中（含 Leanback 启动入口、TV banner 与图标）。

### 3. 连接与操作

1. 电视与电脑连接同一路由器/交换机（同一局域网，最好是有线或 5 GHz Wi‑Fi）。
2. 打开电视上的 **TVToDesk**，等待列表出现电脑（通常 1–2 秒）。
3. 用遥控器方向键选中电脑按 OK（USB 鼠标也可以直接点击；长按条目可查看详情或清除已保存的配对码）。
4. 首次连接需要配对码：输入电脑端控制台显示的 4 位数字（输入后会被记住，下次直接连接）。在电视软键盘上输入完成后，按软键盘的 **↵ / 完成** 键提交；也可以按返回键收起软键盘，再按方向键↓把焦点移到“连接”按 OK。
5. 也可以点击“手动连接 IP”，输入电脑 IP 与配对码连接（适用于跨网段、不能广播发现的环境）。
6. 右上角“设置”可选择默认画质与是否默认播放电脑声音。
7. 断开连接返回主界面后，焦点会回到电脑列表（选中原来的电脑，直接按 OK 即可重连）。

进入远程画面后，左上角显示控制栏：

| 按钮 | 作用 |
|------|------|
| `▶ 开始控制` | 隐藏控制栏，把遥控器/键盘/鼠标输入发送给电脑 |
| `画质: 流畅/均衡/高清` | 循环切换画质档位（实时生效） |
| `声音: 开/关/连接中…/不可用` | 开启或关闭电脑声音回传（会记住选择） |
| `发送文本` | 输入文字（支持中文）发送到电脑当前窗口 |
| `鼠标: 直接/捕获` | 切换鼠标模式（捕获模式需 Android 8.0+） |
| `隐藏` | 隐藏控制栏 |
| `断开` | 结束会话并返回设备列表 |

**开始控制之后**：

- **遥控器 / USB 键盘**：按键直接发给电脑。方向键 = 方向键，OK/Enter = Enter，返回键短按 = **Esc**，返回键长按 = 显示控制栏（不发送 Esc）；菜单键切换控制栏显隐。
- **连续按两次返回键 = 退出远程控制**：第一次短按按原有逻辑处理（控制栏可见时隐藏控制栏，控制中则发送 Esc），屏幕底部提示“再按一次返回键退出远程控制”；**2 秒内再短按一次**即断开当前远程会话并返回设备列表（提示“已退出远程控制”）。长按、按其他键或超过 2 秒后窗口失效，不会误退出。
- **工具栏隐藏后**，方向键等不再用于电视界面导航，全部直通电脑。
- **音量键** 始终由电视系统处理（不发送给电脑）。
- **USB 鼠标（直接模式）**：TV 用本地指针浮层（`CursorView`）按输入/显示刷新率实时绘制箭头并隐藏系统指针，主机不再把指针画进视频；鼠标移出视频区域（黑边）时忽略移动；指针位置以视频矩形归一化为 0..1 发给电脑，点击事件会先把新位置发给电脑再发按键，因此点击总是落在指针所在位置。滚轮 = 垂直滚动，Shift/倾斜滚轮可水平滚动；支持左/右/中键和侧键 X1/X2。部分 Android TV 固件会把 USB 鼠标右键在系统输入层合成为 `KEYCODE_BACK`（而不是 `ACTION_BUTTON_PRESS`）：应用识别出来源为鼠标的返回键并按右键转发给电脑，不会触发“返回键 = Esc / 双击退出”；控制栏可见时按鼠标右键仅隐藏控制栏；遥控器和键盘的返回键行为保持不变。
- **触摸屏**（如电视支持）：在视频区域内触摸拖动 = 鼠标左键拖动。
- **鼠标捕获模式**（`鼠标: 捕获`，Android 8.0+）：系统锁住鼠标并交付相对位移事件；TV 端把历史样点与当前样点的位移相加（按钮伴随事件不重复累加），换算成归一化绝对坐标后驱动本地指针并发送绝对 `move`，因此不再受 Windows“提高指针精确度”曲线影响，也不会和电脑指针错位；适合需要大范围连续移动或游戏场景。长按返回键或按菜单键退出捕获并显示控制栏。
- 工具栏显示时，方框高亮表示当前焦点，方向键 + OK 操作工具栏；也可以点击左上角“控制栏 ▾”小标签重新显示。
- 离开远程界面（回到主屏幕/切换应用）会自动断开会话。

**默认快捷键**（工具栏隐藏时）：

| 电视遥控器/键盘按键 | 发送到 Windows |
|---------------------|----------------|
| 方向键 / OK / Enter | ↑ ↓ ← → / Enter |
| 返回键短按 | Esc（同时底部提示“再按一次返回键退出远程控制”） |
| 返回键短按两次（2 秒内） | 退出远程控制，返回设备列表（不向电脑发送第二次 Esc） |
| 菜单键 / 返回键长按 | 显示/隐藏控制栏（不发给电脑） |
| A–Z、0–9、F1–F12 | 对应字母数字键、功能键 |
| Ctrl / Alt / Shift / Win（USB 键盘） | 对应修饰键 |
| Del / Backspace 退格 / Tab / 空格 / Home / End / PgUp / PgDn | 对应 Windows 键（USB 键盘 Backspace = Windows 退格键，Del = Delete） |
| 媒体播放/暂停、上一曲/下一曲、停止 | 对应媒体键 |
| 音量 +/−/静音 | 不发送，由电视系统调节音量 |

> 中文等非 ASCII 字符请使用工具栏“发送文本”发送（主机通过 `KEYEVENTF_UNICODE` 键入，不受输入法影响）。

---

## 从源码构建

环境要求：

- Windows 10/11 x64
- .NET 8 SDK（构建主机端）
- JDK 17（构建 Android 端）
- Android SDK：`platforms;android-34`、`build-tools;34.0.0`；`ANDROID_HOME`（或 `android\local.properties` 中的 `sdk.dir`）指向 SDK
- Gradle 使用仓库内的 wrapper（`android\gradlew.bat`，Gradle 8.7，AGP 8.5.2；首次构建需联网下载依赖）

一键构建并输出到 `dist\`：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-all.ps1
# 如 dotnet 不在 PATH：
powershell -ExecutionPolicy Bypass -File scripts\build-all.ps1 -DotnetExe 'C:\Program Files\dotnet\dotnet.exe'
```

或分别构建：

```powershell
# 主机端：自包含单文件 exe
dotnet publish host\TVToDesk.Host\TVToDesk.Host.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o dist

# Android 端：生成 APK
cd android
.\gradlew.bat assembleRelease --no-daemon
copy app\build\outputs\apk\release\app-release.apk ..\dist\TVToDesk-1.0.0.apk
```

说明：主机端只输出单个 `dist\TVToDesk.exe`（内置安装/卸载：双击或 `--install` 安装到 `C:\Program Files\TVToDesk`，`-PerUser` 安装到 `C:\TVToDesk`，`--uninstall` 卸载），不再生成 zip 安装包与独立脚本。`PublishSingleFile` 时包含 `System.Drawing.Common` 所需的本地库，因此 exe 首次启动会把几个原生 DLL 解压到 `%TEMP%\.net\TVToDesk.Host\` 后运行，这是 .NET 单文件自解压的正常行为。发布版 APK 为方便侧载使用 Android 调试签名（`signingConfigs.debug`），替换 `android\app\build.gradle` 中的签名配置即可用自己的证书打包。

托盘图标由程序运行时绘制（`host\TVToDesk.Host\AppIcon.cs`，蓝色显示器 + 状态点：等待连接为琥珀色、正在被控制为绿色），exe 文件图标来自 `host\TVToDesk.Host\app.ico`。

### GitHub Actions 自动构建

`.github/workflows/release.yml` 在推送到 `main`、推送 `v*` 标签或手动触发（`workflow_dispatch`）时自动执行：

1. `build-host`（Windows runner）：用 .NET 8 发布单个 win-x64 自包含 `TVToDesk.exe`（调用 `scripts\build-all.ps1 -SkipAndroid`）；
2. `build-android`（Ubuntu runner，JDK 17 + Android SDK platform/build-tools 34）：`gradlew assembleRelease` 生成发布版 APK；
3. `release`：把 `TVToDesk-1.0.0.apk` 与 `TVToDesk.exe` 附加到 GitHub Release（`main` 推送对应 `v1.0.0`，标签推送对应同名标签，重复运行会覆盖更新已有附件）。

重新生成图标/TV banner：`powershell -ExecutionPolicy Bypass -File scripts\generate-assets.ps1`。

---

## 测试

`tests\integration-test.mjs` 是协议级端到端测试，直接以 TCP/UDP 客户端身份连接主机端，覆盖：UDP 发现与字段、握手（含 `localCursor:true`）、`welcome`、`BUSY` 拒绝、`ping/pong`、视频 JPEG 帧（尺寸/宽高比/帧率）、运行时 `config` 改分辨率、鼠标绝对/相对移动与快速连续绝对移动突发（60 次约 70 Hz 移动后校验最终落点与心跳响应，全部通过 Windows 光标位置验证）、WASAPI 回环音频 PCM（播放 440 Hz 测试音并检查峰值）、会话结束后视频流关闭、配对码错误与 5 次失败锁定（仅带 PIN 模式）。

```powershell
# 启动主机（默认托盘常驻；--console 把日志输出到当前终端；测试完从托盘菜单退出）
.\dist\TVToDesk.exe --pin 2468 --config C:\temp\host-test.json --tray --console

# 另开终端运行测试（第一个 "-" 表示自动使用 UDP 发现的主机地址；测试会移动鼠标并播放测试音）
node tests\integration-test.mjs - 2468 frame.jpg

# 无配对码主机（--no-pin）：配对码参数同样用 "-" 占位
node tests\integration-test.mjs - - frame.jpg
```

### 已验证 / 未验证

| 项目 | 状态 |
|------|------|
| 主机端编译、单文件发布、真实运行 | ✅ 已验证（`--help`、带 PIN 与 `--no-pin` 两种启动方式；WinExe 无控制台窗口，托盘图标在任务栏通知区可见） |
| 主机端托盘化 | ✅ 已验证：首次运行/`--show` 弹出状态窗口（96DPI 540×636，200% 缩放下清晰无错位；连接后状态卡变绿并显示“正在被 MiTV-ASTP0 控制”）；快捷方式/二次启动唤起已有实例（第二个进程立即以 0 退出，单进程单实例）；关闭窗口仅隐藏到托盘且进程与端口保持，再次运行快捷方式恢复显示；托盘图标在任务栏通知区可见；运行日志写入 `%AppData%\TVToDesk\host.log`。右键菜单（复制/重置配对码、自启勾选、打开配置/日志、退出）已实现并随构建编译，菜单逐项点击与系统剪贴板弹窗未做自动化测试 |
| 安装/卸载（内置在 TVToDesk.exe） | 代码已实现：双击 `TVToDesk.exe` 或 `--install`（UAC）安装到 `C:\Program Files\TVToDesk`，`-PerUser` 安装到 `C:\TVToDesk`；创建开始菜单/桌面快捷方式、HKCU 开机自启、卸载项、仅限本地子网的防火墙规则并启动托盘常驻程序；`--uninstall` 卸载（保留配置与日志，支持 `--remove-data`）。本机编译验证通过，完整管理员安装/卸载需在有 UAC 的桌面环境实测 |
| 发现 / 握手 / BUSY / 心跳 / 实时改画质 / 鼠标注入 / 截屏 JPEG / 回环音频 / 会话清理 / 配对码锁定 | ✅ 集成测试通过（带 PIN **20 项全过**；本机 1280×720 档 ~17 fps）：在原有 18 项基础上新增“60 次约 70 Hz 连续绝对移动突发后落在最终位置”和“突发后控制通道仍响应 ping”2 项；**最终安装版 `C:\Program Files\TVToDesk\TVToDesk.Host.exe`（SHA256 前缀 `F08EF9EC2FD5B826`，与 `dist` 一致）复测同样 20 项全过**（握手带 `localCursor:true` → 主机日志“本地指针”，视频 17.0 fps，鼠标绝对/相对/突发、回环音频峰值 16003、会话结束流关闭、PIN 锁定）；无 PIN 分支本次未复测。真实电视 MiTV-ASTP0 连接安装版正常（1920×1080@20 q72，约 15 fps，日志含“本地指针”且无异常断开） |
| 鼠标流畅度优化（本地指针） | ✅ 真机验证（MiTV-ASTP0 + 安装版主机 + 最终 APK）：主机日志确认会话为“本地指针”（视频帧不再烘焙鼠标）；直接模式下用系统级注入的 `SOURCE_MOUSE` 悬停/点击事件验证：TV 本地箭头绘制在新位置（如 tip 700,400 / 1600,900），主机光标按归一化坐标 1:1 落在对应位置（逻辑坐标 503,333 / 1253,750）；连续 40 次悬停与 20 次悬停后点击均落在最终位置（点击日志坐标与期望一致，无“旧位置点击”）；箭头仅重绘旧/新矩形，移动后旧位置无残影（修复了小视图 `setTranslationX/Y` 在该电视上只重绘不显示新位置的问题）。捕获模式下用系统级注入的 `SOURCE_MOUSE_RELATIVE` 事件验证：相对位移（172,0）→ TV 箭头与主机光标同时移动对应归一化距离；`MOVE(50,20,右键按下)+BUTTON_PRESS(重复同坐标)` 只累加一次（若旧实现会双倍累加到 1772,740 / 1380,610，实测为 1722,720 / 1355,600）；`DOWN+UP` 左键按下/抬起的点击坐标精确落在新位置（1430,629）；右键按下状态已确认由 TV 正确发送并到达主机（主机日志 `button right down=True`，本机另有全局鼠标钩子拦截注入的右键，未做端到端右键断言） |
| 遥控器按两次返回键退出远程 | ✅ 真机验证（最终 APK）：控制栏可见时短按返回 → 隐藏控制栏并显示底部提示“再按一次返回键退出远程控制”2 秒；控制中短按返回 → 发送 Esc 并显示同样提示，会话保持、2 秒后提示自动消失；2 秒内再次短按（adb `input keyevent 4 4` 快速双击；也覆盖了从控制栏可见状态、控制中状态以及捕获模式发起的双击）→ 立即回到 `MainActivity`、主机日志记录“会话结束”；长按返回的 450ms 路径逻辑保留（adb `keyevent --longpress` 不能模拟真实按住 450ms，仍属未物理验证项） |
| 断联修复（长时间连续控制） | ✅ 已验证：工具栏隐藏（“控制中”）后通过 adb 连续注入 140 次方向键（约 118 秒），电视始终停留在 `RemoteActivity`，主机日志视频统计持续输出（17.2 fps）且会话未结束；修复前旧心跳逻辑在持续输入时约 15 秒必然超时断开 |
| 安装版安全/防火墙 | ✅ 管理员安装已写入固定规则组 `TVToDesk Host`：4 条规则 `-Profile Any -RemoteAddress LocalSubnet`（仅本地子网，公网不可访问），`Program=Any`，端口取自 `host.json`（默认 UDP 47820、TCP 47821–47823）；原 `C:\TVToDesk` 与开发目录 exe 的自动放行规则中 `C:\TVToDesk` 两条已清理（开发目录 `dist\host` 的两条 Public 规则仍保留，仅影响该开发 exe，不影响安全边界）；`Add-FirewallRules.ps1` / `Remove-FirewallRules.ps1` 使用同一规则组与作用域 |
| Android 工程编译、APK 生成、签名校验、Manifest/launcher/banner 检查 | ✅ 已验证（AGP `assembleRelease`、`aapt2 dump badging`、`apksigner verify`） |
| Android TV 模拟器端到端（AOSP Android TV API 30 x86，1920×1080，Android 11） | ✅ 已验证：安装启动、UDP 发现电脑、PIN 输入/缓存/自动登录、错误 PIN 提示与重新输入、实时视频显示、工具栏画质循环（流畅/均衡/高清切换不重连）、声音开关、发送文本（输入框 → Windows 窗口）、按键注入（字母/方向键）、返回键短按 = Esc、菜单键切换工具栏、鼠标捕获模式进入与退出、断开返回列表并结束主机会话 |
| 真实 Android TV 端到端（小米电视 MiTV-ASTP0，Android 9 / API 28，1920×1080，搜狗 TV 输入法；电视 `192.168.1.4` ↔ 电脑 `192.168.1.10`） | ✅ 已验证：adb 安装/启动、UDP 发现电脑、搜狗输入法输入配对码并按 ↵ 连接、记住配对码后列表一键直连、实时画面（均衡 ~17 fps；三档画质循环切换，主机即时生效且不重连）、声音开关（TCP 47823 连接/断开，回环播放测试音时电视 `audio_flinger` 显示 48 kHz 活跃音轨）、发送文本（对话框输入 ASCII → Windows 当前焦点窗口收到，探针文本框实测写入）、方向键注入（下/左 → VK_DOWN/VK_LEFT）、返回键短按 → Esc、返回键隐藏工具栏、菜单键切换工具栏、鼠标捕获模式进入/退出（`dumpsys input` 显示 Pointer Capture Enabled: true）、手动连接对话框（IP 输入框 → D-pad↓ → 配对码输入框）、断开返回列表且焦点回到设备列表、主机会话结束且端口连接关闭；全程 logcat 无崩溃/`FATAL EXCEPTION` |
| 真实电视声音实际出声 | ❔ 待用户确认：TV 端音轨活跃与主机回环采集已验证，但无法代替人耳确认电视扬声器实际出声 |
| 真机 USB 鼠标/键盘、触摸拖动、遥控器返回键长按 450ms | ❌ 未物理验证：联调现场未接真机 USB 鼠标/键盘，adb 无法精确模拟 450ms 长按；鼠标直接/捕获两条输入路径已改用系统级注入的 `MotionEvent`（`SOURCE_MOUSE` 与 `SOURCE_MOUSE_RELATIVE`，含历史坐标与按钮伴随事件）在真机上验证，见上两行 |
| 真机中文输入法输入并发送中文 | ❌ 未在真机实测（adb 仅注入 ASCII 字符）；中文/Unicode 文本注入链路已由协议探针与模拟器验证 |
| 中文/Unicode 文本注入（含换行） | ✅ 已验证（经控制协议发送，Windows 文本框收到“中文测试 ABC 123 / 第二行😀”） |
| 声音实际出声（电视扬声器） | ❔ 待用户确认（模拟器以 `-no-audio` 运行；真机已确认音频通道与 48 kHz 活跃音轨） |

调试过程中已修复：

- **真机 USB 鼠标右键 / 键盘 Backspace**：① Android 的物理键盘 Backspace 上报为 `KEYCODE_DEL`，旧 `KeyMap` 把它和 `KEYCODE_FORWARD_DEL` 一起映射成 Windows `VK_DELETE`（0x2E），导致退格变成向后删除；现 `KEYCODE_DEL → VK_BACK`（0x08）、`KEYCODE_FORWARD_DEL → VK_DELETE`（0x2E），`KEYCODE_BACK` 兜底映射为 `VK_ESCAPE`。② 部分 Android TV 固件在输入层把 USB 鼠标右键合成为带鼠标来源（`SOURCE_MOUSE`）的 `KEYCODE_BACK` 按键事件，`ACTION_BUTTON_PRESS` 根本不会到达应用，旧逻辑会把它当遥控器返回键发送 Esc，双击还会退出远程控制；现 `RemoteActivity.dispatchKeyEvent` 识别鼠标来源的 BACK 并按鼠标右键（`BUTTON_SECONDARY`）转发，与 `getButtonState()` 的按钮路径共用同一份 `sentButtonMask` 去重状态，遥控器/键盘的返回键行为不变。

- 切换更高画质时复用旧尺寸 `inBitmap` 导致解码崩溃（`RemoteView.decode`）。
- 电脑静音时声音按钮一直显示“连接中…”（`AudioClient` 握手后即回调 `onAudioStarted`）。
- 真机对话框输入框会吞掉方向键，导致 D-pad 无法下移到“连接/发送”按钮，且搜狗 TV 输入法点 ↵ 不提交（`UiUtils.wireDialogEditor` 统一处理输入框的 D-pad 上/下焦点切换、IME 完成/↵ 与硬件 Enter 提交，覆盖配对码、配对码错误、手动连接、发送文本四个对话框）。
- 从远程会话断开返回主界面后焦点落在右上角“设置”而非设备列表（`MainActivity` 在返回时等待窗口焦点稳定后把焦点放回设备列表，直接按 OK 可重连）。
- **连接并操控几分钟后自动断联**：`ControlClient` 旧实现只在发送队列空闲 ≥ 4 秒时才发心跳 `ping`。用户持续移动/点击 USB 鼠标或按键时发送队列一直非空，`ping` 长期发不出去，主机侧收不到任何数据 → 读线程 15 秒超时关闭会话 → TV 弹出“连接超时（电脑端无响应）”并退回主界面。现改为**独立时钟每 4 秒发送 `ping`**（不受发送队列是否空闲影响），同时记录最后收到主机数据的时间用于准确提示“连接超时（N 秒未收到电脑响应）”。写线程按定时器+队列条件变量唤醒，一次 `write` 批量发送当前积压；队尾连续的鼠标移动会合并为最新位置（不越过按键/点击，队列上限 256 条）。实测连续按键控制 118 秒会话保持不断开。
- **鼠标移动不连贯 / 点击位置跳动**：① 旧实现由主机把鼠标指针画进 15–24 fps 的 JPEG 视频，TV 又隐藏系统指针，指针反馈被视频帧率与解码延迟支配。现主机在 `hello.localCursor=true` 时不再把指针画进视频，TV 用全屏 `CursorView` 每次输入都只重绘旧/新箭头矩形，按输入与显示刷新率流畅移动；指针位置以归一化坐标驱动本地箭头并发送绝对 `move`，两边始终对齐。② 鼠标捕获模式下旧代码对所有 `MotionEvent`（包括系统为同一样本合成的 `BUTTON_PRESS/BUTTON_RELEASE`）都累加 `getX()/getY()`，点击时位移被双倍累加造成跳动，且丢弃了批量历史样点。现只对携带新位移的主事件（`MOVE`/`DOWN`/`UP`）累加“历史样点 + 当前样点”，相对位移换算成归一化绝对坐标后发送绝对 `move`，不再受 Windows 指针加速曲线影响。③ 直接模式点击前先更新指针位置再发送按钮状态，避免点击落在旧位置；按钮事件按 `getButtonState()` 逐位比较，不会重复按下/抬起。
- **遥控器按两次返回退出远程**：新增 2 秒双击窗口与底部提示 `back_hint`：第一次短按仍按原逻辑隐藏控制栏或发送 Esc，并提示“再按一次返回键退出远程控制”；2 秒内第二次短按立即断开并返回设备列表（提示“已退出远程控制”）。长按触发后清零窗口，避免长按松开或之后单按被误判为双击。
- 托盘状态窗口在高 DPI（200%）下因 `AutoScaleMode` 与字号叠加导致布局错位，改为 96-DPI 设计坐标 + 按系统 DPI 手动缩放后显示正常；二次启动不再弹出阻塞的提示框，而是静默通知已运行实例显示状态窗口并退出。
- **电视开启声音时仅静音电脑内置扬声器**：电视播放电脑声音期间，主机自动把电脑**内置扬声器**静音，只从电视出声；电视关闭声音（音频 TCP 断开）或会话结束后恢复该扬声器原来的静音状态（原本已静音则保持静音）。实现（`AudioStreamer.MuteBuiltInSpeakers/UnmuteBuiltInSpeakers`，引用计数以兼容音频流重连）：枚举活动渲染端点，按 `PKEY_AudioEndpoint_FormFactor == Speakers(1)` 且名称不含 bluetooth/蓝牙/耳机/USB/HDMI/Display/NVIDIA/AMD/虚拟声卡等关键字筛选出内置扬声器并记录原静音状态；蓝牙耳机/蓝牙音箱、HDMI/DP 显示器音频、USB 音频与虚拟声卡均不受影响继续出声；进程退出时兜底恢复。已验证本机内置扬声器 `Cirrus Logic XU (with APO Extensions)` 被判定为内置且静音/恢复往返正确（`Mute=True → False`）。
- **接在电脑上的 USB 鼠标移动时 TV 指针不同步**：`localCursor:true` 模式下主机不再把光标画进视频，而 TV 只在自己的输入事件里更新本地指针，因此电脑本机鼠标移动时电视画面上的指针静止不动。现主机在本地指针模式下启动 `TVToDesk-Cursor` 线程（约 66 Hz 轮询 `GetCursorInfo`），仅当主屏归一化坐标或光标可见性变化时经控制通道下发 `{"type":"cursor","x":..,"y":..,"visible":..}`（`ScreenCapture.TryGetCursorState`）；TV 端 `ControlClient` 读取该消息并在主线程回调 `Callback.onCursor`，`RemoteActivity.handleHostCursor` 更新 `pointerNx/Ny` 与 `CursorView` 位置/可见性（`CursorView` 同时把系统指针图标设为 `TYPE_NULL` 避免出现双指针）。TV 自己刚发送的绝对移动在 400 ms 内忽略主机回显，避免指针被旧位置拉回；控制栏显示期间只同步状态不显示指针，进入控制后立即定位到电脑真实光标处。

已知限制：

- 明文协议，仅限可信局域网；默认端口为固定值。
- 单会话：同一时间仅一台电视可控制。
- 电视进入屏保/回到主界面/切换应用时，TV 端按设计调用 `onStop()` 主动断开；电脑休眠、睡眠或 Wi‑Fi 断线也会断开，恢复后重新连接即可。
- 安装到 `C:\Program Files\TVToDesk` 需要管理员 UAC 授权；无法授权时使用 `TVToDesk.exe -PerUser` 安装到 `C:\TVToDesk`（功能相同，仅当前用户可用），非管理员会话无法写入防火墙规则，需以管理员身份运行（或运行 `scripts\Add-FirewallRules.ps1`），且在首次监听时允许 Windows 防火墙弹窗；Windows 自动生成的放行规则只覆盖当前网络配置文件。
- `TVToDesk.exe --uninstall` 默认保留 `%AppData%\TVToDesk` 下的配置与日志（加 `--remove-data` 才删除）。
- Windows 锁屏界面、UAC 弹出窗口、切换用户界面下无法截屏或注入输入（`SendInput` 会被系统拒绝，主机端日志会提示）。
- 电脑静音或没有程序播放声音时，回环采集不产生音频数据。
- 主机端截屏 + JPEG 编码为单线程 GDI，实际帧率取决于电脑 CPU（集成测试机器上 1280×720 档约 8–15 fps；帧率是目标上限而非保证值）。4K/高 DPI 屏幕请根据性能选择画质档位。
- 新版 TV 的直接/捕获模式都发送归一化绝对坐标，不受 Windows“提高指针精确度”曲线影响；仅旧版 TV 的捕获模式仍发送 `moveRel`（主机继续兼容），移动距离会被系统指针加速略微放大。捕获模式下若系统把指针捕获交给其它窗口或长按/菜单键退出捕获，会回到直接模式并显示控制栏。
- 仅支持主显示器（Primary）；多显示器/高 DPI 混合缩放未做专门处理（主机端已启用 Per-Monitor DPI 感知）。
- APK 使用调试签名，未做代码混淆/加固。
- 文本输入为逐字符 Unicode 注入，不模拟输入法候选流程；极少数只接受物理按键扫描码的程序可能不响应（常见应用、记事本、浏览器、Office 等均可）。
