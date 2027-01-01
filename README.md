<div align="center">

<img src="assets/icon-256.png" width="128" alt="MuMuLink logo"/>

# MuMuLink

**安卓掌机 → PC 影像终端**：把掌机画面与声音低延迟投到电脑，并能用电脑反向操作掌机。

<sub>简体中文 | [English](README.en.md)</sub>

</div>

> **直接下载即用（傻瓜包）**：[Releases](https://github.com/sd5212146/MuMu_Link/releases/latest) 里的 `MuMuLink-v0.7.2-win-x64.zip`，解压后双击 `MuMuLink.exe` 即可，不用装 .NET、不用装 adb。
>
> **安卓接收端（单独项目）**：把掌机画面投到安卓电视 / 便携屏的接收端 App，已拆到独立仓库 [MuMuLink-Receiver](https://github.com/sd5212146/MuMuLink-Receiver)，Release 页可直接下 `MuMuLink-Receiver.apk`（超分 FSR + 插帧 + HUD + 双语，App 内自带中英「使用说明」页，电视端不用装电脑；两台屏同框的实拍见下方「真机实拍」）。
>
> **帧生成插件（单独 ZIP）**：同页附件 `MuMuLink-LSFG-Lossless-3.2.2.zip` 是程序当前用到的补帧着色器 DLL（`Lossless.dll`）；想用「帧生成 → 小黄鸭」方案时把它解压到 `MuMuLink.exe` 旁边（或 `runtime\` 里）即可，程序会自动识别。不需要补帧可不下载。
>
> **Switch 投屏插件（单独 ZIP，第三方）**：同页附件 `MuMuLink-SysDVR-v6.3.zip` 是给破解版 Switch 用的 SysDVR（原作者 exelix11，GPL-2.0，**不是本项目写的**，只是转载打包方便使用）。不投 Switch 可不下载。
>
> **图文操作指南**：[`docs/guide.html`](docs/guide.html) —— 双击即可离线打开的单页指南（三步上手 / 界面认识 / 参数怎么选 / 常见问题排查 / 可打印）。
>
> **Switch 投屏教程**：[`docs/Switch-SysDVR.md`](docs/Switch-SysDVR.md) —— 破解版 Switch（SysDVR）从 Switch 上设置到电脑连接，一页看完。
>
> **发帖用的功能说明长图**：[`docs/img/promo.png`](docs/img/promo.png)（源文件 `docs/promo.html`）。里面的游戏画面全部是「在电脑上跑 MuMuLink 玩掌机游戏」时的程序窗口实拍。

---

## 先看一眼

[![功能说明长图](docs/img/promo.png)](docs/img/promo.png)

<p align="center"><sub>▲ 功能说明长图（点图放大；源文件 docs/promo.html）</sub></p>

<table>
  <tr>
    <td width="50%"><img src="docs/img/promo-game-brotato.jpg" alt="《Brotato》实拍"></td>
    <td width="50%"><img src="docs/img/promo-game-d2r.jpg" alt="《暗黑破坏神 II：重制版》实拍"></td>
  </tr>
  <tr>
    <td align="center"><sub>《Brotato》—— 在电脑上跑 MuMuLink 玩掌机游戏，程序窗口实拍</sub></td>
    <td align="center"><sub>《暗黑破坏神 II：重制版》—— 程序窗口实拍</sub></td>
  </tr>
</table>

### 真机实拍（手机随手拍的桌面场景，不是渲染图）

<table>
  <tr>
    <td width="62%"><img src="docs/img/real-trio.jpg" alt="掌机 + 电脑 + 第二块屏实拍"></td>
    <td width="38%"><img src="docs/img/real-switch.jpg" alt="Switch 投屏实拍"></td>
  </tr>
  <tr>
    <td align="center"><sub>一台掌机同时投到 <b>电脑</b> 和 <b>第二块屏</b>（安卓接收端 App）</sub></td>
    <td align="center"><sub>破解版 Switch（SysDVR）投到电脑</sub></td>
  </tr>
</table>

<img src="docs/img/real-flow.jpg" width="760" alt="补帧实拍">

<p align="center"><sub>▲ 开着「小黄鸭」补帧实拍：窗口右下角状态条直接给出帧率 / 管线延迟 / 分辨率，掌机自己的屏幕照常显示</sub></p>

<img src="docs/img/01-window.jpg" width="760" alt="MuMuLink 主窗口">

<p align="center"><sub>▲ 主窗口：顶部菜单 + 投屏画面 + 底部状态栏（完整图解见 docs/guide.html）</sub></p>

---

## 它解决什么问题

掌机屏幕太小、喇叭太弱。MuMuLink 让掌机当"无屏主机"，电脑当显示器 + 音响 + 控制器：

- 画面走数据线或 WiFi 投到 PC，**实测稳定 60fps、本机管线延迟 1.5 ms**（解码 ~1 ms + 上屏 ~0.5 ms）
- 掌机声音同步到 PC 喇叭（48 kHz 立体声），可调缓冲与声画偏移；**开关勾选/取消 2~4 秒立即生效，不用重连**
- 画面不够流畅或不够清楚时：
  - **帧生成**（「画面 → 帧生成」）：在电脑上把两张画面之间插上中间帧，30~40 帧的游戏能顺到 60~80 帧；三种方案可选——**帧混合（默认）** / 内置光流 / 小黄鸭（需自备 `Lossless.dll`）。默认关，开启时会提示延迟会稍微增加一点；「画面 → 高级设置…」右列里三种方案的设置项已经分块摆开、组间留空，选了哪个方案就只看那一组
  - **超分辨率（FSR 1.0）**（「画面 → 超分辨率（FSR）」）：把低分辨率画面智能放大到窗口大小，比普通拉伸更清楚、边缘更利；高级设置里有独立的「超分锐化」滑块，默认关
  - **一键设置**（「画面 → 一键设置」）：默认是速度优先（两者关）；选「画质优先」会自动打开帧生成和超分，选「速度优先」会自动关上
- 实时数据（HUD）默认打开、默认在右上角（可在「画面 → 高级设置… → 显示实时数据与位置」里改或关闭）
- 电脑上可以用 **鼠标当手指点击**、**键盘按键**、**Xbox 类手柄直通**（在安卓侧虚拟成一个原生手柄）
- 没手柄也能玩：**电脑键盘也能当手柄**——在「关于 → 其他设置… → 按键设置…」里给每个手柄键绑一个键盘按键，布局支持 **Xbox / Switch** 两种（Switch 布局按任天堂的位置手感对应）
- 想更清晰或更流畅：在「画面 → 高级设置… → 掌机输出分辨率…」里直接改**掌机自己的分辨率**（1.5 倍 / 2 倍 / 低配 / 自定义），随时一键「恢复原始」
- 折叠屏 / 翻盖机也能用：在「画面 → 高级设置… → 投屏屏幕」选**自动**（哪块屏亮就投哪块，合盖投外屏、展开投内屏，翻盖自动切换），也可以手动固定投内屏或外屏
- 掌机自己的物理按键照常可用——按键不绕道电脑，延迟最低
- 破解版 Switch 也能投：顶部菜单「连接 → 连接 Switch」，通过第三方 SysDVR（网络模式）把 Switch 游戏画面（720p30）和声音投到电脑；弹窗里带 11 步图文教程，详见 [`docs/Switch-SysDVR.md`](docs/Switch-SysDVR.md)
- 不需要 root，不需要在掌机上安装任何 App

## 下载即用（傻瓜包）

1. 打开 [Releases](https://github.com/sd5212146/MuMu_Link/releases/latest) 下载 `MuMuLink-v0.7.2-win-x64.zip`（约 69 MB），整个解压到任意文件夹（例如 `D:\MuMuLink\`）
2. 掌机：打开「开发者选项 → USB 调试」，用数据线连电脑，在掌机弹窗里点「允许」
3. 双击 `MuMuLink.exe` → 顶部菜单「连接 → 有线连接」

包内内容：`MuMuLink.exe`（自包含单文件，Win10/11 64 位，不用装 .NET）、`runtime\`（adb + scrcpy-server + 解码库，请勿删）、`MuMuLink-promo.png`、`使用说明.txt`。首次运行时 Windows 可能弹 SmartScreen 蓝框，点「更多信息 → 仍要运行」。需要小黄鸭补帧时，再下载同页的 `MuMuLink-LSFG-Lossless-3.2.2.zip`，把里面的 `Lossless.dll` 解压到 `MuMuLink.exe` 旁边即可。

## 从源码构建

需要 .NET 8 SDK（Windows 10/11 x64）。仓库根目录的 `build.bat` 是纯英文一键脚本（优先用 `DEV\ins\dotnet\dotnet.exe`，找不到就用 PATH 里的 `dotnet`）：

| 命令 | 作用 |
|---|---|
| `build.bat` | 编译 Debug 版 |
| `build.bat run` | 编译并启动 |
| `build.bat package` | 重新打出自包含发布包 `release\*.zip`（需要本地 `DEV\ins` 里的便携 SDK 与 scrcpy/platform-tools） |

等价的手工命令：

```powershell
# 1. 掌机开启 USB 调试并授权本机
# 2. 构建
dotnet build MuMuLink.sln -c Debug -v q --nologo

# 3. 运行（--auto 表示启动即连上次那台设备）
& "DEV\build\bin\MuMuLink.App\net8.0-windows\MuMuLink.exe" --auto
```

命令行开关：

| 开关 | 作用 |
|---|---|
| `--auto` | 启动后自动连接（默认设备 = 上次用的那台） |
| `--device=<序列号>` | 指定设备并自动连接 |
| `--fullscreen`（别名 `--fs`）/ `--max` | 启动即全屏 / 最大化 |
| `--gamepad` | 启动即开启手柄直通 |
| `--decoder=avcodec\|ffmpeg` | 指定解码后端（默认进程内 avcodec，失败自动回落 ffmpeg） |
| `--profile=<名称>` | 启动即套用某个画面预设 |
| `--screen=auto\|0\|1`（别名 `--display=`） | 投哪块屏：自动跟随亮屏 / 固定 display id（只本次生效） |
| `--debug` | 调试日志 + 抓取设备端 logcat |
| `--selftest` / `--seconds=<n>` | 跑无人值守自检（帧率、交互延迟、音频状态） |

## 界面与操作

顶部菜单：**连接 / 画面 / 声音 / 关于**，菜单条最右侧另有一组【设备按键】：返回 / 主页 / 多任务。界面支持 **简体中文 / English**（「关于 → 语言 / Language」，切换后自动重启生效）。

> 设计约定：面向用户的界面里不出现术语（码率、UHID、BT709 等），需要术语的项全部收在「高级设置」里；`docs/guide.html` 的措辞要与菜单文案一致，改了一边要改另一边。

| 操作 | 效果 |
|---|---|
| 鼠标左键按下拖动 | 在掌机上滑动/点击 |
| 滚轮 | 掌机滚动 |
| 双击画面 / `F11` | 进入全屏（全屏里双击不再退出，避免误触） |
| 全屏时 `Esc` / 右键画面 | 退出全屏 / 弹出整套菜单（与主菜单内容、勾选状态一致） |
| 全屏时鼠标推到上边缘 | 浮出菜单（含设备按键），移开 3 秒自动收起 |
| `F1` / `F2` / `F3` | 返回 / 主页 / 熄屏亮屏 |
| 方向键、字母、数字、Enter、Esc、Tab、Delete | 对应安卓按键（先点一下画面拿焦点） |
| 按键设置里绑定的键（默认 `J`=A、`K`=B、`U`=X、`I`=Y…） | 当成掌机手柄按键（先在「关于 → 其他设置… → 按键设置…」勾选启用；窗口切走自动松开，不会卡键） |
| `F5` | 有线连接 |

**连接**：有线连接 / 无线连接 / 连接 Switch / 断开连接 / 快捷检查 /（多台设备时）换一台设备 / 退出。
- 「连接 Switch」：投 Nintendo Switch（破解版 + SysDVR 网络模式）的游戏画面 720p30 与声音，点开弹窗上半部分是 11 步图文教程（Switch 端 6 步 + 电脑端 5 步）、下半部分搜索并连接；Switch 端用的 SysDVR 是第三方开源项目（作者 exelix11），可从同页附件 `MuMuLink-SysDVR-v6.3.zip` 下载；详见 [`docs/Switch-SysDVR.md`](docs/Switch-SysDVR.md)；
- 「有线连接」找不到设备时直接弹出四步图文指引并带「我再查一次」；
- 「无线连接」一键完成：记住的地址 → 插线 `adb tcpip` 开通 → mDNS 搜索，首次插线开通后，掌机不重启就不用再插线；
- 「快捷检查」列出 9 项检查（操作系统 / adb / USB 通道 / 设备连接 / 掌机休眠 / scrcpy-server / 解码器 / 配置 / 数据目录），能自动修的直接给「修复」按钮。

**画面**：一键设置（画质优先 / 速度优先）/ 熄灭掌机屏幕 / 帧生成 / 超分辨率（FSR）/ 高级设置…（一个双列弹窗：左列「画面」「操作」「超分辨率（FSR 放大）」「显示」——编码、清晰度、超分开关与超分锐化、显示效果、画面怎么铺满等；右列「帧生成（补帧）」「窗口与浮层」「投屏与掌机」——补帧方案三选一并按方案分组（小黄鸭 / 帧混合 / 内置光流 + 通用帧率）、窗口自动贴合画面、右侧参数面板、实时数据与位置、全屏、投屏屏幕（自动 / 主屏幕 / 外屏）、掌机输出分辨率…、熄灭掌机屏幕、旋转 90°）。

**声音**：使用设备声音（勾选/取消立即切换，约 2~4 秒，画面会闪一下）/ 声音设置…（打开声音、缓冲、延后、音量，立即生效）。

**关于**：帮助 / 其他设置…（一个双列弹窗：左列「操作」「按键」——操作方式、按键设置…；右列「设备」「工具与文件」——掌机行为与自动重连、测延迟和帧率、保存当前画面截图、打开日志/设置文件夹、保存当前设置）/ 语言 / Language / 关于。

## 技术路线

```
掌机侧 scrcpy-server（shell 权限，H.265 硬编 + OPUS 音频）
   │  adb forward tcp:PORT → localabstract:scrcpy_<scid>
   ▼
三条 TCP 通道：视频 / 音频 / 控制
   ▼
C# 客户端（.NET 8 + WinForms）
   收包 → 进程内 P/Invoke avcodec-63.dll 解码（low_delay 单线程，~1ms）
        → D3D11 flip-model 上屏（解码与呈现分线程，~0.5ms）
        → OPUS 解码 + WASAPI 播放（48kHz 立体声）
   反向：触屏事件 / 按键 / UHID 虚拟手柄（PC 手柄直通 + 键盘当手柄）
```

- 设备端服务复用开源 [scrcpy](https://github.com/Genymobile/scrcpy) 5.2 的 server（无需 root、无需装 App），**PC 端是自己写的客户端**，直接实现它的帧协议与控制协议
- 解码默认在自己的进程里直接调 scrcpy 随包的 `avcodec-63.dll`（依赖 `avutil-61.dll`、`swresample-7.dll`），省掉 ffmpeg 子进程与管道固有的约 50ms；库缺失或像素格式不支持时自动回落 ffmpeg 子进程
- 渲染用 Direct3D11 + flip 模型交换链，支持关垂直同步与撕裂窗口，追求最低上屏延迟
- 打傻瓜包所需的 `.NET SDK`、`platform-tools`、`scrcpy-server` 在本地 `DEV/ins/`（体积大，未入库），`DEV/tools/make_release.ps1` 会把 `runtime\` 与说明书一起打进 zip

真机实测（AYANEO Pocket MICRO 2，USB，960×640 H.265）：《Brotato》61 FPS / 管线 1.5 ms / 音缓冲 250 ms / 丢包 0；《暗黑破坏神 II：重制版》28 FPS（游戏自身帧率）/ 管线 1.6 ms。

## 目录结构

```
MuMuLink/
├─ src/
│  ├─ MuMuLink.Core/        协议、adb、解码、渲染、输入、统计
│  └─ MuMuLink.App/         WinForms 主程序（MuMuLink.exe）
├─ docs/
│  ├─ guide.html            ★ 面向使用者的 HTML 操作指南
│  ├─ Switch-SysDVR.md      Switch 投屏（SysDVR）教程
│  ├─ promo.html            ★ 发帖用功能说明长图源文件（1080px）
│  └─ img/                  指南配图 + promo.png 成品
├─ assets/                  LOGO 与各尺寸图标
├─ build.bat                一键编译脚本（纯英文）
├─ DEV/                     本地开发资料（未入库：便携 SDK、第三方依赖、构建产物、笔记）
├─ release/                 发布包输出目录（未入库，成品发在 Releases）
├─ MuMuLink.sln
└─ global.json
```

## 已知限制

- 带 DRM 保护的界面（部分视频 App）投出来是黑屏，这是系统级限制
- 录制、剪贴板同步、多指手势暂未支持，详见 `DEV/MEMORY.md` §4
- 手柄直通已实现，个别游戏兼容性以实测为准；「键盘当手柄」的虚拟手柄仍是 Xbox360 通用类型，Switch 布局只是把手柄上的 A/B、X/Y 按任天堂的位置对应过去，掌机端不需要额外驱动
- 「掌机输出分辨率」是用安卓系统自带命令（`wm size` / `wm density`）改的，个别机型不认自定义分辨率时会提示失败并保持原样；改完掌机会黑一下，投屏几秒内自动恢复
- 无线模式的画质与稳定性取决于家里 WiFi 环境
- 傻瓜包里的 `MuMuLink.exe` 是自包含单文件（约 142 MB），首次启动解压略慢属正常现象

## 许可

程序本体为自有代码。设备端服务使用开源项目 scrcpy（GPL v3）的 server 组件，仅作为独立进程通过公开协议调用。

Switch 投屏依赖的 SysDVR（Release 附件 `MuMuLink-SysDVR-v6.3.zip`）是第三方开源项目，作者 exelix11（<https://github.com/exelix11/SysDVR>），协议 GPL-2.0，与 MuMuLink 作者无关；该附件只是原样转载上游发布包，方便用户安装。
