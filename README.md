![ScreenStats: screen FPS and hardware readings at a glance](assets/banner.svg)

**See how often your screen actually changes.** ScreenStats is a compact Windows 11 overlay for screen FPS, CPU and GPU readings, RAM use, and the clock. The bar sits at the top of the primary display, lets clicks pass through, and fades under the pointer.

[Download v0.1.0 Preview](https://github.com/devsodage7/ScreenStats/releases/tag/v0.1.0) · [![Windows package build](https://github.com/devsodage7/ScreenStats/actions/workflows/build.yml/badge.svg)](https://github.com/devsodage7/ScreenStats/actions/workflows/build.yml)

## Live overlay

**Idle desktop**

![ScreenStats showing 0 FPS over a still desktop](assets/screenstats-idle.png)

**With an animation running**

![ScreenStats showing 62 FPS during an animation](assets/screenstats-motion.png)

Both screenshots are from the running development overlay on a plain test background.

## Run

1. Download `ScreenStats-v*-win-x64.zip` from [GitHub Releases](https://github.com/devsodage7/ScreenStats/releases) and extract it.
2. Double-click `ScreenStats.exe`. No installer or terminal is needed.
3. Use the **Screen Stats** tray icon to hide or show the bar, start it at sign-in, or quit.

ScreenStats uses the .NET Framework already included with Windows 11 x64. Temperature and NVIDIA GPU readings depend on the installed drivers. A dash means a reading is unavailable.

The portable build is unsigned. If Windows Application Control blocks it, use a build signed or approved for that computer.

If the earlier PowerShell edition is running, choose **Quit** in its tray menu before opening the EXE. If you want the EXE to start at sign-in, turn on **Start with Windows** in the new tray menu.

## What Screen FPS means

Screen FPS counts visible image changes on the primary display. A still desktop can show `0`, while a playing video or an animation raises the number. The panel's own paint updates are ignored. This is a display measurement, so it can differ from a game's render counter. Images are compared in GPU memory; no screen recording is saved or uploaded.

## Build and package

On Windows 11 x64, open Windows PowerShell in the repository and run:

```powershell
.\Build.ps1
```

The build uses the Windows .NET Framework compiler and puts `ScreenStats.exe`, the versioned ZIP and its SHA-256 checksum in `dist\`. Change the product version in `src\AssemblyInfo.cs` before preparing a new release.

In GitHub Actions, run **Build Windows package** and download its artifact. Attach the versioned ZIP and checksum to the matching GitHub release.

## Git check

Enable the optional pre-commit hook for this clone:

```powershell
git config --local core.hooksPath .githooks
```

It checks staged whitespace and catches files such as local signing keys or `dist\` output even if they are force-added.

See [the reference notes](docs/RE-FINDINGS.md) for how ScreenStats differs from Open Perf HUD.
