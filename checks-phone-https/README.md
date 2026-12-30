# Test-only WinNotch Connect TLS proof

Run with the installed .NET 10 SDK **on Windows** (the linked receive core uses Windows path checks):

```powershell
dotnet restore checks-phone-https/PhoneHttpsChecks.csproj
dotnet run --project checks-phone-https/PhoneHttpsChecks.csproj -c Release --no-restore
```

This standalone test links the two production receive sources, but does not reference or modify WinNotch's WPF project, installer, deployment or normal checks. It binds only HTTPS on IPv4 loopback with an OS-selected ephemeral port, uses synthetic files in an owned temporary directory and creates short-lived certificates with process-memory keys. It neither installs certificates nor turns off TLS verification; exact test DER fingerprints are pinned on each side.

Exit 0 means the full loopback proof passed. Exit 2 means Windows Schannel reported `0x8009030E` with memory-only keys during the **positive** mTLS preflight. Exit 1 is another failure. The observed Windows 11 / .NET 10.0.16 result was exit 2: the endpoint bound, local pin/raw-target policy checks passed, but the positive handshake and all later wire/priority cases remain unverified. No trust bypass or credential persistence is attempted. See [Microsoft's ephemeral-key limitation](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-troubleshooting#handshake-failed-with-ephemeral-keys).

Even a full loopback pass is not iPhone/Android interoperability or approval for LAN use. The future optional host requires a separate private, lifecycle-managed key policy, real TLS identity/trust and advertisement, measured package/runtime cost, pre-HTTP connection limits and private staging recovery. Its application cancel slot does not guarantee transport-level priority under exhausted TCP slots.
