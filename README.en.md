<div align="center">

<img src="assets/icon-256.png" width="128" alt="MuMuLink logo"/>

# MuMuLink

**Android handheld → PC display terminal**: stream your handheld's screen and audio to a PC with low latency, and control the handheld from the PC.

<sub>[简体中文](README.md) | English</sub>

</div>

> **Download & run (all-in-one package)**: get `MuMuLink-v0.7.2-win-x64.zip` from [Releases](https://github.com/sd5212146/MuMu_Link/releases/latest). Unzip it anywhere and double-click `MuMuLink.exe` — no .NET install, no adb setup needed.
>
> **Android receiver (separate project)**: the TV-side app that mirrors your handheld to an Android TV / portable screen now lives in its own repo, [MuMuLink-Receiver](https://github.com/sd5212146/MuMuLink-Receiver) — grab `MuMuLink-Receiver.apk` from its Releases (FSR upscaling + frame interpolation + HUD, bilingual, with a built-in offline how-to page; no PC required on the TV; see "Shot on a real desk" below for a photo of both screens side by side).
>
> **Frame generation plugin (separate ZIP)**: the `MuMuLink-LSFG-Lossless-3.2.2.zip` asset on the same page contains the frame-interpolation shader DLL (`Lossless.dll`) the app currently uses. If you want the "Frame generation → Lossless (DLL)" mode, unzip it next to `MuMuLink.exe` (or into `runtime\`) and the app will detect it automatically. You don't need it if you don't use frame generation.
>
> **Switch streaming plugin (separate ZIP, third-party)**: the `MuMuLink-SysDVR-v6.3.zip` asset on the same page is SysDVR for modded Nintendo Switch consoles — a third-party open-source project by exelix11 (GPL-2.0), **not written by this project**; it is only repackaged for convenience. You don't need it unless you stream from a Switch.
>
> **Illustrated guide**: [`docs/guide.html`](docs/guide.html) — a single-page offline guide (currently Simplified Chinese only): 3-step setup / UI tour / which settings to pick / troubleshooting / printable.
>
> **Feature poster** (for sharing): [`docs/img/promo.png`](docs/img/promo.png) (source: `docs/promo.html`). All game footage in it is a real capture of the MuMuLink window running a handheld game on a PC.

---

## At a glance

[![Feature poster](docs/img/promo.png)](docs/img/promo.png)

<p align="center"><sub>▲ Feature poster (click to enlarge; source: docs/promo.html)</sub></p>

<table>
  <tr>
    <td width="50%"><img src="docs/img/promo-game-brotato.jpg" alt="Brotato gameplay via MuMuLink"></td>
    <td width="50%"><img src="docs/img/promo-game-d2r.jpg" alt="Diablo II: Resurrected gameplay via MuMuLink"></td>
  </tr>
  <tr>
    <td align="center"><sub>Brotato — captured from the MuMuLink window playing on a PC</sub></td>
    <td align="center"><sub>Diablo II: Resurrected — captured from the app window</sub></td>
  </tr>
</table>

### Shot on a real desk (phone photos, not renders)

<table>
  <tr>
    <td width="62%"><img src="docs/img/real-trio.jpg" alt="Handheld + PC + second screen"></td>
    <td width="38%"><img src="docs/img/real-switch.jpg" alt="Nintendo Switch streamed to PC"></td>
  </tr>
  <tr>
    <td align="center"><sub>One handheld mirrored to the <b>PC</b> and to a <b>second screen</b> (Android receiver app) at the same time</sub></td>
    <td align="center"><sub>Modded Nintendo Switch (SysDVR) streamed to the PC</sub></td>
  </tr>
</table>

<img src="docs/img/real-flow.jpg" width="760" alt="Frame generation in use">

<p align="center"><sub>▲ Frame generation ("Lossless") switched on: the status strip in the bottom-right corner reports frame rate / pipeline latency / resolution, while the handheld keeps showing its own picture</sub></p>

<img src="docs/img/01-window.jpg" width="760" alt="MuMuLink main window">

<p align="center"><sub>▲ Main window: top menu + mirrored screen + bottom status bar (full walkthrough in docs/guide.html)</sub></p>

---

## What problem it solves

Handheld screens are small and their speakers are weak. MuMuLink turns the handheld into a "screenless console" and your PC into its display + speakers + controller:

- Screen is streamed over USB or Wi-Fi and **measured stable 60 fps with an in-process pipeline latency of 1.5 ms** (decode ~1 ms + present ~0.5 ms)
- Handheld audio is synced to PC speakers (48 kHz stereo), with adjustable buffer and audio/video offset; **toggling audio on/off takes effect in 2–4 s without reconnecting**
- When the picture isn't smooth or sharp enough:
  - **Frame generation** ("Picture → Frame generation"): inserts intermediate frames on the PC, lifting a 30–40 fps game to 60–80 fps; three engines to pick from — **Frame blend (default)** / built-in optical flow / Lossless Scaling (needs your own `Lossless.dll`). Off by default, and turning it on warns that latency increases slightly; in "Picture → Advanced settings…" the options of the three engines are grouped into separate blocks with gaps between them, so you only read the group that matches your pick
  - **Super resolution (FSR 1.0)** ("Picture → Super resolution (FSR)"): smartly upscales a low-resolution picture to the window size — sharper edges than plain stretching; the advanced settings have a dedicated "FSR Sharpness" slider; off by default
  - **One-click presets** ("Picture → One-click preset"): default is Speed-first (both off); picking Quality-first turns frame generation and FSR on, picking Speed-first turns them off
- Live stats (HUD) are on by default and now sit in the **top-right corner** (change or hide in "Picture → Advanced settings… → Show live stats & position")
- On the PC you can **click with the mouse as a finger**, use **keyboard keys**, or **pass through an Xbox-style gamepad** (exposed on Android as a native virtual gamepad)
- No gamepad? **Use the PC keyboard as a gamepad** — bind a key to each gamepad button in "About → Other settings… → Key mapping…", with **Xbox / Switch** layouts (Switch layout maps positions the Nintendo way)
- Want it sharper or faster: change the **handheld's own resolution** in "Picture → Advanced settings… → Handheld output resolution…" (1.5× / 2× / low / custom), with a one-click "Restore original"
- Foldables / clamshells work too: in "Picture → Advanced settings… → Mirror display", pick **Auto** (mirrors whichever screen is on — cover screen when closed, inner screen when open, switching automatically), or pin it to the inner or cover screen
- The handheld's own physical buttons keep working as usual — no detour through the PC, lowest latency
- Modded Switch is supported too: "Connect → Connect Switch" streams the Switch game picture (720p30) and audio over the third-party SysDVR network mode, with an 11-step illustrated guide built into the dialog; see [`docs/Switch-SysDVR.md`](docs/Switch-SysDVR.md) (Chinese)
- No root, no app to install on the handheld

## Download & run (all-in-one package)

1. Open [Releases](https://github.com/sd5212146/MuMu_Link/releases/latest) and download `MuMuLink-v0.7.2-win-x64.zip` (~69 MB); unzip the whole folder anywhere (e.g. `D:\MuMuLink\`)
2. Handheld: enable "Developer options → USB debugging", connect it to the PC with a cable, and tap "Allow" in the prompt
3. Double-click `MuMuLink.exe` → top menu "Connect → Wired connection"

Package contents: `MuMuLink.exe` (self-contained single file, Win10/11 x64, no .NET needed), `runtime\` (adb + scrcpy-server + codec libraries — do not delete), `MuMuLink-promo.png`, `使用说明.txt` (usage notes, Chinese). On first launch Windows may show the SmartScreen blue box: "More info → Run anyway". For Lossless frame generation, also download `MuMuLink-LSFG-Lossless-3.2.2.zip` from the same page and unzip its `Lossless.dll` next to `MuMuLink.exe`.

## Build from source

Requires the .NET 8 SDK (Windows 10/11 x64). The `build.bat` script at the repo root is an English-only one-click helper (prefers the portable SDK in `DEV\ins\dotnet\dotnet.exe`, falls back to `dotnet` on PATH):

| Command | Effect |
|---|---|
| `build.bat` | Build the Debug version |
| `build.bat run` | Build and launch |
| `build.bat package` | Rebuild the self-contained release package `release\*.zip` (needs the local portable SDK and scrcpy/platform-tools under `DEV\ins`) |

Equivalent manual commands:

```powershell
# 1. Enable USB debugging on the handheld and authorize this PC
# 2. Build
dotnet build MuMuLink.sln -c Debug -v q --nologo

# 3. Run (--auto connects to the last device on startup)
& "DEV\build\bin\MuMuLink.App\net8.0-windows\MuMuLink.exe" --auto
```

Command-line switches:

| Switch | Effect |
|---|---|
| `--auto` | Connect automatically on startup (default device = the last one used) |
| `--device=<serial>` | Select a device and connect automatically |
| `--fullscreen` (alias `--fs`) / `--max` | Start fullscreen / maximized |
| `--gamepad` | Enable gamepad passthrough on startup |
| `--decoder=avcodec\|ffmpeg` | Choose the decoder backend (default: in-process avcodec, auto-falls back to ffmpeg on failure) |
| `--profile=<name>` | Apply a picture preset on startup |
| `--screen=auto\|0\|1` (alias `--display=`) | Which screen to mirror: auto-follow the lit screen / a fixed display id (this session only) |
| `--debug` | Debug logging + capture device-side logcat |
| `--selftest` / `--seconds=<n>` | Run an unattended self-test (fps, interaction latency, audio state) |

## UI & controls

Top menu: **Connect / Picture / Sound / About**; at the far right of the menu bar is a group of device buttons: Back / Home / Recents. The UI supports **Simplified Chinese / English** ("About → 语言 / Language"; the app restarts to apply the change).

> Design rule: user-facing UI avoids jargon (bitrate, UHID, BT709, …) — anything technical lives under "Advanced settings"; wording in `docs/guide.html` must match the menu captions, so change both together.

| Action | Effect |
|---|---|
| Left-click & drag | Swipe/tap on the handheld |
| Mouse wheel | Scroll on the handheld |
| Double-click screen / `F11` | Enter fullscreen (a double-click no longer exits fullscreen, to avoid accidents) |
| `Esc` / right-click in fullscreen | Exit fullscreen / open the whole menu (same items and check states as the main menu) |
| Push the mouse to the top edge in fullscreen | Slide down the menu (device buttons included); hides 3 s after the mouse leaves |
| `F1` / `F2` / `F3` | Back / Home / Screen off-on |
| Arrow keys, letters, digits, Enter, Esc, Tab, Delete | Corresponding Android keys (click the screen first for focus) |
| Keys bound in Key mapping (default `J`=A, `K`=B, `U`=X, `I`=Y…) | Act as handheld gamepad buttons (enable first in "About → Other settings… → Key mapping…"; keys release automatically when the window loses focus, so nothing gets stuck) |
| `F5` | Wired connection |

**Connect**: Wired connection / Wireless connection / Connect Switch / Disconnect / Quick check / (with multiple devices) Switch device / Quit.
- "Connect Switch": streams a Nintendo Switch (modded + SysDVR network mode) game picture at 720p30 with audio; the upper half of the dialog is an 11-step illustrated guide (6 steps on the Switch + 5 on the PC), the lower half discovers and connects. The Switch-side SysDVR is a third-party open-source project by exelix11 and is available as the `MuMuLink-SysDVR-v6.3.zip` asset on the same release page; see [`docs/Switch-SysDVR.md`](docs/Switch-SysDVR.md) (Chinese);
- If "Wired connection" finds no device, it opens a four-step illustrated guide with a "Check again" button;
- "Wireless connection" is one click: remembered address → plug in and enable `adb tcpip` → mDNS discovery; once enabled the first time, you won't need the cable again until the handheld reboots;
- "Quick check" lists 9 checks (OS / adb / USB channel / device connection / handheld sleep / scrcpy-server / decoder / config / data folder), with a "Fix" button for anything it can repair automatically.

**Picture**: One-click preset (Quality-first / Speed-first) / Turn off handheld screen / Frame generation / Super resolution (FSR) / Advanced settings… (a two-column dialog: left column "Picture", "Controls", "Super resolution (FSR upscale)", "Display" — encoding, sharpness, FSR toggle and FSR sharpness, display effects, how the picture fills the window, etc.; right column "Frame generation", "Window & overlay", "Mirroring & handheld" — pick one of three engines grouped by engine (Lossless Scaling / frame blend / built-in optical flow, plus the shared frame-rate rows), auto-fit window to picture, right-side stats panel, live stats & position, fullscreen, mirror display (Auto / Main / Cover), handheld output resolution…, turn off handheld screen, rotate 90°).

**Sound**: Use device audio (toggle applies immediately, ~2–4 s, the picture flickers once) / Sound settings… (audio on, buffer, delay, volume — applied instantly).

**About**: Help / Other settings… (a two-column dialog: left column "Controls", "Keys" — touch mode, Key mapping…; right column "Device", "Tools & files" — handheld behavior & auto-reconnect, measure latency & fps, save screenshot of the current frame, open logs/config folder, save current settings) / 语言 / Language / About.

## How it works

```
Handheld side: scrcpy-server (shell user, H.265 hardware encode + OPUS audio)
   │  adb forward tcp:PORT → localabstract:scrcpy_<scid>
   ▼
Three TCP channels: video / audio / control
   ▼
C# client (.NET 8 + WinForms)
   receive → in-process P/Invoke avcodec-63.dll decode (low_delay single thread, ~1 ms)
           → D3D11 flip-model present (decode and present on separate threads, ~0.5 ms)
           → OPUS decode + WASAPI playback (48 kHz stereo)
   Reverse direction: touch events / keys / UHID virtual gamepad (PC gamepad passthrough + keyboard-as-gamepad)
```

- The device-side service reuses the server from open-source [scrcpy](https://github.com/Genymobile/scrcpy) 5.2 (no root, no app install); **the PC side is our own client** implementing its frame and control protocols directly
- Decoding calls the `avcodec-63.dll` bundled with scrcpy (needs `avutil-61.dll`, `swresample-7.dll`) inside our own process, avoiding the ~50 ms inherent to an ffmpeg child process + pipes; if the library is missing or the pixel format unsupported it falls back to an ffmpeg child process automatically
- Rendering uses Direct3D11 with a flip-model swap chain, supporting vsync-off and tearing windows for the lowest present latency
- The `.NET SDK`, `platform-tools` and `scrcpy-server` needed for packaging live locally under `DEV/ins/` (large, not in git); `DEV/tools/make_release.ps1` packs `runtime\` and the readme into the zip

Measured on a real device (AYANEO Pocket MICRO 2, USB, 960×640 H.265): Brotato 61 FPS / pipeline 1.5 ms / audio buffer 250 ms / 0 dropped packets; Diablo II: Resurrected 28 FPS (the game's own frame rate) / pipeline 1.6 ms.

## Project layout

```
MuMuLink/
├─ src/
│  ├─ MuMuLink.Core/        protocol, adb, decoding, rendering, input, stats
│  └─ MuMuLink.App/         WinForms app (MuMuLink.exe)
├─ docs/
│  ├─ guide.html            ★ user-facing HTML guide (Chinese)
│  ├─ promo.html            ★ source of the feature poster (1080px)
│  └─ img/                  guide images + promo.png output
├─ assets/                  logo and icon sizes
├─ build.bat                one-click build script (English only)
├─ DEV/                     local dev material (not in git: portable SDK, third-party deps, build output, notes)
├─ release/                 release package output (not in git; shipped via Releases)
├─ MuMuLink.sln
└─ global.json
```

## Known limitations

- DRM-protected screens (some video apps) mirror as black — a system-level restriction
- Recording, clipboard sync and multi-touch gestures are not supported yet; see `DEV/MEMORY.md` §4
- Gamepad passthrough works, but compatibility varies by game; the "keyboard as gamepad" virtual pad is still generic Xbox 360 type — the Switch layout only maps A/B and X/Y to Nintendo positions, and no extra driver is needed on the handheld
- "Handheld output resolution" uses the Android system commands (`wm size` / `wm density`); a few devices reject custom resolutions (the app reports failure and keeps the original); the screen goes black briefly and the mirror recovers within seconds
- Wireless picture quality and stability depend on your Wi-Fi environment
- The `MuMuLink.exe` in the package is a self-contained single file (~142 MB); a slightly slow first launch while it extracts is normal

## License

The application itself is our own code. The device-side service uses the server component of open-source scrcpy (GPL v3), invoked only as a separate process over its public protocol.

Switch streaming relies on SysDVR (release asset `MuMuLink-SysDVR-v6.3.zip`), a third-party open-source project by exelix11 (<https://github.com/exelix11/SysDVR>), licensed under GPL-2.0 and unrelated to the MuMuLink author. That asset is an unmodified repack of the upstream release archive for convenience.
