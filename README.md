<div align="center">

# ControllerBattery

[![Release](https://img.shields.io/github/v/release/mogelpeter/ControllerBattery?style=flat-square&color=2b6cb0)](https://github.com/mogelpeter/ControllerBattery/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/mogelpeter/ControllerBattery/total?style=flat-square&color=2f855a)](https://github.com/mogelpeter/ControllerBattery/releases)
[![License: MIT](https://img.shields.io/github/license/mogelpeter/ControllerBattery?style=flat-square&color=718096)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-4a5568?style=flat-square)](#build)
[![Status](https://img.shields.io/badge/status-stable-b7791f?style=flat-square)](#)
[![Written in](https://img.shields.io/badge/written%20in-C%23-b7791f?style=flat-square)](#)
[![Discord](https://img.shields.io/badge/Discord-join%20the%20server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/Vb48qwrg9B)
[![Discord user](https://img.shields.io/badge/Discord-%40mogelpeter-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/Vb48qwrg9B)

[Download](https://github.com/mogelpeter/ControllerBattery/releases/latest/download/ControllerBattery.exe) &nbsp;|&nbsp; [Usage](#usage) &nbsp;|&nbsp; [Updating](#updating) &nbsp;|&nbsp; [Build](#build) &nbsp;|&nbsp; [License](#license)

</div>

---

Tiny Windows tray app that shows the battery level of your connected game controllers.

- **Sony DualSense / DualSense Edge / DualShock 4** (USB + Bluetooth) via raw HID reports (10% steps)
- **Xbox over Bluetooth** via BLE GATT / Windows battery reporting (exact %)
- **Xbox wireless adapter / XInput** controllers (4 coarse levels)

Windows 10/11, no admin rights, everything per-user (HKCU). Single C# file, no dependencies.

## Build

Requires the built-in .NET Framework 4.8 compiler and a Windows 10/11 SDK (for `Windows.winmd`).

```
build.bat
```

If your SDK version differs, adjust the `WINMD=` path in `build.bat`.

## Usage

```
ControllerBattery.exe              # start the tray app (single instance)
ControllerBattery.exe --once       # print battery of connected controllers and exit
ControllerBattery.exe --autostart on|off
```

See [INSTALL.md](INSTALL.md) for details.

## Updating

**First start:** run `ControllerBattery.exe` from anywhere. If it isn't installed yet, it offers to install itself
(to `%LOCALAPPDATA%\Programs\ControllerBattery`, with autostart). If an older version is installed, it offers to update
it; if the same or a newer one is installed, it offers to start that instead.

The app checks GitHub for a new release when it starts (and once a day) and shows a
notification. Right-click the tray icon > *Update to x.y.z* downloads the new
`ControllerBattery.exe`, replaces itself and restarts. *Check for updates* checks on demand.
The previous version stays next to it as `ControllerBattery.exe.old`; to roll back, close the
app and rename that file back to `ControllerBattery.exe`.

Releasing: bump `AssemblyVersion` in `ControllerBattery.cs`, run `build.bat`, then
`gh release create vX.Y.Z ControllerBattery.exe`.

## License

[MIT](LICENSE)
