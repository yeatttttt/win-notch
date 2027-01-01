[CmdletBinding()]
param([switch]$SkipChecks, [switch]$Integration, [switch]$Package, [switch]$Headless, [string]$ReleaseTag, [string]$AcceptanceRunId)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (Test-Path '.tools/dotnet/dotnet.exe') {
        $env:DOTNET_ROOT = Join-Path $PWD '.tools/dotnet'
        $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
        $env:DOTNET_CLI_HOME = Join-Path $PWD '.tools'
        $env:NUGET_PACKAGES = Join-Path $PWD '.tools/packages'
    }
    function Invoke-BuildStep {
        param([string]$Tool, [string[]]$Arguments)
        & $Tool @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$Tool failed ($LASTEXITCODE)" }
    }
    New-Item -ItemType Directory -Force artifacts | Out-Null
    $version = ([xml](Get-Content -Raw src/WinNotch.csproj)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    if ($version -notmatch '^\d+\.\d+\.\d+$' -or ($ReleaseTag -and $ReleaseTag -cne "v$version")) {
        throw "Expected tag v$version for this project, got $ReleaseTag"
    }
    if ($SkipChecks -and ($ReleaseTag -or $env:GITHUB_ACTIONS -eq 'true')) {
        throw 'CI and tagged release builds cannot skip checks'
    }
    if ($SkipChecks -and $Package) {
        throw 'Package requires fresh exact acceptance; use a non-package diagnostic build to skip checks.'
    }
    if ($AcceptanceRunId -and !$Package) { throw 'AcceptanceRunId is only for a checked Package.' }
    if ($Package) {
        if (!$AcceptanceRunId) { $AcceptanceRunId = [Guid]::NewGuid().ToString('N') }
        if ($AcceptanceRunId -cnotmatch '^[0-9a-f]{32}$') { throw 'Expected a fresh acceptance run ID' }
        $acceptanceSha = & git rev-parse HEAD
        if ($LASTEXITCODE -ne 0 -or $acceptanceSha -cnotmatch '^[0-9a-f]{40}$') { throw 'Cannot determine exact package source SHA' }
        $status = @(& git status --porcelain --untracked-files=normal)
        if ($LASTEXITCODE -ne 0 -or $status.Count) { throw 'Checked Package requires a clean source checkout.' }
        if (Test-Path -LiteralPath "artifacts/acceptance-$AcceptanceRunId") { throw 'Acceptance run ID already exists; choose a fresh one.' }
    }
    $config = @('-c','Release','-r','win-x64')
    Invoke-BuildStep dotnet (@('build','tests/checks') + $config)
    if (!$SkipChecks) {
        $checks = '.\tests\checks\bin\Release\net10.0-windows10.0.22621.0\win-x64\Checks.exe'
        if ($Package) {
            # All mandatory package suites, risk journeys and the existing
            # strict visual evidence lists must pass in a fresh isolated run
            # before publish/MSI/ZIP. Do not copy previous artifacts into it.
            & './scripts/AcceptanceGate.ps1' -Mode SelfTest
            & './scripts/AcceptanceGate.ps1' -Mode Run -ExpectedSha $acceptanceSha -RunId $AcceptanceRunId -ChecksPath $checks
        } elseif ($Headless) {
            # Preserve the shorter non-package diagnostic path (no acceptance receipt).
            foreach ($suite in '--headless','--note-shutdown','--notes-versioned','--calendar-spans','--monitor-layout','--audio-route','--mixer-target','--brightness-target','--settings-patch','--weather-detail','--antigravity-usage') {
                Invoke-BuildStep $checks @($suite)
            }
            Invoke-BuildStep $checks @('--section-core')
        }
        if ($Integration -and !$Headless) {
            Invoke-BuildStep $checks @('--media','--view')
            Invoke-BuildStep $checks @('--core','--view')
        } elseif (!$Headless -and !$Package) {
            Invoke-BuildStep $checks @()
        }
    }
    $out = 'artifacts/WinNotch'
    Invoke-BuildStep dotnet (@('publish','src') + $config + @(
        '--self-contained','true','-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=None','-o',$out))
    $files = Get-Item "$out/WinNotch.exe","$out/NOTICE.txt","$out/DOTNET-LICENSE.txt","$out/DOTNET-NOTICES.txt","$out/ZXING-LICENSE.txt","$out/TINYASR-LICENSE.txt","$out/MONTSERRAT-OFL.txt"
    if ($Package) {
        # Verify the exact candidate again after publish before packaging;
        # .NET output/source or acceptance evidence may not change meanwhile.
        & './scripts/AcceptanceGate.ps1' -Mode Verify -ExpectedSha $acceptanceSha -RunId $AcceptanceRunId -ChecksPath $checks
        $published = Get-Item -LiteralPath "$out/WinNotch.exe"
        if ($published.VersionInfo.ProductVersion -cne "$version+$acceptanceSha") { throw 'Published binary does not match accepted candidate SHA.' }
        $wix = '.\.tools\wix\wix.exe'
        if (!(Test-Path $wix)) {
            Invoke-BuildStep dotnet @('tool','install','wix','--version','4.0.6','--tool-path','.tools/wix')
        }
        # Exact official NuGet package 4.0.6; never load an unverified extension
        # from a machine/global cache or an arbitrary configured package source.
        $uiPackage = "$PWD/artifacts/WixToolset.UI.wixext.4.0.6.nupkg"
        $uiHash = 'E92C4DDAC5D17F5360291AB856C676E19FD92AF14DAFFB5D5D4B8E1E9C716B47'
        if (!(Test-Path -LiteralPath $uiPackage)) {
            Invoke-WebRequest -Uri 'https://api.nuget.org/v3-flatcontainer/wixtoolset.ui.wixext/4.0.6/wixtoolset.ui.wixext.4.0.6.nupkg' -OutFile $uiPackage
        }
        if ((Get-FileHash -LiteralPath $uiPackage -Algorithm SHA256).Hash -cne $uiHash) {
            throw 'Unexpected WiX UI package digest; do not load this extension.'
        }
        $uiArchive = [IO.Compression.ZipFile]::OpenRead($uiPackage)
        try {
            $uiEntry = $uiArchive.GetEntry('wixext4/WixToolset.UI.wixext.dll')
            if ($null -eq $uiEntry) { throw 'WiX UI extension DLL missing.' }
            $uiExtension = "$PWD/artifacts/WixToolset.UI.wixext.dll"
            [IO.Compression.ZipFileExtensions]::ExtractToFile($uiEntry,$uiExtension,$true)
        } finally { $uiArchive.Dispose() }
        $terms = & './scripts/Get-MicrosoftRedistributableTerms.ps1' -NoticePath "$out/NOTICE.txt" -RtfPath "$PWD/artifacts/MicrosoftRedistributableTerms.rtf"
        Invoke-BuildStep $wix @('build','installer/WinNotch.wxs','-arch','x64','-ext',$uiExtension,
            '-d',"AppVersion=$version",'-d',"MicrosoftTermsVersion=$($terms.Version)",
            '-bindvariable',"WixUILicenseRtf=$($terms.RtfPath)",'-o','artifacts/WinNotch-x64.msi')
        & './scripts/Test-MicrosoftRedistributableTerms.ps1' -MsiPath 'artifacts/WinNotch-x64.msi'
        Compress-Archive -LiteralPath $files.FullName -DestinationPath artifacts/WinNotch-x64.zip -Force
        $extract = "artifacts/verify-$([Guid]::NewGuid().ToString('N'))"
        Invoke-BuildStep $wix @('msi','decompile','artifacts/WinNotch-x64.msi','-x',$extract,'-o',"$extract/package.wxs")
        $hashes = (Get-ChildItem -File -Recurse $extract | Get-FileHash).Hash
        $zip = [IO.Compression.ZipFile]::OpenRead("$PWD/artifacts/WinNotch-x64.zip")
        try {
            if ($zip.Entries.Count -ne $files.Count) { throw 'Unexpected ZIP file count' }
            foreach ($file in $files) {
                $expected = (Get-FileHash $file.FullName).Hash
                if ($expected -notin $hashes) { throw "MSI payload mismatch $file" }
                $stream = $zip.GetEntry($file.Name).Open()
                try {
                    if ((Get-FileHash -InputStream $stream).Hash -ne $expected) { throw "ZIP payload mismatch $file" }
                } finally { $stream.Dispose() }
            }
        } finally { $zip.Dispose() }
        "Verified $($files.Count) files in MSI and ZIP"
        Get-FileHash artifacts/WinNotch-x64.msi,artifacts/WinNotch-x64.zip |
            ForEach-Object { "$($_.Hash.ToLowerInvariant())  $(Split-Path $_.Path -Leaf)" } |
            Set-Content artifacts/SHA256SUMS.txt -Encoding ascii
    }
} finally {
    Pop-Location
}
