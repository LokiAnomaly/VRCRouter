# VRCRouter

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)

An OSC router for VRChat PCVR with a Windows 11 style interface. It receives VRChat's OSC data once and forwards
it to several apps, and can start and close those apps for you.

Project page: <https://github.com/LokiAnomaly/VRCRouter>

A rebuild of [VRCRouter by ValueFactory](https://github.com/valuef/VRCRouter): the router, the configuration
program and the native helper are now one app.

## Use

1. Unzip a release and start `VRCRouter.exe`. Keep it in a folder you can write to.
2. To move from the original, close it and copy its `vrcrouter.json` and `routes` folder next to the new exe.
3. Add routes on the **Routes** page, or start from a preset (Boop Counter, VRCFaceTracking).
4. In VRChat, enable OSC in the action menu.

- VRChat sends to port **9001**; the router listens there. Apps send to VRChat on port 9000 directly.
- Closing the window stops the router and closes the apps it started and those listed under "Also close on exit".
  Minimizing keeps it running in the notification area.
- **Settings > SteamVR** starts the router with SteamVR; it then also closes when SteamVR does.

## Start with Windows

Turn on **Settings > Start with Windows and wait for VRChat**. When you sign in, only `VRCRouterWatcher.exe` starts:
a small native tray program that uses very little memory. When VRChat appears it starts VRCRouter in the tray,
which starts your apps and routing. About 15 seconds after VRChat closes, the router closes those apps and
exits, and only the watcher remains.

Started by the watcher (or by SteamVR with "Minimize to tray" on), the router starts hidden in the notification
area. Open it from the tray icon to show the window.

The router reads the settings "Wait for VRChat" and "Start with SteamVR" as before; neither is needed for this.

## Build

Needs Windows and the .NET 10 or 11 SDK. The small build needs the .NET Runtime. The watcher also needs the Visual Studio "Desktop development with C++"
tools or MinGW-w64; without them everything else is still built, and Start with Windows is unavailable. Run `build.cmd` for a standalone `publish\VRCRouter.exe`,
or `build.cmd small` for a framework-dependent build. GitHub Actions builds every push to `main`;
pushing a tag such as `v1.0.0` creates a release.

Tests: `dotnet run --project tests/VRCRouter.Tests`

## License

Copyright (C) 2026 Loki Δ∇∆ (LokiAnomaly). GPL-3.0-or-later, without any warranty; see [LICENSE](LICENSE).
Parts from other projects keep their own licenses, listed in [NOTICE.txt](NOTICE.txt) and [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt). Not affiliated with VRChat.
