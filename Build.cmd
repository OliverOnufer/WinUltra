@echo off
rem Builds Ostrov.exe: one file with the icon inside. It runs from wherever it is kept and shows a
rem setup window on first run, where each part (start-up, shortcut, clipboard history, notification
rem pop-ups, frosted glass, Caps Lock pop-up) is switched on or off by the person using it.
rem Needs only what ships with Windows 11 plus the Windows SDK metadata for the WinRT APIs.
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set WPF=%FW%\WPF
set WINMD=C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd
if not exist Ostrov.ico powershell -NoProfile -File MakeIcon.ps1
rem Three builds. They are the same app and differ only in how smooth the animations are:
rem   Ostrov.exe          120 frames per second, the standard build
rem   Ostrov-HighFPS.exe   144 frames per second, for 144 Hz and faster screens
rem   Ostrov-LowFPS.exe     60 frames per second, for slower or older PCs
rem The symbols are in quotes because cmd treats a bare semicolon as an argument separator.
call :build Ostrov.exe "FRIENDS"
call :build Ostrov-HighFPS.exe "FRIENDS;HIGHFPS"
call :build Ostrov-LowFPS.exe "FRIENDS;LOWFPS"
exit /b

:build
rem %1 = output file, %2 = compile symbols
"%FW%\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /define:%~2 /out:%~1 /win32icon:Ostrov.ico /win32manifest:Ostrov.manifest ^
 /r:"%WPF%\PresentationFramework.dll" /r:"%WPF%\PresentationCore.dll" /r:"%WPF%\WindowsBase.dll" /r:"%FW%\System.Xaml.dll" ^
 /r:"%FW%\System.Windows.Forms.dll" /r:"%FW%\System.Drawing.dll" ^
 /r:"%FW%\System.Management.dll" /r:"%FW%\System.Web.Extensions.dll" /r:"%FW%\System.IO.Compression.dll" /r:"%FW%\System.IO.Compression.FileSystem.dll" ^
 /r:"%FW%\System.Runtime.dll" /r:"%FW%\System.Runtime.WindowsRuntime.dll" /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
 /r:"%WINMD%" ^
 /resource:Ostrov.ico,Ostrov.ico ^
 src\Ostrov.cs src\Island.cs src\Extras.cs src\Setup.cs
