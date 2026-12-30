# Color Picker: bounded preview sampling

## Defect and scope
The 48 ms DispatcherTimer capped attempted preview near 20.8 Hz. A new GDI Bitmap, Graphics, byte[676] and frozen BitmapSource per sample were discarded after use; every view sample also rebuilt text and swatch. This explains potential sluggishness/allocation churn, not a proven leak. A queued mouse-up originally looked up the session generation inside the delayed worker; stop/start before dispatch could choose an old click in the new session. Final selection could overlap the preview worker or repeat.

## Behavior
33 ms target timer (~30.3 attempt/s), monotonic 60 s lifetime. Only explicit visible tool selection uses the existing hook/capture path. One serialized worker owns one session GDI bitmap/Graphics and reusable bytes; one latest pending preview OR reserved exact click. No backlog. Mouse-up stamps current generation and coordinate before Dispatcher callback; final reservation discards queued/late preview, single final admission, no overlap. If stop wins before queued work, no capture starts; already executing synchronous native call may return, but its result is dropped and owned resources retired on completion. No claims of interrupting a blocked native GDI call. Unchanged visible RGB raster is not repainted, but stationary cursor still samples changing desktop. UI owns one WriteableBitmap per session; center HEX/RGB/swatch updates on changes, actual final raster published before Picked. Read/presentation failures cannot commit a false color; terminal listener failure cannot keep the worker busy.

## Evidence (synthetic only)
Release x64 0 errors/0 warnings; --color-sampler 30/30, in --section-ui. 100 rapid points coalesce into only latest pending preview; generation, retained resources, duplicate final, held stop/restart, neighborhood change, failure and cancellation checked. 1200 fake frames prove one worker, reusable buffer and balanced resource ownership. 160 actual Task.Run + Dispatcher frames use production GDI raster and WPF WriteableBitmap against an in-memory drawing, one GDI pair allocated/disposed and exact centers, no actual desktop capture.

Comparable 1200 warmed in-memory raster frames, same colors:
- Old per-frame Bitmap/Graphics/byte array/frozen BitmapSource: 1,660,840 managed allocation bytes; p50 0.0110 ms, p95 0.0461 ms, total 19.41 ms.
- New reusable GDI bitmap/Graphics/buffer + WriteableBitmap: 134,440 managed allocation bytes, p50 0.0014 ms, p95 0.0015 ms, total 1.78 ms.
- Two earlier repeats had the exact same allocation counts, old p95 0.0478/0.0423 ms, new 0.0027/0.0027 ms. Allocation reduction ~91.9% in this workload, timings informational.

These are CPU-side in-memory capture/projection timings (not Task.Run scheduling or screen CopyFromScreen, display composition, actual frame age, FPS, retained process RAM, or proof of no leaks). Actual multi-monitor edge capture, physical hook/cursor behavior, end-user responsiveness and DPI remain interactive acceptance. No native desktop screenshot, pointer, hook, actual clipboard or account/user data accessed during verification.
