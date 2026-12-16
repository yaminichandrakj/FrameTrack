# SlimMeter

A compact, game-aware FPS and hardware overlay for Windows. It uses the sensor helper
(`HardwareMonitor.exe`) that ships with [CleanMeter](https://github.com/Danil0v3s/CleanMeter), and replaces only the overlay:

- **Auto mode:** appears only when a fullscreen or borderless game is in front, and hides when you alt-tab.
  **Always** and **Off** modes are there too.
- **Compact:** one tight row, for example `FPS 144 | CPU 34% 62° | GPU 97% 71° | VRAM 6.2G | RAM 48%`. The background,
  padding and spacing are all adjustable, and a soft text shadow keeps it readable even with no background.
- **Free resizing:** overall scale, separate number, label and unit sizes, weights, spacing, corner radius, opacity
  and colours. Settings preview live. You can also unlock the overlay, drag it, and scroll over it to resize.

## Requirements

- Windows 10/11 with the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- CleanMeter installed, for `HardwareMonitor.exe`. SlimMeter starts it with an admin prompt if it isn't already running.
- SlimMeter runs as admin, like the sensor helper. That lets it tell PresentMon to measure only the game in front.
  "Start with Windows" uses a scheduled task, so there's no admin prompt at logon.
  Alternatively, put a `HardwareMonitor` folder next to `SlimMeter.exe`, or set its path in settings.

## Hotkeys (changeable)

| Keys | Action |
| --- | --- |
| Ctrl+Alt+F10 | Show / hide the overlay (also shows it when not in a game) |
| Ctrl+Alt+F11 | Cycle mode: Auto → Always → Off |
| Ctrl+Alt+F9 | Move / resize: drag it, scroll to scale, Shift+scroll for background; double-click or Enter to lock |

Right-click the tray icon for modes and settings. Settings are stored in `%APPDATA%\SlimMeter\settings.json`.

## Game detection

A window counts as a game if its exe is in the **Games** list, or if it covers the whole monitor and is not in the
**Ignored** list (browsers, Discord, video players and so on). If a game runs windowed, add it from
Settings → Behaviour → "Add the last app I had in front". Exclusive-fullscreen games can't show any overlay window,
so use borderless mode.

## Build

GitHub Actions builds every push. Download `SlimMeter-win-x64` from the run's artifacts, or push a `v*` tag to get a
release zip. To build locally, run `dotnet publish SlimMeter/SlimMeter.csproj -c Release -o out`.
