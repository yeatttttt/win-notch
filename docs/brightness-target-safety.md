# Display brightness target identity

## Confirmed problem

On 2dce22c, the actual detached BrightnessPanel.ApplyPending queue + a synthetic adapter using the prior SetDdc selection copied verbatim reproduced both cases:
- two identical descriptive names, captured GDI DISPLAY1/ordinal 0 on A, switch GDI assignment to B before queued 21→72 drains: fake B=72;
- two handles under a single view, same description, reorder A/B: fake B=72.

The previous WMI Matches helper also accepts multiple provider instance suffixes with the same full PnP fragment. Its prefix includes the instance fragment, not merely the manufacturer/model; identical model by itself did **not** reproduce WMI misrouting. The old WMI setter already used the full exact provider key, so the demonstrated WMI issue is ambiguous first-match labeling, not proof of a wrong WMI device write.

## Scope of the correction

A brightness row captures a uniquely resolvable active CCD source/target pair (screen name, source/target adapter and IDs, full monitor device path) and a notification generation. The identity-only CCD query does not inspect layout axis hints, geometry, DPI, or SetDisplayConfig. A known single extended route remains operable; a cloned/duplicate/unavailable/blank source-to-target mapping cannot authorize DDC. An unrelated incomplete path does not disqualify an independently identified source. Device descriptions and physical ordinals are presentation only, not write selectors.

DXVA2 only exposes an opaque physical handle and a description. There is no documented per-index mapping from multiple physical handles in one HMONITOR to CCD target device paths. Thus DDC is writable only for one unique active target and exactly one physical handle under exactly one named HMONITOR. The write preflight checks the token, acquires the current one scoped physical handle (and verifies the same named HMONITOR after acquisition), revalidates the token, reads its valid min/max, revalidates once more, then sets brightness on that same handle and releases it in finally. No retry on another device or physical ordinal. Existing DisplaySettingsChanged and resume invalidate the generation immediately; ordinary cache invalidation for brightness readback does not.

WMI retains direct full instance-key semantics. Active provider rows with an unambiguous exact key can remain independently writable even if CCD cannot prove a GDI label. Malformed/duplicate provider readings do not authorize a write; the actual method query requires exactly one active instance matching the captured full key, and never derives a write key from a path or description. A unique full-instance prefix match can remain a label hint, only if not shared by another active route; ambiguous ones are listed as generic Windows display rows, not falsely attached to a numbered GDI screen. The prefix convention is not a documented physical identity join. No new WMI/EDID/serial probing, polling, or provider selection was introduced.

An obsolete replaced slider cannot enqueue a new intent. If a previously queued row's setter refuses, the existing panel refreshes the available readings and retains an explicit failure instead of leaving the rejected optimistic level as confirmation. Legacy Home's captured Entry delegates use the backend guard as well; its aggregate, geometry and presentation are not redesigned here.

## Limits

This is protection against identifiable OS-route changes, ambiguity and stale intents, not a universal serial-number identity guarantee. A physically replaced monitor on exactly the same port that remains indistinguishable to Windows AND emits no observed topology/resume notification cannot be proven different with these public interfaces. Native hardware changes between the last check and setter are not atomic; the same already-acquired handle is used, which can fail or complete on its intended path. No cancellation of an admitted DDC transaction is promised. DDC on unsupported/cloned/ambiguous routes is honestly read-only; exact-key WMI fallback remains available where independently reported. Added identity checks run at enumeration and explicit paced writes, not as a new idle poll; actual latency, driver/DPI compatibility and independent same-model hardware validation remain unmeasured.

Primary API contracts:
- [GetPhysicalMonitorsFromHMONITOR](https://learn.microsoft.com/windows/win32/api/physicalmonitorenumerationapi/nf-physicalmonitorenumerationapi-getphysicalmonitorsfromhmonitor) and [PHYSICAL_MONITOR](https://learn.microsoft.com/windows/win32/api/physicalmonitorenumerationapi/ns-physicalmonitorenumerationapi-physical_monitor): one GDI handle may have multiple physical monitors; returned handle + description only.
- [DISPLAYCONFIG_SOURCE_DEVICE_NAME](https://learn.microsoft.com/windows/win32/api/wingdi/ns-wingdi-displayconfig_source_device_name) and [DISPLAYCONFIG_TARGET_DEVICE_NAME](https://learn.microsoft.com/windows/win32/api/wingdi/ns-wingdi-displayconfig_target_device_name): GDI source name and target device path.
- [QueryDisplayConfig](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-querydisplayconfig): active path snapshot may change during enumeration.
- [WmiMonitorBrightness](https://learn.microsoft.com/windows/win32/wmicoreprov/wmimonitorbrightness) / [WmiMonitorBrightnessMethods](https://learn.microsoft.com/windows/win32/wmicoreprov/wmimonitorbrightnessmethods): Active and exact InstanceName key.

`Checks.exe --brightness-target`: fake route/lease/range/setter + detached actual BrightnessPanel with injected fake read and write closures. No real device query, brightness read/write, WMI child, display-layout command, user state or live app. New code was built and its pure projections tested; native interoperability is not a claim of this gate.
Final 58/58 targeted checks. Separately replayed the exact inline WMI method-selection script after replacing both real CIM cmdlet names with local fake functions: one exact active instance succeeds, duplicate/absent/inactive refuse (4/4). No actual WMI process or provider.
