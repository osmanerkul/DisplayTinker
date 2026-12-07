# DisplayTinker

A lightweight, native utility for **macOS** and **Windows** to view and adjust **resolution** (including HiDPI modes on macOS), **refresh rate (Hz)**, and **hardware brightness** directly from your connected monitors.

## Features

- **Hardware Brightness (DDC/CI, HDR SDR & Built-in):**
  - **macOS:** Reads and writes real monitor brightness over `IOAVService` (Apple Silicon DP/USB-C/HDMI) and falls back to `DisplayServices` for built-in / Apple displays.
  - **Windows:** Reads and writes external monitor brightness over `dxva2.dll` (DDC/CI), adjusts SDR content brightness via Windows `DisplayConfig` when HDR is enabled, and falls back to WMI (`root\wmi` `WmiMonitorBrightness` / `WmiMonitorBrightnessMethods`) for built-in laptop displays.
- **Resolution Scaling:** Lists all usable desktop modes (including Retina/HiDPI scaled resolutions on macOS) and applies changes immediately.
- **Refresh Rate Control:** Switch between all refresh rates supported by the selected resolution (e.g., 60 Hz, 120 Hz, 144 Hz, 165 Hz).
- **Menu Bar / System Tray App:** Lives cleanly in the macOS top menu bar (`LSUIElement`) or Windows System Tray (`NotifyIcon`) without cluttering your Dock or Taskbar.
- **Hot-Plug Detection:** Automatically detects newly connected or disconnected monitors (`CGDisplayRegisterReconfigurationCallback` on macOS, debounced `WM_DISPLAYCHANGE` on Windows).
- **Launch at Login:** Native `SMAppService` toggle on macOS and `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` toggle on Windows.

## Requirements

- **macOS:** macOS 14.0+ (Sonoma or later), Apple Silicon (M1/M2/M3/M4) for DDC/CI external monitor brightness via `IOAVService`
- **Windows:** Windows 10 / 11 (x64), [.NET 8+ Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)

## Download

Download the latest release from [GitHub Releases](https://github.com/osmanerkul/DisplayTinker/releases/latest):
- **macOS (Apple Silicon / `arm64`):** `DisplayTinker-macOS-arm64-v1.0.0.zip` — unzip and move `DisplayTinker.app` to `/Applications`.
- **Windows:** `DisplayTinker-Windows-v1.0.0.zip` — unzip and run `DisplayTinker.exe`.

## Build from Source

### macOS

```sh
./build.sh
open build/DisplayTinker.app
```

### Windows

```powershell
cd windows
.\build.ps1
.\publish\DisplayTinker.exe
```
