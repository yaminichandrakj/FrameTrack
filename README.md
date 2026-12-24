# FrameTrack

A compact, game-aware FPS and hardware overlay for Windows.

- **Appears only while you game, or always.** The **Show overlay** switch at the top of settings (and in the tray
  menu) picks **In games** (shows when a fullscreen or borderless game is in front, hides when you alt-tab),
  **Always** (shows all the time) or **Off**.
- **Compact and clean.** One tight row, e.g. `FPS 144 | CPU 34% 62° | GPU 97% 71° | VRAM 6.2G | RAM 48%`, with a faint
  background and a soft text shadow that keeps it readable even with no background at all.
- **Resize everything.** Overall scale, number/label/unit sizes and weights, padding, spacing, corner radius,
  background and overlay opacity, colours, horizontal or vertical layout. Settings preview live, or unlock the overlay
  and drag it, scrolling over it to resize.
- **Two looks.** A single compact bar, or CleanMeter-style pills, each with optional progress rings or bars,
  a frame time graph, threshold colours (warning / critical per value) and °C or °F.
- **Accurate FPS.** Intel PresentMon measures the exact game in front (1-second average, optional 1% and 0.1% lows, frame time), or a specific app you pick.
- **Extras.** CSV recording of every stat, OLED pixel shift, network up/down, start with Windows, any LibreHardwareMonitor sensor.
- **Standalone.** Sensors come from LibreHardwareMonitor running inside FrameTrack. Defaults pick your CPU, GPU and RAM
  sensors automatically, and any sensor can be chosen in settings.

## Install

Download **`FrameTrack-Setup-x.y.z.exe`** from [Releases](../../releases) and run it. The installer:

- installs FrameTrack to Program Files and adds a Start menu shortcut (desktop shortcut optional)
- installs the .NET 8 Desktop Runtime if it's missing
- optionally installs the [PawnIO](https://pawnio.eu/) driver, which is needed for CPU temperatures
- can set FrameTrack to start when you sign in

Uninstall it from Windows Settings → Apps. A portable zip (`FrameTrack-win-x64.zip`) is also on each release; it needs
the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) and PawnIO installed yourself.

FrameTrack runs as administrator, because hardware sensors and PresentMon both need it. Turn on
**Settings → General → Start with Windows** to start it at logon without an admin prompt (it uses a scheduled task).

## Hotkeys (changeable)

| Keys | Action |
| --- | --- |
| Ctrl+Alt+F10 | Show / hide the overlay (also shows it when not in a game) |
| Ctrl+Alt+F11 | Cycle mode: In games → Always → Off |
| Ctrl+Alt+F9 | Move / resize: drag it, scroll to scale, Shift+scroll for background; double-click or Enter to lock |
| Ctrl+Alt+F12 | Start / stop recording to `Documents\FrameTrack Recordings` |

Right-click the tray icon for modes and settings. Settings are stored in `%APPDATA%\FrameTrack\settings.json`.

## Game detection

A window counts as a game if its exe is in the **Games** list, or if it covers the whole monitor and is not in the
**Ignored** list (browsers, Discord, video players and so on). If you play a game windowed, choose
**Always** next to it under Settings → Games (apps you recently had in front are listed there). Games in exclusive fullscreen can't show any overlay window,
so use borderless mode.

## Build

GitHub Actions builds every push and attaches a zip to every `v*` tag. To build locally:
`dotnet publish FrameTrack/FrameTrack.csproj -c Release -o out`, then put PresentMon's console exe in `out` as `PresentMon.exe`.

## Licence

MIT. Release builds bundle LibreHardwareMonitorLib (MPL-2.0) and Intel PresentMon (MIT); see `licenses/`.
