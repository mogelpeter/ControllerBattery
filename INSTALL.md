# ControllerBattery — install instructions (for Claude Code)

Tray app showing battery % of connected controllers (DualSense/DS4 via HID, Xbox Wireless via BLE GATT / XInput).
These steps are for Windows 10/11; Linux and macOS are at the end. No admin rights needed, everything is per-user (HKCU).

## Steps

1. Extract this zip to `%USERPROFILE%\source\ControllerBattery` (create folder if missing).
2. Try the prebuilt exe first: run `ControllerBattery.exe --once` from that folder.
   It prints one line per controller or `No controller connected`. Either output means it works.
3. Only if the exe fails to start (e.g. missing WinRT types / BadImageFormat), rebuild:
   - Run `cmd /c "<folder>\build.bat"` (use the full path; `cmd /c build.bat` with a relative path fails from PowerShell).
   - Requires .NET Framework 4.8 (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, built into Windows),
     the 4.8 reference assemblies (Facades), and a Windows 10 SDK with `UnionMetadata\<ver>\Windows.winmd`.
4. Enable autostart: `ControllerBattery.exe --autostart on` (writes HKCU Run key "ControllerBattery" pointing at the exe's current path — so run it from the final location).
5. Start it: launch `ControllerBattery.exe` with no args (single-instance; exits if already running).
   The tray icon auto-promotes itself to be always visible on the taskbar.

## Other
- `--autostart off` removes autostart.
- Last level is stored in `HKCU\Software\ControllerBattery\LastLevel`.
- Notification sender (name and icon): `HKCU\Software\Classes\AppUserModelId\mogelpeter.ControllerBattery` and `%LOCALAPPDATA%\ControllerBattery\icon.png`, created with the first notification.
- Verify WinRT/GATT stuff with Windows PowerShell 5.1, not pwsh 7 (pwsh 7 can't load WinRT).

## Linux
1. Download `ControllerBattery-linux-x64.tar.gz` (or `-linux-arm64`), then `mkdir -p ~/.local/bin && tar xzf ControllerBattery-linux-x64.tar.gz -C ~/.local/bin`.
2. `~/.local/bin/ControllerBattery --once` prints the levels.
3. `~/.local/bin/ControllerBattery --autostart on` (writes `~/.config/autostart`), then start it without arguments.
4. Settings and learned values: `~/.config/ControllerBattery/state`.

## macOS 14+
1. Download `ControllerBattery-osx-arm64.tar.gz` (Apple silicon) or `-osx-x64` (Intel), then `tar xzf ControllerBattery-osx-arm64.tar.gz -C /Applications`.
2. The app is not notarised by Apple, so macOS blocks a copy downloaded with a browser: `xattr -dr com.apple.quarantine /Applications/ControllerBattery.app`.
3. Open *ControllerBattery*. It has no window and no Dock icon, only the menu bar icon; *Start at login* is in its menu.
4. Levels in the terminal: `/Applications/ControllerBattery.app/Contents/MacOS/ControllerBattery --once`.
5. Settings: `~/Library/Application Support/ControllerBattery/state`. macOS shows the notifications as coming from *Script Editor*.
