@echo off
setlocal
cd /d "%~dp0"
taskkill /im ControllerBattery.exe /f >nul 2>&1
set "NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "WINMD=%ProgramFiles(x86)%\Windows Kits\10\UnionMetadata\10.0.26100.0"
set "FACADE=%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades"
"%NET%\csc.exe" /nologo /target:winexe /optimize+ /nowarn:1701 /out:ControllerBattery.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /r:"%NET%\System.Runtime.WindowsRuntime.dll" /r:"%FACADE%\System.Runtime.dll" /r:"%FACADE%\System.Threading.Tasks.dll" ^
  /r:"%WINMD%\Windows.winmd" ControllerBattery.cs
if errorlevel 1 exit /b 1
echo Built ControllerBattery.exe
