@echo off
rem Builds Halation.exe with the C# 5 compiler that ships with Windows. No SDK needed.
setlocal
cd /d "%~dp0"
set FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set MD=%WINDIR%\System32\WinMetadata
"%FX%\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /out:Halation.exe /win32manifest:app.manifest ^
  /r:"%FX%\System.Runtime.dll" /r:"%FX%\System.Runtime.WindowsRuntime.dll" /r:"%FX%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"%MD%\Windows.Foundation.winmd" /r:"%MD%\Windows.Media.winmd" /r:"%MD%\Windows.Storage.winmd" ^
  src\*.cs || exit /b 1
start /wait "" Halation.exe --selftest || (echo Self-test failed & exit /b 1)
echo Built Halation.exe
