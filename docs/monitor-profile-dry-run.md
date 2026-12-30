# P001 named display layouts

0.8 integrates the exact pure capture/plan semantics reviewed in
57b8847317415132bf9bf8f0755b70a3223e5306, plus presentation principles from
fa889c8f2cb7c7a0e3c2b92b8cfc1a54ac912bc3. This is display geometry only,
not an audio/microphone/DDC input-swap or automatic workplace automation.

- Save only a freshly read, settled and editable actual topology. Dirty
  previews, pending/uncertain restoration, unsupported modes, and shutdown
  cannot be captured. A successful serialized read of a known terminal
  stale/rejected/external outcome can furnish a fresh observation proof
  without changing that last outcome; unknown/failed-confirmation/rollback
  states stay blocked.
- A profile stores an opaque stable GUID, bounded unique user label, source
  and target adapter/id, exact device path, oriented bounds, rotation,
  primary flag and non-layout mode stamp. No friendly-name remapping, raw
  CCD/native cookie, old CanRotate hint or active token is persisted. IDs are
  conservative local identifiers; a reboot, driver change or reconnect may
  require a new profile if Windows changes them.
- JSON sidecar monitor-profiles.json, v1, max 12 profiles/64 placements each,
  <=2 MiB. Strict schema, complete geometry admission and unique names/IDs;
  corrupt or unreadable files are never repaired by a write. Same-process
  serialized exact-byte revision CAS (WinNotch is single-instance), write
  and flush an exclusively owned same-directory temp, recheck, atomic rename.
  No absolute power-loss or arbitrary non-cooperating external editor CAS
  guarantee is implied. Read creates no file; only explicit metadata actions
  persist. Prior versions ignore this new sidecar; no settings migration.
- Plan rechecks exact complete targets, primary, non-layout mode and rotation
  parity against a fresh snapshot. No auto Arrange/snap. A preview is not
  execution or hardware validation. Exact staged draft keeps only that
  snapshot's fresh native cookie and validates before/after diff, not old
  saved native arrays.
- Explicit existing Apply uses the process-wide MonitorLayoutController:
  fresh exact readback, Candidate, native Validate/current basis, a single
  full layout SetDisplayConfig without AllowChanges, temporary write,
  verified Keep/Revert/15-second rollback and shutdown admission. Opening,
  saving, selecting, previewing and removing a profile NEVER issue native
  writes. Timeout recovery is not guaranteed after forced process kill.
- Proof includes the original 49 pure dry-run checks and bounded JSON/CAS,
  malformed/locked storage, fresh proof and fake controller checks. No actual
  monitor/device read, write, capture, or display configuration is done in
  the fixtures.