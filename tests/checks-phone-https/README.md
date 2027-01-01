# Test-only WinNotch Connect TLS proof

Run with the installed .NET 10 SDK **on Windows** (the linked receive core uses Windows path checks):

```powershell
dotnet restore tests/checks-phone-https/PhoneHttpsChecks.csproj
dotnet run --project tests/checks-phone-https/PhoneHttpsChecks.csproj -c Release --no-restore
```

This standalone test links the two production receive sources, but does not reference or modify WinNotch's WPF project, installer, deployment or normal checks. It binds only HTTPS on IPv4 loopback with an OS-selected ephemeral port, uses synthetic files in an owned temporary directory and creates short-lived certificates with process-memory keys. It neither installs certificates nor turns off TLS verification; exact test DER fingerprints are pinned on each side.

Exit 0 means the full loopback proof passed. Exit 2 means Windows Schannel reported `0x8009030E` with memory-only keys during the **positive** mTLS preflight. Exit 1 is another failure. The observed Windows 11 / .NET 10.0.16 result was exit 2: the endpoint bound, local pin/raw-target policy checks passed, but the positive handshake and all later wire/priority cases remain unverified. No trust bypass or credential persistence is attempted. See [Microsoft's ephemeral-key limitation](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-troubleshooting#handshake-failed-with-ephemeral-keys).

Even a full loopback pass is not iPhone/Android interoperability or approval for LAN use. The future optional host requires a separate private, lifecycle-managed key policy, real TLS identity/trust and advertisement, measured package/runtime cost, pre-HTTP connection limits and private staging recovery. Its application cancel slot does not guarantee transport-level priority under exhausted TCP slots.

## Explicit Windows named-CNG test mode

Only when separately authorized to create throwaway current-user CNG keys, run:

```powershell
dotnet run --project tests/checks-phone-https/PhoneHttpsChecks.csproj -c Release --no-restore -- --named-cng-lifecycle-only
dotnet run --project tests/checks-phone-https/PhoneHttpsChecks.csproj -c Release --no-restore -- --named-cng-proof
```

This mode uses freshly randomized Microsoft Software Key Storage Provider names, current-user scope, non-exportable policy, no overwrite and no certificate-store addition/PFX/password. An exact owned crash journal is flushed before key creation. Cleanup verifies the created handle identity, deletes only that key, and requires both an absent-name check and a fresh open returning not-found. Normal and synthetic exception paths are checked. Any unverified deletion retains the scoped journal; it is not an instruction to enumerate or automatically delete keys. No production recovery policy is implied.

Observed Windows 11 / .NET 10.0.16: explicit named-CNG lifecycle and full loopback proof passed, including positive pinned mTLS, negative credentials/clear HTTP, invalid request handling, file integrity/replay and application-level cancel priority. Six named keys in the wire run and two separate lifecycle keys were verified absent after cleanup. The default memory-only mode remains blocked as described above. No LAN or physical device was used.
