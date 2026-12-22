<div align="center">

<img src="assets/icon.svg" width="96" height="96" alt="">

# ControllerBattery

[![Release](https://img.shields.io/github/v/release/mogelpeter/ControllerBattery?style=flat-square&color=2b6cb0)](https://github.com/mogelpeter/ControllerBattery/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/mogelpeter/ControllerBattery/total?style=flat-square&color=2f855a)](https://github.com/mogelpeter/ControllerBattery/releases)
[![License: MIT](https://img.shields.io/github/license/mogelpeter/ControllerBattery?style=flat-square&color=718096)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-4a5568?style=flat-square)](#build)
[![Status](https://img.shields.io/badge/status-stable-b7791f?style=flat-square)](#)
[![Written in](https://img.shields.io/badge/written%20in-C%23-b7791f?style=flat-square)](#)
[![Discord](https://img.shields.io/badge/Discord-join%20the%20server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/Vb48qwrg9B)
[![Discord user](https://img.shields.io/badge/Discord-%40mogelpeter-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/Vb48qwrg9B)

Download: [Windows](https://github.com/mogelpeter/ControllerBattery/releases/latest/download/ControllerBattery.exe),
[Linux](https://github.com/mogelpeter/ControllerBattery/releases/latest/download/ControllerBattery-linux-x64.tar.gz),
[macOS](https://github.com/mogelpeter/ControllerBattery/releases/latest/download/ControllerBattery-osx-arm64.tar.gz) &nbsp;|&nbsp; [Usage](#usage) &nbsp;|&nbsp; [Updating](#updating) &nbsp;|&nbsp; [Build](#build) &nbsp;|&nbsp; [License](#license)

</div>

---

Tiny tray app that shows the battery level of your connected game controllers.

| | Windows 10/11 | Linux | macOS 14+ |
|---|---|---|---|
| **DualSense / Edge / DualShock 4** | HID reports, 10% steps | kernel driver, 10% steps | GameController framework |
| **Xbox, Bluetooth LE** | GATT battery service, exact % | BlueZ, exact % | GameController framework |
| **Xbox wireless adapter** | XInput, 4 levels | `xone` driver, 4 levels | - |
| **Others** | if Windows knows the level | if the kernel or BlueZ knows it | if macOS knows it |

The macOS version is built and started on macOS (GitHub runner) for every release, but has not been tried with a controller yet.
[Feedback](https://github.com/mogelpeter/ControllerBattery/issues) is welcome.

A notification appears when a controller connects (name and battery level) and when a battery drops to 20% and 10%.

No admin rights, everything per-user. The Windows version is one small exe without dependencies; the Linux/macOS
version is one self-contained file (.NET and Avalonia included, about 50 MB).

## Accuracy

- **DualSense and DualShock 4 only report 10% steps.** The app shows the middle of the step (75% = 70-79%), like Linux
  and Steam do. Damaged Bluetooth reports are recognised by their checksum and skipped.
- **Precise DualSense level (experimental, off by default; Windows and Linux).** Also reads the battery voltage, using
  the read-only factory test command known from [dualshock-tools](https://github.com/dualshock-tools/dualshock-tools.github.io)
  and [dualsense-tester](https://github.com/daidr/dualsense-tester). The app learns at which voltage *your* controller
  switches steps and then interpolates between them, so it starts to help after the controller has been discharged over
  a few steps. The value never leaves the step the controller reports. On Linux this needs access to `/dev/hidraw*`
  (Steam's udev rules provide it).
- **Xbox wireless adapter:** the wireless protocol only carries 4 levels, so no API can be more exact.
- Small rises while not charging are ignored: batteries recover a little when they rest.

## Build

**Windows:** `build.bat`. Requires the built-in .NET Framework 4.8 compiler, its reference assemblies and a Windows
10/11 SDK (for `Windows.winmd`; the newest installed one is used).

**Linux / macOS:** requires the .NET 10 SDK.

```
dotnet run --project tests
dotnet publish unix -c Release -r linux-x64 -o out     # or linux-arm64, osx-arm64, osx-x64
```

## Usage

```
ControllerBattery                      # start the tray app (single instance)
ControllerBattery --once [--precise]   # print battery of connected controllers and exit (--precise: DualSense voltage)
ControllerBattery --autostart on|off
```

**Linux:** the tray icon needs a desktop with StatusNotifierItem support: KDE, Cinnamon, XFCE and others have it, GNOME
needs the *AppIndicator* extension. Low-battery messages use `notify-send`, Bluetooth LE levels `busctl` (systemd).

See [INSTALL.md](INSTALL.md) for details.

## Updating

Linux and macOS: the app tells you about a new release and opens the download page. The rest of this section is Windows.

**First start:** run `ControllerBattery.exe` from anywhere. If it isn't installed yet, it offers to install itself
(to `%LOCALAPPDATA%\Programs\ControllerBattery`, with autostart). If an older version is installed, it offers to update
it; if the same or a newer one is installed, it offers to start that instead.

When the installed copy starts, it stops copies running from other folders and removes their autostart entries (scheduled
tasks, startup shortcuts, Run key). Their files are not deleted.

The app checks GitHub for a new release when it starts (and once a day) and shows a
notification. Right-click the tray icon > *Update to x.y.z* downloads the new
`ControllerBattery.exe`, checks its SHA-256, replaces itself and restarts. *Check for updates* checks on demand.
The previous version stays next to it as `ControllerBattery.exe.old`; to roll back, close the
app and rename that file back to `ControllerBattery.exe`.

Releasing: bump the version in `Core.cs`, run `build.bat`, create a draft with
`gh release create vX.Y.Z --draft ControllerBattery.exe`, then push the tag `vX.Y.Z`. The *build* workflow tests and
builds the Linux and macOS versions and adds them to the draft; publish it when all files are there.

## License

[MIT](LICENSE)
