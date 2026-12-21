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
- Verify WinRT/GATT stuff with Windows PowerShell 5.1, not pwsh 7 (pwsh 7 can't load WinRT).

## Linux / macOS
1. Unpack `ControllerBattery-<system>.tar.gz` to a permanent place, e.g. `~/.local/bin`, and run `chmod +x ControllerBattery`.
2. `./ControllerBattery --once` prints the levels. macOS blocks unsigned downloads: `xattr -d com.apple.quarantine ControllerBattery`.
3. `./ControllerBattery --autostart on` (`~/.config/autostart` or `~/Library/LaunchAgents`), then start it without arguments.
4. Settings and learned values: `~/.config/ControllerBattery/state` or `~/Library/Application Support/ControllerBattery/state`.
