# Monitor layout core

Restored from the preserved local feature (backup/local-main-2026-12-29,
e13f2db). Layout computation is independent of WPF and native writes.

## UI contract

- Use the process-wide MonitorLayoutController.Shared; ReadAsync() returns an
  immutable MonitorLayoutDraft. Tiles carry stable physical/native IDs,
  a friendly Name and optional DeviceName (GDI), actual oriented desktop Bounds
  in pixels, Primary and Rotation. Inches are nullable (do not invent EDID size).
  CanRotate=false means no safe orientation-axis convention has been observed; moving still works.
- The physical bottom bezel starts at Bottom and moves Left, Top, Right for
  clockwise rotations 90°, 180°, 270°. No fabricated marker if rotation is unknown.
- Rotate(id), Move(id,x,y), and Reset() return new drafts, not hardware changes.
  Draw the actual connected, non-overlapping preview; Dirty distinguishes edits.
  Editable=false means allow read-only display information but not editing/apply.
- Explicit user action only: await ApplyAsync(draft). The caller must surface
  PendingConfirmation, its Token and DeadlineUtc, and Keep/Revert. Keep calls
  ConfirmAsync(token); Revert calls RevertAsync(token). Timer automatically reverts
  after 15 seconds if the physical targets and applied mode are still current.
  Pending/CanConfirm distinguish verified confirmation from RollbackPending or
  RollbackFailed with a retained token. In rollback-only states, hide Keep,
  expose Retry revert, and keep new Apply disabled. Transitioning/unreadable
  CCD/GDI readbacks receive bounded retries; timeout retries restoration five
  times, then retains the original snapshot/token for manual retry.
- Subscribe to Changed (background notification), dispatch to UI, and read
  LastResult as authoritative rather than assuming an old event is current.
  On ordinary tray Quit or update, use the shared Core.PrepareForShutdownAsync
  permit (already wired to both callers), not an unguarded RevertPendingAsync.
  The controller closes new Apply/Keep admission synchronously via
  ShutdownInProgress, drains any already-entered native call, and restores a
  pending temporary layout under its mutex before granting the lease. A
  pending/failed rollback refuses exit and retains Retry/token. Declined
  recording/dictation, declined safety warning, or failed updater launch
  disposes the permit and reopens admission; successful exit commits the permit
  and keeps admission closed for that process. Existing voice Finish/Retry/
  Cancel remain available, but new capture reservation is blocked during exit.
  If the topology changed, never overwrite it; explain the unresolved state and
  ask before exiting. PersistenceUncertain is an explicit result flag retained
  across unchanged/rejected previews until a successful verified Keep.
  Warn about uncertain saved Windows configuration; active restore is not a
  claim about what the next Windows session will load. A second Apply is blocked
  while confirmation or the exit admission gate is pending.
  The timer survives a page close, but not a forced process termination. No OS shutdown interceptor or guarantee after forced kill/restart; a driver call already entered cannot be cancelled.
  Unconfirmed layouts are not written to the Windows display database.
- An external rearrangement or disconnected monitor invalidates the transaction.
  Do not auto-reapply, silently restore another target, or retry with substitute
  resolution/refresh. Reload a fresh draft after the user reviews the state.

## Native limits

Uses Windows 11 QueryDisplayConfig with virtual-mode and virtual-refresh-rate
awareness and fully supplied source/target modes. Source positions agree with
GetMonitorInfo; source dimensions may either be oriented desktop pixels or
remain in native axes (observed on AMD virtual paths). Infer only from a
non-square portrait, remember that exact physical ID in memory through a
roundtrip, and discard hint on topology change. No persisted hint or guess; an
initial landscape-only monitor can move but cannot rotate until orientation
evidence is known.
Active target IDs (including the physical device path), source positions, source pixel
format, target signal/refresh and scaling are verified again before native
Validate/Apply. Rotation exchanges desktop width/height on 90° parity change,
preserving target physical signal. Fully specified native-axis source/virtual
image dimensions stay unchanged; desktop-axis source/virtual dimensions swap.
Full-size region/clip follows raw source size; custom crops, clone/shared surfaces, unavailable native
modes, unidentified physical targets or inconsistent topology are read-only.

