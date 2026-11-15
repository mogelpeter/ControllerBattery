# ControllerBattery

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

## License

[MIT](LICENSE)
