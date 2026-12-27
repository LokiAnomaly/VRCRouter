@echo off
rem Usage: build-watcher.cmd <output folder>
rem Needs the Visual Studio "Desktop development with C++" tools, or MinGW-w64 (gcc) on PATH.
setlocal
set "OUT=%~f1"
if not exist "%OUT%" mkdir "%OUT%"
cd /d "%~dp0"

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" goto gcc
set "VS="
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
if not defined VS goto gcc
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
rc /nologo /fo "%TEMP%\vrcrouter-watcher.res" watcher.rc || exit /b 1
cl /nologo /O1 /MT /W3 /DUNICODE /D_UNICODE watcher.c "%TEMP%\vrcrouter-watcher.res" /Fo"%TEMP%\vrcrouter-watcher.obj" /Fe"%OUT%\VRCRouterWatcher.exe" /link /SUBSYSTEM:WINDOWS user32.lib shell32.lib || exit /b 1
exit /b 0

:gcc
where gcc >nul 2>nul || (echo No C compiler found. & exit /b 1)
windres watcher.rc -O coff -o "%TEMP%\vrcrouter-watcher.res.o" || exit /b 1
gcc -Os -s -static -municode -mwindows -DUNICODE -D_UNICODE watcher.c "%TEMP%\vrcrouter-watcher.res.o" -o "%OUT%\VRCRouterWatcher.exe" -lshell32 || exit /b 1
exit /b 0
