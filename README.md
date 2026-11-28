# Driftfall

[![License: MIT](https://img.shields.io/badge/License-MIT-7CC4FA.svg)](LICENSE)
[![Platform: Windows 10/11](https://img.shields.io/badge/Platform-Windows%2010%2F11-161920.svg)](https://github.com/openxit/Driftfall/releases)
[![Release](https://img.shields.io/github/v/release/openxit/Driftfall?color=7CC4FA)](https://github.com/openxit/Driftfall/releases/latest)

An ultra-lightweight, GPU-accelerated Windows desktop snow overlay with real-time window collision physics, smooth snowdrift accumulation, and interactive snowball rolling.

## Features

- **High-Resolution Procedural Snowflakes** — 8 distinct GPU-rendered 128×128 snowflake sprites (stellar dendrites, fern-like crystals, hexagonal plates, rimed stars, and depth-of-field parallax bokeh flakes) rendered once into a Direct2D atlas at startup.
- **DirectComposition GPU Pipeline** — Uses `Direct3D 11` + `Direct2D 1.1` + `DirectComposition` (`DXGI_ALPHA_MODE_PREMULTIPLIED`) for zero-copy per-pixel transparency directly in Windows DWM. Minimal CPU, GPU, and RAM footprint with zero per-frame allocations.
- **Real-Time Window & Taskbar Physics** — Snow lands naturally on the Windows taskbar and on the exposed top edges of open windows (with Z-order occlusion awareness). Move a window fast, minimize it, or close it, and the snow sitting on top cascades down onto whatever is beneath.
- **Interactive Snowball Rolling** — Hold the left mouse button on accumulated snow and drag to scoop snow into a rotating, 3D-shaded snowball. Release to throw it with momentum and watch it bounce, roll, or burst back into the drift.
- **Clean Settings UI & Live Process Telemetry** — Adjust fall speed, intensity, wind drift, max active flakes, taskbar behavior, snow limit (max drift height), gradual auto-despawn/melt, and frame rate (60 FPS / 30 FPS Eco). Displays live **CPU %**, **RAM (MB)**, and **GPU %** measured exclusively for the Driftfall process.
- **Windows Autostart & System Tray** — Toggle automatic startup with Windows (`HKCU\...\Run`, no admin rights needed) and minimize cleanly to the system tray.

## Download

Download the latest standalone `Driftfall.exe` from [GitHub Releases](https://github.com/openxit/Driftfall/releases/latest).

## Build from Source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows 10 or Windows 11.

```powershell
git clone https://github.com/openxit/Driftfall.git
cd Driftfall
dotnet build -c Release
```

To publish a single-file executable:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```

## Architecture

| Component | Technology | Purpose |
|---|---|---|
| Compositor | `DirectComposition` + `DXGI FlipSequential` | Zero-copy premultiplied-alpha desktop overlay |
| Renderer | `Direct2D 1.1` on `Direct3D 11` | Hardware-accelerated sprite batching & smooth snowdrift geometry |
| Window Tracking | `EnumWindows` + `DWMWA_EXTENDED_FRAME_BOUNDS` | 20 Hz Z-order occlusion-aware ledge detection |
| Input | Non-blocking `WH_MOUSE_LL` hook | Snowball rolling without intercepting normal desktop clicks |
| Telemetry | `GetProcessMemoryInfo` + `PDH GPU Engine` | Accurate per-process CPU, RAM, and GPU usage |

## License

MIT — see [LICENSE](LICENSE).
