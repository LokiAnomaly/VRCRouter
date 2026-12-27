@echo off
setlocal
cd /d "%~dp0"
rem Needs the .NET 10 or 11 SDK.
rem   build.cmd          one standalone VRCRouter.exe (users need nothing installed)
rem   build.cmd small    small build that needs the .NET Desktop Runtime
if /i "%~1"=="small" (
  set "OPTIONS=--self-contained false"
) else (
  set "OPTIONS=--self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true"
)
dotnet publish src\VRCRouter.Desktop -c Release -r win-x64 %OPTIONS% -p:DebugType=none -o publish
if errorlevel 1 (pause & exit /b 1)
copy /y LICENSE publish >nul
copy /y NOTICE.txt publish >nul
call src\VRCRouter.Watcher\build-watcher.cmd publish
if errorlevel 1 echo The watcher was not built: Start with Windows will not be available.
echo.
echo Built publish\VRCRouter.exe
pause
