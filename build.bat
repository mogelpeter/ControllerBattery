@echo off
setlocal
cd /d "%~dp0"
set "NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "FACADE=%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades"
rem Newest installed Windows 10/11 SDK
set "WINMD="
for /d %%d in ("%ProgramFiles(x86)%\Windows Kits\10\UnionMetadata\10.*") do if exist "%%d\Windows.winmd" set "WINMD=%%d"
if not defined WINMD echo No Windows 10/11 SDK found (UnionMetadata\...\Windows.winmd) & exit /b 1
"%NET%\csc.exe" /nologo /target:winexe /optimize+ /win32icon:assets\icon.ico /resource:assets\icon.png,icon.png /nowarn:1701 /out:ControllerBattery.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /r:"%NET%\System.Runtime.WindowsRuntime.dll" /r:"%FACADE%\System.Runtime.dll" /r:"%FACADE%\System.Threading.Tasks.dll" ^
  /r:"%WINMD%\Windows.winmd" ControllerBattery.cs Core.cs
if errorlevel 1 exit /b 1
echo Built ControllerBattery.exe
