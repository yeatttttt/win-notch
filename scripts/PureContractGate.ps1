#requires -Version 7.0
<#
Offline release preflight for committed pure contract projects. This is not
the native UI acceptance ledger or a device/installer/network integration proof.
Run: pwsh -NoProfile -File scripts/PureContractGate.ps1 -ExpectedSha (git rev-parse HEAD)
An exact historical commit can be tested without checking it out.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$ExpectedSha,
    [string]$Repository = (Split-Path -Parent $PSScriptRoot),
    [string]$DotnetPath
)
$ErrorActionPreference = 'Stop'
$Repository = (Resolve-Path -LiteralPath $Repository).Path
$git = (Get-Command git).Source
$gitArgs = @('-c', ('safe.directory=' + $Repository.Replace('\','/')), '-c', 'core.autocrlf=false', '-c', 'core.eol=lf', '-C', $Repository)
$env:GIT_OPTIONAL_LOCKS = '0'
function Git-Read([string[]]$Arguments) {
    $out = & $git @gitArgs @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git read/export failed: $($Arguments[0])" }
    return $out
}
$resolved = @(Git-Read @('rev-parse','--verify','--end-of-options',"$ExpectedSha^{commit}"))
if ($resolved.Count -ne 1 -or $resolved[0] -cne $ExpectedSha) { throw 'Expected exact commit could not be resolved' }
$tree = @(Git-Read @('ls-tree','-r','--name-only',$ExpectedSha))
# Preserve exact historical-commit checks without checking them out. Only one
# complete layout may be present; a mixed/missing layout is never accepted.
$legacyLayout = @($tree | Where-Object { $_ -cmatch '^checks(?:-[^/]+)?/' }).Count -gt 0
$nestedLayout = @($tree | Where-Object { $_ -cmatch '^tests/checks(?:-[^/]+)?/' }).Count -gt 0
if ($legacyLayout -eq $nestedLayout) { throw 'Missing or mixed committed test directory layout' }
$testPrefix = if ($nestedLayout) { 'tests/' } else { '' }
$required = @(
    @{Id='nic-policy'; Project='checks-connect-nic/Checks.Connect.Nic.csproj'; Marker='^PASS [1-9][0-9]* synthetic NIC/discovery lease checks; no OS NIC read, socket or firewall operation\.$'},
    @{Id='firewall-policy'; Project='checks-connect-firewall/Checks.Connect.Firewall.csproj'; Marker='^PASS pure Connect firewall policy [1-9][0-9]* checks; no operating-system firewall API called$'},
    @{Id='outbound-admission'; Project='checks-connect-send/Checks.Connect.Send.csproj'; Marker='^PASS pure outbound v2 protocol [1-9][0-9]* checks \(no sockets/files\)$'},
    @{Id='outbound-view-admission'; Project='checks-connect-send-view-policy/Checks.Connect.Send.View.Policy.csproj'; Marker='^PASS outbound view admission [1-9][0-9]* pure checks$'},
    @{Id='deferred-phone-queue'; Project='checks-connect-deferred/Checks.Connect.Deferred.csproj'; Marker='^PASS [1-9][0-9]* deferred queue policy checks$'},
    @{Id='deferred-send-coordinator'; Project='checks-connect-coordinator/Checks.Connect.Coordinator.csproj'; Marker='^PASS [1-9][0-9]* pure deferred coordinator checks\. Synthetic timer/facts/peer only; no file/network/persistence/UI operations\.$'},
    @{Id='deferred-file-manifest'; Project='checks-connect-manifest/Checks.Connect.Manifest.csproj'; Marker='^PASS [1-9][0-9]* pure manifest checks\. Synthetic facts/bytes only; no file/ACL/handle/network access performed\.$'},
    @{Id='deferred-recovery'; Project='checks-connect-recovery/Checks.Connect.Recovery.csproj'; Marker='^PASS [1-9][0-9]* pure deferred recovery checks\. Synthetic queued metadata only; no persistence/files/network or recovered authorization\.$'},
    @{Id='file-drop-routing'; Project='checks-file-drop-routing/Checks.FileDropRouting.csproj'; Marker='^PASS [1-9][0-9]* pure drop routing checks; no file or network operations$'},
    @{Id='openrgb-protocol'; Project='checks-openrgb-protocol/Checks.OpenRgbProtocol.csproj'; Marker='^PASS [1-9][0-9]* pure OpenRGB frame/negotiation/device checks$'},
    @{Id='openrgb-controls'; Project='checks-openrgb-controls/Checks.OpenRgbControls.csproj'; Marker='^PASS [1-9][0-9]* OpenRGB fixture-only control planning checks$'},
    @{Id='flight-recorder'; Project='checks-flight-recorder/Checks.FlightRecorder.csproj'; Marker='^PASS [1-9][0-9]* pure flight recorder checks\. Synthetic monotonic ticks and metrics only; no collectors/files/network/UI\. Steady 10000 samples allocated [0-9]+ bytes; fixed ring item payload [1-9][0-9]* bytes\.$'},
    @{Id='flight-recorder-export'; Project='checks-flight-recorder-export/Checks.FlightRecorder.Export.csproj'; Marker='^PASS [1-9][0-9]* pure flight recorder export checks\. Frozen synthetic snapshots only; in-memory JSON, no file/network/UI\. Maximum fixture [1-9][0-9]* bytes\.$'},
    @{Id='flight-recorder-export-gate'; Project='checks-flight-recorder-export-gate/Checks.FlightRecorder.ExportGate.csproj'; Marker='^PASS [1-9][0-9]* pure flight recorder export gate checks\. Synthetic frozen snapshots and cancellation barriers only; in-memory bytes, no file/network/UI\.$'}
)
foreach ($suite in $required) { $suite.Project = $testPrefix + $suite.Project }
$settings = $testPrefix + 'checks-settings-regression/ExtraDetailsContract.ps1'
# Explicit suite IDs, never glob-discovery. Missing required paths fail before
# any compilation. A new suite is only admitted by reviewed list modification.
$export = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
function Require-Path([string]$Path) {
    if ($Path -cnotin $tree) { throw "Required committed check/dependency missing: $Path at $ExpectedSha" }
    [void]$export.Add($Path)
}
Require-Path 'global.json'
Require-Path $settings
# Do not silently omit new shared build logic or package-source configuration.
$sharedRoots = if ($nestedLayout) { @('', 'tests/') } else { @('') }
foreach ($sharedRoot in $sharedRoots) {
    foreach ($name in @('Directory.Build.props','Directory.Build.targets','Directory.Packages.props','NuGet.Config','nuget.config','MSBuild.rsp')) {
        $path = $sharedRoot + $name
        if ($path -in $tree) { throw "Review new shared build/config file before running pure gate: $path" }
    }
}
foreach ($suite in $required) {
    Require-Path $suite.Project
    $dir = [IO.Path]::GetDirectoryName($suite.Project).Replace('\','/')
    Require-Path "$dir/Program.cs"
    foreach ($path in $tree | Where-Object { $_.StartsWith("$dir/",[StringComparison]::Ordinal) }) {
        if ([IO.Path]::GetFileName($path) -in @('Directory.Build.props','Directory.Build.targets','Directory.Packages.props','NuGet.Config','MSBuild.rsp')) {
            throw "Review nested build/config file before running pure gate: $path"
        }
        Require-Path $path
    }
    # Read each committed csproj structurally. These admitted projects must
    # depend only on implicit SDK framework refs and explicit local source links.
    [xml]$project = (Git-Read @('show',("$ExpectedSha" + ':' + $suite.Project))) -join [char]10
    if ($project.DocumentElement.GetAttribute('Sdk') -ne 'Microsoft.NET.Sdk' -or
        $project.SelectSingleNode('//*[local-name()="PackageReference" or local-name()="ProjectReference" or local-name()="FrameworkReference" or local-name()="UsingTask" or local-name()="MSBuild" or local-name()="Import" or local-name()="Target" or local-name()="Exec"]')) {
        throw "Pure gate project has unreviewed external dependency/build action: $($suite.Project)"
    }
    foreach ($link in $project.SelectNodes('//*[local-name()="Compile"][@Include]')) {
        $include = $link.GetAttribute('Include')
        if ([IO.Path]::IsPathRooted($include) -or $include -match '[*?$]' -or $include -notmatch '\.cs$') {
            throw "Unexpected source link in $($suite.Project)"
        }
        $absolute = [IO.Path]::GetFullPath([IO.Path]::Combine($Repository,$dir,$include))
        if (-not $absolute.StartsWith($Repository + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
            throw 'Linked source escapes repository'
        }
        Require-Path ([IO.Path]::GetRelativePath($Repository,$absolute).Replace('\','/'))
    }
}
if (-not $DotnetPath) {
    $local = Join-Path $Repository '.tools/dotnet/dotnet.exe'
    $DotnetPath = if (Test-Path -LiteralPath $local -PathType Leaf) { $local } else { (Get-Command dotnet).Source }
}
$DotnetPath = (Resolve-Path -LiteralPath $DotnetPath).Path
$pwsh = (Get-Process -Id $PID).Path
# Unique scratch, no shared bin/obj, real worktree files, installed app, UI,
# listeners or network. Empty NuGet sources force restore to rely on SDK packs.
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('wn-pure-contract-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $scratch) { throw 'Owned scratch path already exists' }
New-Item -ItemType Directory -Path $scratch | Out-Null
$source = Join-Path $scratch 'source'
New-Item -ItemType Directory -Path $source | Out-Null
$nuget = Join-Path $scratch 'NuGet.Config'
'<?xml version="1.0" encoding="utf-8"?><configuration><packageSources><clear /></packageSources></configuration>' | Set-Content -LiteralPath $nuget -Encoding UTF8
function Run-Child([string]$Executable, [string[]]$Arguments, [string]$Label) {
    $psi = [Diagnostics.ProcessStartInfo]::new($Executable)
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.WorkingDirectory = $source
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($a in $Arguments) { $psi.ArgumentList.Add($a) }
    $psi.Environment['DOTNET_CLI_HOME'] = Join-Path $scratch 'dotnet-home'
    $psi.Environment['NUGET_PACKAGES'] = Join-Path $scratch 'packages'
    $psi.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $psi.Environment['DOTNET_SKIP_FIRST_TIME_EXPERIENCE'] = '1'
    $psi.Environment['DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE'] = 'true'
    $psi.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'
    $psi.Environment['DOTNET_NOLOGO'] = '1'
    $child = [Diagnostics.Process]::Start($psi)
    try {
        $output = $child.StandardOutput.ReadToEndAsync()
        $errors = $child.StandardError.ReadToEndAsync()
        if (-not $child.WaitForExit(120000)) {
            $child.Kill($true); $child.WaitForExit(); throw "$Label timed out"
        }
        $stdout = $output.GetAwaiter().GetResult()
        $stderr = $errors.GetAwaiter().GetResult()
        if ($child.ExitCode -ne 0) {
            Write-Host $stdout; Write-Host $stderr
            throw "$Label failed with exit $($child.ExitCode)"
        }
        return $stdout
    } finally { $child.Dispose() }
}
$completed = [System.Collections.Generic.List[string]]::new()
try {
    $tar = Join-Path $scratch 'exact-source.tar'
    $null = Git-Read (@('archive','--format=tar',("--output=$tar"),$ExpectedSha,'--') + @($export | Sort-Object))
    $null = Run-Child (Get-Command tar).Source @('-xf',$tar,'-C',$source) 'exact source extraction'
    foreach ($path in $export) {
        $exportedPath = Join-Path $source $path
        if (-not (Test-Path -LiteralPath $exportedPath -PathType Leaf)) { throw "Committed export omitted required path: $path" }
        $expectedBlob = @(Git-Read @('rev-parse','--verify',($ExpectedSha + ':' + $path)))
        $actualBlob = @(Git-Read @('hash-object','--no-filters','--',$exportedPath))
        if ($expectedBlob.Count -ne 1 -or $actualBlob.Count -ne 1 -or $actualBlob[0] -cne $expectedBlob[0]) { throw "Committed export bytes differ: $path" }
    }
    Write-Output "PURE_CONTRACT_SOURCE_SHA=$ExpectedSha"
    foreach ($suite in $required) {
        $projectPath = Join-Path $source $suite.Project
        $common = @('-p:NuGetAudit=false','-p:ConnectLanCandidate=false','-p:UseSharedCompilation=false')
        $null = Run-Child $DotnetPath (@('restore',$projectPath,'--configfile',$nuget,'--disable-build-servers') + $common) "$($suite.Id) offline restore"
        $null = Run-Child $DotnetPath (@('build',$projectPath,'-c','Release','--no-restore','--nologo','--disable-build-servers') + $common) "$($suite.Id) compile"
        $assembly = [IO.Path]::GetFileNameWithoutExtension($suite.Project) + '.dll'
        $built = @(Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent $projectPath) 'bin/Release') -File -Recurse -Filter $assembly)
        if ($built.Count -ne 1) { throw "Expected one compiled suite assembly: $($suite.Id)" }
        $out = Run-Child $DotnetPath @($built[0].FullName) $suite.Id
        $markers = @([regex]::Matches($out, ('(?m)' + $suite.Marker.Replace('$','\r?$'))))
        if ($markers.Count -ne 1) { Write-Host $out; throw "Missing or duplicate exact success marker: $($suite.Id)" }
        $completed.Add($suite.Id)
        Write-Output ($markers[0].Value.Trim())
    }
    $out = Run-Child $pwsh @('-NoProfile','-File',(Join-Path $source $settings),'-Repository',$Repository,'-Commit',$ExpectedSha,'-SelfTest') 'settings contract and historical negative controls'
    foreach ($marker in @('PASS canonical extra-details contract:', 'PASS negative control: actual f777ad0^ pre-fix nullable style bug rejected.', 'PASS negative controls: blank RU label and crossed weather/battery preference rejected.')) {
        if (-not $out.Contains($marker,[StringComparison]::Ordinal)) { Write-Host $out; throw "Settings proof marker absent: $marker" }
    }
    $completed.Add('settings-extra-details')
    Write-Output $out.Trim()
    if ($completed.Count -ne ($required.Count + 1) -or @($completed | Sort-Object -Unique).Count -ne $completed.Count) {
        throw 'Pure contract run incomplete or duplicated'
    }
    Write-Output "PASS $($completed.Count)/$($required.Count + 1) required pure contracts at $ExpectedSha; no native WPF or device proof implied."
} finally {
    # Delete only this run's unique scratch directory, never any checkout/cache.
    $actual = (Resolve-Path -LiteralPath $scratch).Path
    $tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    if ($actual.StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $actual) -match '^wn-pure-contract-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $actual -Recurse -Force
    } else { throw 'Unsafe scratch cleanup path' }
}





