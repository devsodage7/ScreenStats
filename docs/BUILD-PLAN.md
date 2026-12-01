# Portable Windows release

The first packaged version is ScreenStats 0.1.0 for Windows 11 x64. Extract the ZIP and run `ScreenStats.exe`.

- **UI and design:** Keep the glass bar and tray controls. Give the executable and tray a matching icon.
- **Frontend:** Start the existing WinForms window through a GUI entry point, without a console.
- **Backend:** Reuse the existing desktop FPS and hardware samplers. Missing sensors display a dash.
- **Workflow:** Keep one running copy per Windows session. Start at sign-in only when selected in the tray.
- **Technology:** Compile against the .NET Framework installed with Windows. The release needs no separate packages.
- **Automation:** Use the same build script locally and in GitHub Actions to produce the executable, ZIP, and ZIP checksum.
- **Safety:** Run with the current user's permissions and keep frame comparisons in memory. Building a release does not upload or publish it.
- **Quality:** Check the Windows GUI executable, ZIP contents, package version and checksum. Smoke-test the tray and FPS where local execution policy permits.
- **Differences:** FPS follows visible changes across the primary display so background video counts. The clock and date are useful at the desktop, and the bar fades under the pointer to keep window controls visible.
