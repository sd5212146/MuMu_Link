# 用 MuMuLink 投 Switch（SysDVR）教程

适用于 **Nintendo Switch 1 破解版（Atmosphere）+ SysDVR 网络模式**。
投出来的是**游戏画面（1280×720 / 30 帧）和声音**；按键、触屏、熄屏、截图不支持，请直接用 Switch 手柄玩。

---

## 一、Switch 上设置（只做一次）

1. **装好 SysDVR**
   - 先拿到 SysDVR 安装包：MuMuLink 的 Release 页面单独附件 `MuMuLink-SysDVR-v6.3.zip`（里面就是官方 `SysDVR.zip` 的内容 + 说明），或去原作者仓库下载 <https://github.com/exelix11/SysDVR/releases>
   - SysDVR 是**第三方开源项目**（作者 exelix11，GPL-2.0），不是 MuMuLink 作者写的；MuMuLink 只是兼容它的网络协议，并把它重新打包方便下载
   - 把压缩包里的 `atmosphere`、`config`、`switch` 三个文件夹解压到 Switch 内存卡根目录（`atmosphere/contents/...` 是后台服务，`switch/` 里是 SysDVR 设置）
   - 装完**重启一次** Switch；开机后等 20～30 秒（后台服务要这么久才起来）再去打开「SysDVR 设置」
2. **进 hbmenu 打开「SysDVR 设置」**
   - 「SysDVR 设置」在 **hbmenu（自制程序菜单）** 里：在 Switch 桌面**按住 R 键不松手** → 点一下桌面底部的**「相册」** → 进了 hbmenu 再松开 R 键，找到 **「SysDVR 设置」** 点开
   - 如果桌面上已经有「SysDVR 设置」图标，直接点它也行，不用进 hbmenu
3. **切到「TCP 桥接」模式**
   - 在 SysDVR 设置里点 **「TCP 桥接」**
   - 想以后每次开机都保持：再点一下 **「启动时将当前模式设置为默认值」**
   - 点 **「保存并退出」**
4. **连同一个 Wi-Fi**
   - Switch 和电脑连同一个路由器（Switch 用 5G Wi-Fi 更稳）
   - 随便**进入一个游戏**（桌面和主界面不会被录，进了游戏才有画面）

---

## 二、电脑上连接

1. 打开 MuMuLink → 顶部菜单 **「连接 → 连接 Switch」**
2. 弹窗**上半部分就是图文教程**（11 步带图：Switch 端 6 步 + 电脑端 5 步，用「上一步 / 下一步」翻页，也可以按键盘 ← →）；**下半部分**是操作区：会自动搜到局域网里的 Switch，**点它 → 点右下角「连接」**（或直接双击搜到的设备）
3. **搜不到时**：
   - 翻到教程第 9 步，点 **「一键放行防火墙」**（在弹出的管理员确认窗口里点「是」）—— Windows 防火墙默认会拦住自动搜索用的 UDP 19999，放行后会自动重新搜索
   - 或者直接在 Switch 的「设置 → 互联网 → 互联网设置」里看它的 IP，填到弹窗的 **Switch IP** 框里，点「连接」（教程第 10 步有图）
4. 连上后就能看到游戏画面 + 听到声音。声音可以在 **「声音 → 使用设备声音」** 里开关（切换会重连一次，画面闪一下）
5. **回到 Switch 桌面 / 游戏暂停时**：SysDVR 只录游戏，画面会停住，MuMuLink 会在画面区显示提示「Switch 现在没有画面」；回到游戏就自动恢复，不用重连

---

## 三、常见问题

| 问题 | 怎么办 |
|---|---|
| 连上了但一直没画面 | ① 先进入游戏：SysDVR 只录游戏画面，桌面 / 相册 / 系统菜单不会显示，停在桌面时画面区会提示，回游戏自动恢复；② **如果就在游戏里、等几秒也没画面**：这个游戏没开「录屏」权限，SysDVR 抓不到（官方限制），见下一行 |
| 「SysDVR 设置」显示「无法连接到 SysDVR · The sysmodule process is not running」 | 后台服务没起来（不是电脑的问题）。先点屏幕下方「Try to start SysDVR」；不行就**彻底重启 Switch**，开机等 30 秒再打开 SysDVR 设置；重启后仍不行就是 Atmosphere 版本太旧，需先更新 Atmosphere 再装 SysDVR |
| 找不到「SysDVR 设置」 | 它在 hbmenu（自制程序菜单）里：Switch 桌面**按住 R 键不松手**，再点底部「相册」进入 hbmenu，松开 R 键就能看到（需要内存卡根目录有 `switch/` 文件夹） |
| 搜不到 Switch | 确认 Switch 上 SysDVR 点的是「TCP 桥接」（不是 USB / RTSP / 停止串流）；Switch 和电脑在同一个 Wi-Fi；路由器别开「AP 隔离 / 访客网络」；在弹窗上半部分教程第 9 步点「一键放行防火墙」 |
| 填了 IP 也连不上 | 电脑防火墙放行 MuMuLink；电脑上别同时开着官方 SysDVR 客户端（会占住连接）；**PC 开 VPN 时让局域网 9911 / 9922 端口不走代理**（TUN 全局代理会让电脑连不到局域网设备），或临时关掉 VPN 再连 |
| 搜不到但填 IP 能连 | 搜设备靠局域网广播（UDP 19999）：Windows 把 Wi-Fi 当「公共网络」时会拦掉入站 UDP —— 在「连接 Switch」弹窗上半部分教程第 9 步点 **「一键放行防火墙」** 一键放行（规则名 `MuMuLink SysDVR Discovery`，放行 `MuMuLink.exe` 的 UDP 19999）就能自动搜到；也可能是 VPN 或别的 SysDVR 客户端占着端口。不影响手动填 IP 连接（IP 在 Switch 的 SysDVR 设置第一行 `rtsp://IP:6666/` 里能看到） |
| 提示协议版本不支持 | 把 Switch 上的 SysDVR 更新到 **6.x**（本程序支持协议 02 / 03） |
| 连上又断开 | Switch 睡眠、退出游戏或网络断了都会断开；回到游戏后再点「连接 → 连接 Switch」 |
| 画面卡顿 | Wi-Fi 信号差时把 Switch 靠近路由器，或用 5G 频段；USB 模式本程序暂不支持 |
| 有的游戏有画面、有的没有（如《机战V》） | SysDVR 借的是 Switch 自带的「录屏」功能（长按截屏键存 30 秒视频），游戏没开这个权限就抓不到任何画面。**验证**：在 Switch 上长按截屏键，存不了 30 秒视频就是它。**解决**：装 DVR 补丁 `dvr-patches` —— 在 hbmenu 里打开「SysDVR 设置」找 DVR 补丁管理器一键更新（SysDVR 5.4+ 支持自动从 GitHub 下载），或手动下载 `https://github.com/exelix11/dvr-patches` 的 release 解压到内存卡根目录；装完**重新进一次游戏**即可（不用重连） |

---

## 四、支持与不支持

- ✅ 游戏画面 1280×720 / 30 帧、48kHz 立体声
- ✅ 画面增强：清晰度、帧生成（补帧）、超分辨率（FSR）、实时数据（HUD）
- ❌ 触屏 / 按键注入 / 电脑键盘当手柄 / 遥控熄屏 / 截图 —— 请直接在 Switch 上操作

> 日志位置：`%LOCALAPPDATA%\MuMuLink\logs\`（按日期一个文件）。
