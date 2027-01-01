# WinNotch

**English** · [Русский](README.ru.md)

[![Windows](https://github.com/yeatttttt/win-notch/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/yeatttttt/win-notch/actions/workflows/windows.yml)

WinNotch is a native **Windows 11 x64** utility: an interactive capsule at the edge of a monitor for media, timer, AI usage, system readings, device batteries, and everyday tools.

**[Download the MSI](https://github.com/yeatttttt/win-notch/releases/latest/download/WinNotch-x64.msi)** · **[Download the portable ZIP](https://github.com/yeatttttt/win-notch/releases/latest/download/WinNotch-x64.zip)** · [Latest release](https://github.com/yeatttttt/win-notch/releases/latest) · [SHA-256 checksums](https://github.com/yeatttttt/win-notch/releases/latest/download/SHA256SUMS.txt)

## New in 0.9.0

- **Session templates in Clipboard.** Create reusable text with named placeholders such as {{name}}, fill the fields, preview the result, and explicitly copy it. Templates and entered values are session-local; leaving the view or locking Windows clears the sensitive draft. Copy excludes Windows clipboard history and cloud sync; the resulting system clipboard contents can still be read by other apps.
- **Codex quota recovery.** Local notifications are on by default and can be disabled in Settings → Behavior. A notice requires a freshly confirmed transition from unavailable to ordinary usage allowed for the same account and Codex quota. A known, fresh reset estimate is highlighted for its last five minutes; it is not a guarantee of recovery or availability for every model. Older or unavailable CLI data do not generate a notice.
- **Smoother capsule and Settings.** The capsule's first appearance and user-selected Settings categories ease into place without blocking interaction. They respect the Windows animation preference; reduced motion uses immediate transitions.
- **Reliability and verification.** More detached WPF regression journeys cover template copy cancellation, quota transitions, category motion and ordinary controls. Actual device compatibility and clean-system upgrade behavior still require separate testing.

This private release does not enable experimental phone transfer, RGB control, Flight Recorder or communications-microphone controls.

## New in 0.8.0

- **Clipboard search.** Find text in the current group with instant, literal matching. Search does not index images, use OCR or save queries; it clears when leaving the Clipboard view or locking Windows. Bulk clear is unavailable during a search. Existing group and no-cloud copy rules remain unchanged.
- **Optional introduction.** A short, skippable guide is offered on the first explicit capsule opening for genuinely new installations. Existing users can start, resume or replay it from Settings → Help. The guide does not change ordinary preferences or personal data.
- **Named display profiles.** Save a currently connected monitor arrangement from the display layout page and preview a saved profile against the current topology. Applying a matching layout is a separate explicit action, followed by Keep/Revert and timed rollback. Nothing is applied automatically, and disconnected or incompatible targets are rejected.

The Parallel workspace introduced in 0.7 remains the foundation: direct sections, configurable collapsed modules and densities, consistent controls, and local tools.

The release does not claim support for every device or capture source. Sony vendor controls are specifically for **WH-1000XM6**, subject to actual reports and connection; other models are not claimed. [Technical details](docs/sony-xm6.md). Screenshots and instructions from the previous layout remain in the [0.6.0 documentation](https://github.com/yeatttttt/win-notch/blob/v0.6.0/README.md).

## Get started

1. Install the MSI for the current Windows user, then launch WinNotch from Start. Alternatively, extract the **complete** portable ZIP to a new folder and launch WinNotch.exe. Both include .NET 10/WPF; the package is unsigned.
2. Open the capsule section bar or the Settings gear. Settings are also accessible from the tray. Under **Language & data**, choose the interface language. The dictation language is separate.
3. Under **Collapsed capsule**, choose modules and information density. Use **Appearance** for capsule shape and accent, and **Behavior** for its position and hover behavior. Unlock and drag an empty part of the capsule toward a monitor edge to move it. Full-screen hiding, game overlay and other behaviors have their own settings.

Only one instance runs at a time. Display, hotkey, audio and device capabilities depend on Windows and available hardware.

## Media, system, and devices

- The Player uses Windows media sessions. The source app determines which playback commands, artwork and seeking features are available.
- Sound shows Windows audio controls; monitor brightness and layout controls are available only for supported targets. Confirm temporary layout changes before keeping them. System readings reflect available counters; a dash is unknown, not zero.
- AI Usage uses the installed [Codex CLI](https://developers.openai.com/codex/cli/) for Codex readings; install and sign in to the local CLI if you want to use it. No data are invented for unavailable providers.
- Low battery badges show only actual available charge readings below the chosen threshold. Other device readings may be absent.
- The optional passive game overlay does not capture input; actual game detection, display and metrics depend on the game, driver and system.

## Tools and local data

- **Notes and calendar:** events, colors, durations and notes are stored locally. Notes save to the local notebook. Dictation uses a local speech helper: choose a vault explicitly for Markdown, or save to local notes when no vault is selected. On first dictation use, the required model files (about 39 MB) are downloaded and checked against pinned hashes. A failed save keeps the pending transcript available for retry; do not forcibly end the app with pending data.
- **File shelf:** drag files onto the capsule to keep copies. Removing confirmed shelf entries deletes those copies, not the originals.
- **Clipboard:** automatic history is **enabled by default** and retains up to 50 text/image entries in memory until exit (32,000 characters per text entry, 64 MiB image budget). **Unmarked sensitive data, including passwords, can enter history.** Disable automatic collection in Settings if needed. Group metadata is separate. Source opt-out flags are honored; copying an accepted no-cloud item preserves its restriction. This is not a universal secret detector. [Clipboard policy](docs/clipboard-history-cloud-policy.md).
- **Weather:** choose a city explicitly to request forecast data; clear it to stop city-based requests. The free [Open-Meteo API](https://open-meteo.com/en/licence) is for non-commercial use; weather and geocoding data are credited to [Open-Meteo](https://open-meteo.com/) and [GeoNames](https://www.geonames.org/) ([CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)).
- **OCR and notifications:** Windows capabilities, language packs, package identity and permission determine availability. The MSI/portable build may have only local WinNotch notifications. Running as administrator is not a substitute for the required permission.

Settings and local application data are under `%LOCALAPPDATA%\WinNotch`. Back up this folder (and any chosen external notes folder) before testing an upgrade or rollback. Startup is off by default; enabling it creates a per-user Windows Run entry. Disable it in Settings before moving or uninstalling the app.

## Screen recording

Use Tools → Record or the tray recording command. Choose a window/display, quality and sound sources before starting. Actual availability depends on the source, Windows and the encoder. Stop from the capsule when available, Tools, tray, or Ctrl+Shift+F9 if registered. Finished recordings are saved to Videos → WinNotch.

**System audio is on by default and includes all apps on the default output even when recording one window. The microphone is off by default.** Disable both for silent recording.

## Updates

The MSI checks GitHub Releases and may install a verified newer MSI after approval and safe shutdown. With a private release channel, the unauthenticated checker may not reach the release; download the package through your authorized GitHub access instead. Download only trusted release assets and compare their SHA-256 checksums. The current packages are not Authenticode-signed.

For portable updates, use the verified **full ZIP** with all companion notices, extract into a new empty folder, quit the old instance normally via the tray, and launch the new EXE. The previous folder remains available for rollback; do not overwrite only the executable. If needed, enable autostart for the new copy. Older portable versions that propose an in-place EXE update should be upgraded manually using the full package. Shared local data is not part of the old portable folder, so keep its backup separately.

## Build and test

From the repository root on Windows 11 x64, use PowerShell with the .NET 10 SDK, stable Rust, MSVC Build Tools and access to NuGet/GitHub:

```powershell
.\build.ps1 -Headless -Package
```

All test projects and source checks live under `tests/`. The script uses a local SDK in `.tools\dotnet` when present. See [TinyASR helper build notes](voice-worker/README.md). Checked packages require a clean revision and fresh exact [synthetic acceptance receipt](docs/acceptance-gate.md); `-SkipChecks -Package` is refused. The gate checks safe suites, required journeys, rendered evidence, and MSI/ZIP payload hashes. Native focus, real sensors, actual recording/devices and clean-system upgrade/rollback remain separate tests; synthetic success does not establish physical compatibility. See [PLAN.md](PLAN.md) for measurements and limitations.

## Releases

Update the single Version property in [WinNotch.csproj](src/WinNotch.csproj). A stable `vMAJOR.MINOR.PATCH` tag must match the project version, point to the exact checked-out event commit, and belong to the fetched history of main. Only after the checked build and package verification succeed does GitHub Actions publish WinNotch-x64.msi, WinNotch-x64.zip, WinNotch-Voice-Source.zip, and SHA256SUMS.txt.

The current voice helper is GPL-3.0-or-later; its source archive and companion license/notice files are part of the distribution. Do not remove them. A free private release does not establish permission for future commercial closed-source distribution.

## Source license

The original WinNotch source code for which the project owner has the right to grant a license is provided under the GNU General Public License, version 3 or (at your option) any later version (**SPDX: GPL-3.0-or-later**). See [LICENSE](LICENSE). Contributions are accepted under the same license only where contributors have the right to grant it; identify any third-party material and its applicable license.

Third-party material retains its applicable terms. The [voice worker](voice-worker/LICENSE) is already GPL-3.0-or-later and uses TinyASR at its pinned revision. See [third-party notices](src/NOTICE.txt), [ZXing.Net's Apache-2.0 license](src/ZXING-LICENSE.txt) and [Montserrat's SIL OFL 1.1](src/Fonts/Montserrat-OFL.txt) for component-specific terms, including MIT-licensed references. Keep the corresponding worker source archive and companion license/notice files with distributed packages as applicable.

The GPL grant does not grant rights to third-party artwork, fonts, icons, logos, the contents of screenshots, model weights, or other independently licensed material; it does not imply endorsement. Model weights are not distributed in this repository. The application obtains them on demand from the pinned upstream location; their separate provenance and distribution/use terms require review before redistribution. The source license is not a blanket clearance for previous or future binary packages, which may contain components subject to other conditions. See [release licensing notes](docs/RELEASE_LICENSES.md).

Public or unknown-visibility repositories run the existing build and tests on the runner, but binary, synthetic evidence and release uploads are locked unless the owner explicitly sets WINNOTCH_BINARY_DISTRIBUTION_APPROVED to true after distribution-rights review. A locked tag fails rather than publishing an empty release. Private-repository workflows retain their existing behavior. Previously uploaded artifacts and releases are not changed by this gate. Do not set that variable before the distribution-rights review is complete. Before changing visibility to public, resolve retained artifacts and active runs and prevent dispatching or rerunning older ungated workflow revisions (or temporarily disable Actions); this gate cannot retroactively protect them.
