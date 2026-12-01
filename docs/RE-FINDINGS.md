# Reference: Open Perf HUD

The [Open Perf HUD source](https://github.com/Icaruk/open-perf-hud/tree/6392e86) shows two useful choices for distributing a Windows overlay: a portable executable and a tray menu for managing it. Its [`main.go`](https://github.com/Icaruk/open-perf-hud/blob/6392e86/main.go#L59-L102) separates application startup from metric collection and enforces a single running instance.

Its [FPS counter](https://github.com/Icaruk/open-perf-hud/blob/6392e86/sysstats.go#L495-L504) tracks presents for the focused application. ScreenStats keeps its existing display-wide measurement, so a video in a visible background window still counts. It measures changed images with DXGI, ignores the overlay region, and shows zero once the desktop stops changing.

The portable release reuses the original ScreenStats implementation, including its independent frame and hardware sampling. Open Perf HUD's code, icon, and artwork are not part of this project.
