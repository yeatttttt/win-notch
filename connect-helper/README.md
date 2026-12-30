# Dormant optional Connect helper

This win-x64 self-contained, untrimmed standalone build deliberately includes the ASP.NET Core runtime, but does **not** create Kestrel, certificates, or a LAN listener yet. With no arguments it exits immediately. There is no WinNotch startup, service, installer component or UI binding. The core-only comparison excludes just the framework reference; it is not an alternate deployment mode.

For offline measurements with a populated local .NET 10 runtime cache, set `NUGET_PACKAGES` to that cache, then run in the repository:

```powershell
dotnet restore connect-helper/WinNotch.Connect.Helper.csproj --source $env:NUGET_PACKAGES -p:NuGetAudit=false
dotnet publish connect-helper/WinNotch.Connect.Helper.csproj -c Release --no-restore -o artifacts/connect-helper-full
dotnet restore connect-helper/WinNotch.Connect.Helper.csproj --source $env:NUGET_PACKAGES -p:NuGetAudit=false -p:MeasureCoreOnly=true
dotnet publish connect-helper/WinNotch.Connect.Helper.csproj -c Release --no-restore -p:MeasureCoreOnly=true -o artifacts/connect-helper-core
dotnet run --project checks-connect-helper/Checks.Connect.Helper.csproj -c Release -- <absolute-full-helper-exe-path>
```

Measured uncompressed publish directories include runtime files and PDBs, about 105.5 MiB full versus 76.9 MiB Core-only (~28.6 MiB additional ASP.NET runtime/dependency cost). This is not a measured MSI/download size, production host runtime RAM, or a distribution-ready signed package.

The named-pipe seam uses a protected actual current **user SID** allow ACL with explicit NETWORK SID deny, a noninheritable handle, exact OS process ID checks and server owner verification, fixed-size random nonce proof, bounded startup/stop and parent disconnect shutdown. This avoids .NET 10's [token-owner SID caveat](https://github.com/dotnet/runtime/issues/123903). Tests inspect the actual ACL and run only locally spawned synthetic processes; no foreign-account or remote pipe connection is attempted. It is not a boundary against injection by a hostile same-user process. Future installation must verify the helper binary/path, enforce opt-in lifecycle, private staging/CNG cleanup, network trust, licensing and actual-device compatibility before activation.

Dormant owner workspace: only explicit enable creates a unique protected actual-User-SID root and lock. Stage active/completed/aborted records and bounded CNG intents are durably flushed; named per-user non-exportable software-KSP keys carry a matching persisted ownership marker. Recovery prevalidates all exact known journals before deleting a proven key, verifies fresh absence, and refuses ambiguous/nonempty staging rather than guessing which files can be deleted. No activation call is wired; actual final export must precede marking a stage complete. Same-user hostile races, partial directory creation, and ambiguous payload require explicit future recovery UI; no recursive orphan cleanup is provided.
