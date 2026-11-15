# ControllerBattery — install instructions (for Claude Code)

Tray app showing battery % of connected controllers (DualSense/DS4 via HID, Xbox Wireless via BLE GATT / XInput).
Windows 10/11 only. No admin rights needed. Everything is per-user (HKCU).

## Steps

1. Extract this zip to `%USERPROFILE%\source\ControllerBattery` (create folder if missing).
2. Try the prebuilt exe first: run `ControllerBattery.exe --once` from that folder.
   It prints one line per controller or `No controller connected`. Either output means it works.
3. Only if the exe fails to start (e.g. missing WinRT types / BadImageFormat), rebuild:
   - Run `cmd /c "<folder>\build.bat"` (use the full path; `cmd /c build.bat` with a relative path fails from PowerShell).
   - Requires .NET Framework 4.8 (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, built into Windows),
     the 4.8 reference assemblies (Facades), and a Windows 10 SDK with `UnionMetadata\<ver>\Windows.winmd`.
   - If the SDK version differs, edit the `WINMD=` path in build.bat to the installed version
     (`dir "%ProgramFiles(x86)%\Windows Kits\10\UnionMetadata"`).
4. Enable autostart: `ControllerBattery.exe --autostart on` (writes HKCU Run key "ControllerBattery" pointing at the exe's current path — so run it from the final location).
5. Start it: launch `ControllerBattery.exe` with no args (single-instance; exits if already running).
   The tray icon auto-promotes itself to be always visible on the taskbar.

## Other
- `--autostart off` removes autostart.
- Last level is stored in `HKCU\Software\ControllerBattery\LastLevel`.
- Verify WinRT/GATT stuff with Windows PowerShell 5.1, not pwsh 7 (pwsh 7 can't load WinRT).
