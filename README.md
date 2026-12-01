# ScreenStats

A compact Windows 11 overlay for the clock, CPU and GPU readings, RAM use, and screen FPS. It sits at the top of the primary screen, lets clicks pass through, and fades when the pointer moves over it.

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

See [the reference notes](docs/RE-FINDINGS.md) for how ScreenStats differs from Open Perf HUD.
