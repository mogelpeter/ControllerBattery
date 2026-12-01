# ControllerBattery

[![Latest release](https://img.shields.io/github/v/release/mogelpeter/ControllerBattery?style=for-the-badge&label=Latest)](https://github.com/mogelpeter/ControllerBattery/releases/latest)
[![Download](https://img.shields.io/badge/Download-ControllerBattery.exe-2ea44f?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/mogelpeter/ControllerBattery/releases/latest/download/ControllerBattery.exe)
[![Downloads](https://img.shields.io/github/downloads/mogelpeter/ControllerBattery/total?style=for-the-badge&label=Downloads)](https://github.com/mogelpeter/ControllerBattery/releases)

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

The app checks GitHub for a new release when it starts (and once a day) and shows a
notification. Right-click the tray icon > *Update to x.y.z* downloads the new
`ControllerBattery.exe`, replaces itself and restarts. *Check for updates* checks on demand.
The previous version stays next to it as `ControllerBattery.exe.old`; to roll back, close the
app and rename that file back to `ControllerBattery.exe`.

Releasing: bump `AssemblyVersion` in `ControllerBattery.cs`, run `build.bat`, then
`gh release create vX.Y.Z ControllerBattery.exe`.

## License

[MIT](LICENSE)
