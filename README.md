# DisplayTinker

A lightweight, native macOS menu bar utility to view and adjust **resolution** (including HiDPI modes), **refresh rate**, and **hardware brightness** directly from your connected monitors.

## Features

- **Hardware Brightness (DDC/CI & DisplayServices):** Reads and writes real monitor brightness over `IOAVService` (Apple Silicon DP/USB-C/HDMI) and falls back to `DisplayServices` for built-in / Apple displays.
- **Resolution & HiDPI Scaling:** Lists all usable desktop modes, including Retina/HiDPI scaled resolutions.
- **Refresh Rate Control:** Switch between all refresh rates supported by the selected resolution (e.g., 60 Hz, 120 Hz, 144 Hz, 165 Hz).
- **Menu Bar App:** Lives cleanly in the macOS top menu bar without cluttering your Dock (`LSUIElement`).
- **Hot-Plug Detection:** Automatically detects newly connected or disconnected monitors.
- **Launch at Login:** Native `SMAppService` toggle to start automatically with macOS.

## Requirements

- macOS 14.0+ (Sonoma or later)
- Apple Silicon (M1/M2/M3/M4) for DDC/CI external monitor brightness via `IOAVService`

## Download

Download the latest `DisplayTinker.app` archive from [GitHub Releases](https://github.com/osmanerkul/DisplayTinker/releases/latest), unzip it, and move `DisplayTinker.app` to `/Applications`.

## Build from Source

```sh
./build.sh
open build/DisplayTinker.app
```
