# WinNotch

**English** · [Русский](README.ru.md)

[![Windows](https://github.com/yeatttttt/win-notch/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/yeatttttt/win-notch/actions/workflows/windows.yml)

WinNotch is a native **Windows 11 x64** app that puts a small, interactive panel at the edge of any monitor. Glance at your timer, music, device batteries, and Codex limits while the panel is collapsed. Hover to open it and adjust the volume, change display brightness, record a window, or pick up files you saved earlier.

**[Download the MSI installer](https://github.com/yeatttttt/win-notch/releases/latest/download/WinNotch-x64.msi)** · **[Download the portable ZIP](https://github.com/yeatttttt/win-notch/releases/latest/download/WinNotch-x64.zip)** · [Latest release](https://github.com/yeatttttt/win-notch/releases/latest) · [SHA-256 checksums](https://github.com/yeatttttt/win-notch/releases/latest/download/SHA256SUMS.txt)

<img src="docs/screenshots/en/pet-home.png" width="650" alt="WinNotch Home with a Codex pet, timer, weather tile, player, volume, and brightness controls">

**Switch to English** by right-clicking the capsule, choosing **English** under **Язык / Language**, and clicking **Сохранить** (Save). The interface changes immediately and your timer keeps running.

[Get started](#get-started) · [Codex](#codex-limits-and-pets) · [Files](#file-shelf) · [Tools](#tools) · [Screen recording](#screen-recording) · [Build](#build-and-test)

## New in 0.6.0

- **Sony WH-1000XM6:** quick noise cancellation, ambient sound and off controls, ambient level, a dedicated device settings panel with EQ and supported listening modes, plus an optional Bluetooth codec indicator in the collapsed capsule.
- **Device battery warnings:** only devices with known charge below a configurable shared threshold appear in the collapsed capsule (20% by default; 0% disables warnings).
- **System:** CPU, GPU and RAM history is preserved across tab changes.
- **UI:** continuous slider dragging, responsive Home cards, accent-colored player controls and refined Sony icons and layout.

Sony support is specific to WH-1000XM6; other models are not claimed to be supported. [Technical details](docs/sony-xm6.md).

### New in 0.5.2

Open the Codex tab to refresh your limits immediately. The tab listens for updates and checks every 10 seconds. The collapsed capsule checks once a minute and keeps a consistent gap between the countdown and nearby widgets.

### Recording shortcut in 0.5.1

Click **Recording complete** to open File Explorer with the MP4 you just recorded selected. The button stays visible for six seconds and remains available while you hover over it.

<img src="docs/screenshots/en/recording-saved.png" width="234" alt="Recording complete button with a folder icon">

## Get started

1. **Install** by running `WinNotch-x64.msi`, then open WinNotch from Start. The unsigned installer uses `%LOCALAPPDATA%\Programs\WinNotch` for the current user. For a **portable setup**, extract `WinNotch-x64.zip` into its own folder and run `WinNotch.exe`.
2. Look for the black capsule at the top of your primary display and the four-bar icon in the system tray. Only one instance runs at a time. Full-screen apps hide the capsule by default. You can still open Settings from the tray.
3. Right-click the capsule to choose a layout, theme, and widgets. Under **Collapsed capsule**, choose any combination of Player, Codex, Timer, Clock, Device batteries, Weather, CPU, GPU, and RAM. Hiding Player here leaves playback controls available on Home and the Player tab.

Both downloads include .NET 10 and WPF. On the first launch of each version, .NET extracts native libraries to your temporary folder. Updating WinNotch also updates its bundled runtime.

### Updates

WinNotch checks GitHub Releases 45 seconds after launch and every 15 minutes after that. To check manually, right-click the tray icon and choose **Check for updates…**.

After you approve an update, an installed WinNotch downloads and verifies the MSI, installs it, and restarts after safe shutdown. For portable copies, WinNotch downloads and checks the **complete ZIP**, including license notices, but does not replace the running executable or restart. Copy the verified ZIP to a permanent location, extract all files into a new empty folder, quit the old version from the tray, and run the new WinNotch.exe. Keep the old folder for rollback; if you previously enabled autostart, enable it for the new copy. Older portable versions that still offer in-place updates must be updated manually using the full release ZIP and SHA256SUMS.txt. Versions 0.1.1 and earlier require a one-time manual update to 0.1.2.

### Move and pin the capsule

Drag an empty part of the capsule toward any edge of any monitor. When the panel is open, drag the handle beside the lock to keep it open as you move it. Release on the target monitor. The capsule snaps to the center of the nearest work-area edge, leaving room for the taskbar. It turns vertical along the left and right edges.

Flick toward an edge to send the capsule farther, or pause before releasing for precise placement. Click the lock beside the handle to prevent dragging. WinNotch remembers the monitor, edge, and lock state. If you disconnect that monitor, the capsule temporarily moves to the primary display.

Enable **Attach to the screen edge** for a flush notch, or leave it off for a floating capsule. Both support hover expansion. Turn off **Expand on hover** if you prefer to click.

| Action | Result |
| --- | --- |
| Click the capsule background | Pin the open panel or collapse it |
| Click outside a pinned panel | Collapse it |
| Click the countdown | Open the timer controls |
| Press **Esc** on a tool page | Go back to the panel |
| Right-click the capsule or click the gear | Open Settings |
| Click or drag the playback or volume slider | Seek or change the volume while dragging |
| Click the speaker | Mute or unmute system audio |
| Click the tray icon | Hide or restore WinNotch |
| Right-click the tray icon | Open the tray menu, including Settings and Exit |

## Codex limits and pets

The **Codex** tab shows your remaining quota and reset time for each period. Click the Codex card on **Home** to flip it over and see your pet. Click again to return to the quota. On the Codex tab, the pet waves when you open the page and jumps when you click it. With Windows animations disabled, the pet stays still.

<table>
  <tr><th>Quota and reset times</th><th>Click the pet to make it jump</th></tr>
  <tr>
    <td><img src="docs/screenshots/en/pet-page.png" width="430" alt="BSOD waving beside the five-hour and weekly quota rings"></td>
    <td><img src="docs/screenshots/en/pet-jump.png" width="430" alt="BSOD jumping on the Codex tab"></td>
  </tr>
</table>

The screenshots use example quotas and reset times.

### Set up Codex

Install the [Codex CLI](https://developers.openai.com/codex/cli/) and sign in with ChatGPT. WinNotch looks for `codex.exe` on `PATH`, in the local installation folder, and in the Codex directory. Until it finds the CLI, the tab, Home card, and collapsed widget stay hidden. The download button in Settings opens the setup instructions. WinNotch checks again every minute while visible. If the installer changed `PATH`, restart WinNotch.

WinNotch checks your limits when you open the Codex tab. While the tab is visible, it listens for updates from the local Codex app server and checks again every 10 seconds. Other views refresh once a minute. WinNotch also checks at reset time and runs the countdown locally. A sign-in error leaves the tab visible. WinNotch does not read chat history or authentication files.

The collapsed capsule shows the time until the five-hour limit resets. If you run out of weekly quota, it shows the weekly reset instead. When both limits are exhausted, it shows the later reset. On a vertical edge, hours and minutes appear on separate lines.

### Choose a pet

Select a pet in the Codex desktop app. WinNotch checks the selection every 30 seconds while visible. To hide both the pet and the quota countdown, turn off **Codex** under **Collapsed capsule**.

WinNotch reads `selected-avatar-id` from the `[desktop]` section of `config.toml`. It looks for custom pets in the `pets` folder under `CODEX_HOME`, which defaults to `%USERPROFILE%\.codex`. Built-in artwork loads from your local Codex installation for Windows. WinNotch does not bundle it. A fallback pet appears if the artwork is unavailable, the resource format changes, or Windows cannot decode WebP.

## Dashboard and sidebar

New installations use the sidebar. To switch from the wide layout, turn on **Sidebar instead of wide dashboard** in Settings. You can hide nine optional tabs and choose the Black, Dusk, or Ocean theme. Home, Player, Tools, and Files remain available. The wide dashboard brings the calendar, player, and workspace together, with Tools and Files in the workspace.

### Home, music, and displays

**Home** combines your timer, Codex quota, weather, and player. Use the arrows beside volume and brightness to expand the app mixer or individual display controls without leaving Home. Click the arrow again to collapse the list.

- **Player** uses Windows media sessions. It prefers the current system session, then a playing session if the current one is paused. The source app determines which controls, artwork, timing, and seeking features are available. WinNotch shortens the application ID for display.
- **Mixer** shows master volume, system sounds, and active audio sessions. If an app is missing, play audio in it first.
- **Brightness** shows a slider for each supported display. The master slider shows the average and sets all supported displays to the same level. Detection starts at launch and results are cached for one minute. External monitors use DDC/CI. Built-in displays depend on Windows driver support.
- **System** charts CPU, GPU, and RAM usage. It keeps up to 60 samples and refreshes once per second while visible. A dash means the counter is unavailable.
- **Devices** shows up to four cards per row. The ring and percentage show battery charge. Click the pencil to correct the device type or choose **Auto** to restore detection. A dash means there is no battery reading. WinNotch can query the Logitech G435 LIGHTSPEED and VXE R1 SE+ directly. The G435 percentage is an estimate based on voltage.

### Clipboard, calendar, and weather

**Clipboard** automatically remembers text and images. You can turn collection off in Settings. WinNotch keeps up to 50 entries in memory until you quit, with a limit of 32,000 characters per text entry and 64 MiB total for bitmap images. **Copied passwords can appear in history** if the source app does not mark them as sensitive.

Use **Images** to see only pictures. To organize clips, click **＋ Group**, enter a name, then assign clips to the group from **All**. Group names persist on disk. Clipboard contents stay in memory.

**Calendar** stores events locally in `%LOCALAPPDATA%\WinNotch\calendar.json`. Select a day, click **+ Event**, and enter a title and time. A dot marks days with events. Click **×** and confirm to delete an event. Calendar does not send reminders or sync with external services.

**Weather** refreshes every 20 minutes while WinNotch is visible. Enter a city on the Weather tab or clear it to stop requests. WinNotch sends the city name to [Open-Meteo Geocoding](https://open-meteo.com/en/docs/geocoding-api) and uses the first result’s coordinates for a [four-day forecast](https://open-meteo.com/en/docs). It does not detect your location automatically. Data from [Open-Meteo](https://open-meteo.com/) and [GeoNames](https://www.geonames.org/) is available under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

### Notifications

Click **Test feed** to check local WinNotch events. If **Connect Windows** is available, use it to request permission for Windows notifications.

Windows requires the [User Notification Listener capability](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener) in the package manifest. Builds without package identity may show only WinNotch events. Running as administrator does not grant this permission. **Do not disturb** controls Windows banners and leaves events in Notification Center.

### Game overlay

In Settings, open **Game overlay**, enable **Show automatically in games**, and choose the metrics you want. The overlay can show CPU, GPU and RAM usage, CPU clock speed, and wireless battery levels.

WinNotch checks the foreground window for game engine identifiers, Steam, Epic Games, Xbox, or GOG library paths, and the Direct3D full-screen signal. It also honors older game lists. Unusual install locations can lead to missed games, and other apps installed inside game libraries may trigger the overlay. Exclusive full-screen support depends on the game and driver.

Mouse input passes through to the game. Double-click the overlay to hide it. Both clicks still reach the game. Press **Alt+=** to toggle the overlay. You can change this shortcut in Settings. WinNotch registers it only while a game is active. With full-screen hiding enabled, the capsule slides off-screen during full-screen video and returns when playback leaves full screen.

For Bluetooth devices the overlay shows the lowest known charge. Hover for details. Compatible XInput controllers report battery levels in steps. Other 2.4 GHz USB receivers require device-specific protocol support.

## File shelf

Drag files onto the capsule and drop them into the highlighted area. WinNotch saves copies in `%LOCALAPPDATA%\WinNotch\Shelf` and opens **Files**. The shelf works in both layouts, ignores folders, and keeps files across restarts.

<img src="docs/screenshots/en/file-tiles.png" width="650" alt="Two of eight example files selected on the shelf">

- Drag a selection box from empty space. Hold **Ctrl** to toggle individual files or **Shift** to select a range.
- Press **Ctrl+A** or click **Select all** to select everything.
- Drag any selected tile to File Explorer to copy the whole selection.
- Press **Delete** or click the trash icon and confirm. Only the shelf copies are removed.

## Tools

Open **Tools** in the sidebar. Each tool opens on the right, keeping the sidebar in place. Use the back arrow to return to the grid.

<img src="docs/screenshots/en/sidebar-tools.png" width="650" alt="Timer presets, stopwatch, and eight tools in the sidebar layout">

| Tool | How to use it |
| --- | --- |
| Timer and stopwatch | Start a 5, 15, or 25-minute timer. The collapsed capsule shows the countdown and progress ring. Click the countdown to pause or reset it. Reset before switching modes. |
| Notes | Select a note on the left and edit it on the right. The first line becomes the title. WinNotch saves notes automatically to `%LOCALAPPDATA%\WinNotch\notes.json` and imports the old `note.txt` on first use. |
| Screenshot | Open the Windows snipping tool. |
| Record | [Record a window or display](#screen-recording) with optional system audio and microphone input. |
| Read text | Drop an image or paste with **Ctrl+V**. The panel stays open while you choose an image from **Win+V**. After recognition, copy the result. Windows needs an OCR language pack for the text. |
| Pick color | Inspect magnified pixels around the pointer. Click outside the capsule to copy a HEX value or press **Esc** to cancel. |
| QR code | Enter a URL and click **Create and copy QR code**. To scan an existing code, paste its image with **Ctrl+V**. |
| Clean link | Paste a URL and compare it with the version stripped of tracking parameters such as `utm_*`, `gclid`, and `fbclid`. Click **Copy clean link** to copy the result. |
| Dictate | [Transcribe speech locally](#dictation) and optionally save a Markdown file. |

<table>
  <tr><th>Read text from an image</th><th>Remove tracking tags</th></tr>
  <tr>
    <td><img src="docs/screenshots/en/ocr.png" width="430" alt="Image drop area with a Ctrl+V shortcut"></td>
    <td><img src="docs/screenshots/en/clean-link.png" width="430" alt="Original and cleaned example.org URLs shown together before copying"></td>
  </tr>
</table>

## Screen recording

1. Choose **Tools → Record** or **Record screen…** from the tray menu.
2. Set the maximum resolution (720p, 1080p, 1440p, or 2160p), frame rate (24, 30, or 60 fps), and bitrate (2–60 Mbps). Choose your audio sources.
3. Click **Select a window or screen**, open **Displays** or **Windows**, select a source, then click **Start recording**. If the window is minimized, restore it and refresh the list.
4. Stop with the red square on the capsule, **Stop** in Tools, **Stop recording** in the tray, or **Ctrl+Shift+F9** if the shortcut is available.
5. Click **Recording complete** to open File Explorer with the saved MP4 selected. You can also choose **Open recordings folder** from the tray to browse **Videos → WinNotch**.

<table>
  <tr><th>Recording settings</th><th>Source selection</th></tr>
  <tr>
    <td><img src="docs/screenshots/en/recording.png" width="430" alt="Resolution, frame rate, bitrate, system audio, and microphone controls"></td>
    <td><img src="docs/screenshots/en/sources.png" width="430" alt="Display picker showing two monitors and their resolutions"></td>
  </tr>
</table>

**System audio is on by default and includes all apps on the default output device, even when you record a single window.** The microphone is off by default and uses the default input device when enabled. WinNotch mixes both sources into one AAC track. Turn both off for silent video.

WinNotch remembers your quality and audio settings when recording starts. It preserves the aspect ratio and never upscales the source. Actual quality depends on the encoder and system load. Closing or resizing the captured window ends the recording.

## Dictation

1. Open **Tools → Dictate**. Choose an Obsidian vault to save Markdown files, or leave the field blank to keep the transcript in the panel.
2. Click the microphone. On first use, WinNotch downloads about 39 MB of model files for [TinyASR](https://huggingface.co/TelegramMessenger/TinyASR), Silero VAD, and TinyLID, then checks their SHA-256 hashes. A gradient glow indicates that recording is active.
3. Speak in English, Russian, or Ukrainian. WinNotch detects the language from the first few seconds and updates the transcript as you speak. Click the square to stop. The limit is five minutes.

Without a vault, copy the result before closing the page. Obsidian picks up saved notes automatically. If saving fails, the transcript stays in the panel so you can choose a different folder and try again.

## Local data and removal

The audio visualizer analyzes the default output locally during playback. It does not use the microphone, save audio, or send audio over the network. Protected content and output routed to another device can affect the visualization.

Settings are stored in `%LOCALAPPDATA%\WinNotch\settings.json`. Startup is off by default. Enabling it creates a `WinNotch` entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

Before moving or removing WinNotch, disable startup in Settings and quit from the tray. Uninstall the MSI through **Installed apps** in Windows Settings. The MSI does not manage your preferences or the startup entry created by the app.

## Build and test

Use PowerShell from the repository root on Windows 11 x64. You need the .NET 10 SDK, stable Rust, MSVC Build Tools, and access to NuGet and GitHub. The build script uses the local SDK in `.tools\dotnet` when available. See the [TinyASR helper build notes](voice-worker/README.md).

```powershell
.\build.ps1
.\build.ps1 -Integration -Package
```

The first command builds Release, tests the window and spring animations, and publishes to `artifacts\WinNotch`. Use `-SkipChecks` to skip tests. Close other WinNotch instances before running interactive tests and keep focus unchanged during activation checks.

- `-Integration` tests the window, tray, and live media session. It requires an audio output and creates a temporary Windows MediaPlayer queue with two silent WAV files. It leaves system volume unchanged.
- `-Package` downloads WiX 4.0.6 into `.tools\wix`, creates the MSI and ZIP, and compares SHA-256 hashes of installed files with the published build.

Additional checks and English UI captures are available after building.

```powershell
$checks = '.\checks\bin\Release\net10.0-windows10.0.22621.0\win-x64\Checks.exe'
& $checks --media --repeat
& $checks --core --profile
& $checks --redesign --english
```

The last command writes English screenshots to `artifacts\ui-en-*.png`. Review captures for personal data before publishing. See [PLAN.md](PLAN.md) for measurements and untested scenarios. Memory usage currently exceeds the project target.

## Releases

[GitHub Actions](.github/workflows/windows.yml) builds on pushes to `main`, pull requests to tracked development branches, and `v*` tags. Every package gate runs the headless checks plus synthetic calendar, monitor-layout, AI provider, and detached WPF suites, including settings, clipboard metadata and UI evidence at different DPI. Both packages are verified against the published files. Run `.\build.ps1 -Headless -Package` for the local equivalent. Checked packages require a fresh exact synthetic [acceptance receipt](docs/acceptance-gate.md) from a clean checkout: `-SkipChecks -Package` is refused even locally. The receipt and visual review live under the unique `artifacts/acceptance-<runId>/` directory. Real system sensor sampling remains a separate manual `--design-ui` check, not a package gate.

To publish a release, update `Version` in [WinNotch.csproj](src/WinNotch.csproj), push to `main`, and wait for checks to pass. Tag the verified commit with a matching version, for example `git tag v0.5.1`, then run `git push origin v0.5.1`. The MSI uses the project version. A tag mismatch stops publication.

After verification, GitHub Actions publishes the MSI, portable ZIP, voice helper source archive, and `SHA256SUMS.txt`. The download links at the top of this page always point to the latest stable release.