The adapter uses SDC_VALIDATE, temporary SDC_APPLY, then only after explicit
confirmation SDC_APPLY|SDC_SAVE_TO_DATABASE, with the supplied mode/refresh
flags; never SDC_ALLOW_CHANGES or invalidating a target mode to let the driver
choose an alternate. Native validation is not a guarantee of application;
read-back is compared to the exact candidate. A failed write is recovered only
when the same physical targets remain safe to restore. A failed persistence call
never claims the saved database was restored.

Sources: [DISPLAYCONFIG_SOURCE_MODE](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_source_mode),
[DISPLAYCONFIG_ROTATION](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ne-wingdi-displayconfig_rotation),
[QueryDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig),
[SetDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig),
[DISPLAYCONFIG_DESKTOP_IMAGE_INFO](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_desktop_image_info).

Tests: Checks.exe --monitor-layout uses only synthetic geometry, native
struct materialization/projection, and a fake adapter. It must not enumerate or
alter the host displays. Optional --monitor-discover is strictly read-only
and reports only display count, editability, resolutions and orientation, never
calls SetDisplayConfig. Actual Apply/Keep/rollback on a driver must be tested
later with explicit user approval; no live display mode writes are part of
these checks.
Optional --monitor-geometry prints raw source, GDI and virtual geometry only, without identifying names or native IDs. It is also read-only.

## Native axis guard and remaining lifecycle limitations

The oriented `SameLayout` check alone is not proof of the raw source/virtual-image axis convention. Two valid CCD snapshots can describe the same physical IDs, oriented desktop, rotation and signal with different raw source dimensions (native versus desktop axes); a landscape raw size may even coincide while a directly observed prior portrait convention disagrees. Immediately before each native Validate/Apply/Keep/rollback, compare the fresh actual native cookie to the expected actual cookie (raw source width/height, virtual image presence, actual bounds/rotation, identity, known axis agreement), and compare all known axes to the captured desired cookie. Any rotation or projection of the saved cookie requires known compatible axes at that boundary. Missing/mismatched cookie or contradictory/lost rotation evidence is a `MonitorTopologyUnavailableException` **before** `SetDisplayConfig`, not a changed-target assertion. Do not silently rebase, guess other driver conventions, or reconstruct raw modes from public desktop geometry. Moving/reapplying an unchanged-orientation layout with genuinely unknown but non-conflicting axes remains possible. Existing mutex/timeout/rollback logic retains the original/temporary snapshots and token after unavailable rollback; normal exit/update remains blocked until restoration can be verified. No display command can guarantee surviving a later external driver/topology change or forced process termination.

Review handoff for monitor UI: if the timer already resolved a transaction as terminal `ExternalChange` while its page was closed, `Core.ConfirmDisplayExit` currently checks `HadPending` for an external-change warning, so a later normal quit may not show that warning. This is separate from pending/uncertain rollback protections and does not permit a native write. The UI should surface the terminal outcome from authoritative `LastResult` on reopen (not claim restored); if persistent notification or explicit acknowledgement is needed when the page is closed, review a separate product/lifecycle change that distinguishes unresolved post-write external changes from harmless preflight refusals. Do not add blanket shutdown prompts or auto-reapply in this guard. `PersistenceUncertain` already survives later results and is surfaced at normal exit. The controller does not intercept OS-forced shutdown, and compare/read-back is not an OS-level atomic lock against other concurrent external tools.

Additional `--monitor-layout` fixtures are pure Materialize/BuildArrays plus a fake adapter calling the same pre-native guards. They reproduce equal public geometry with opposed raw-axis convention, missing evidence, allowed stable two-convention roundtrips and unknown-axis move, Validate→Apply/Keep race, blocked rollback/shutdown/timeout and retained retry on compatible readback. No live query, ValidateFlag, SetDisplayConfig, hardware writes or app launch occurred in this follow-up.
