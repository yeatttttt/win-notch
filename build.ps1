[CmdletBinding()]
param([switch]$SkipChecks, [switch]$Integration, [switch]$Package, [switch]$Headless, [string]$ReleaseTag)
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
        Write-Warning 'Local package with checks skipped: not verified for release.'
    }
    $config = @('-c','Release','-r','win-x64')
    Invoke-BuildStep dotnet (@('build','checks') + $config)
    if (!$SkipChecks) {
        $checks = '.\checks\bin\Release\net10.0-windows10.0.22621.0\win-x64\Checks.exe'
        if ($Headless -or $Package) {
            # Common release gate, regardless of workflow event or target branch.
            # --headless already runs note-storage, both updater safety fixtures,
            # monitor history, battery/pet demand and fake Sony protocol checks.
            # The additional audio fixtures use fake endpoints and detached
            # controls; versioned notes uses exclusively owned temporary fixtures.
            foreach ($suite in '--headless','--note-shutdown','--notes-versioned','--calendar-spans','--monitor-layout','--audio-route','--mixer-target','--brightness-target','--settings-patch','--weather-detail','--antigravity-usage') {
                Invoke-BuildStep $checks @($suite)
            }
            if ($Package) {
                # Detached WPF fixtures; section-ui includes section-core.
                # The design-system variant does not sample the host's devices/processes.
                foreach ($suite in '--oled-ui','--sony-ui','--design-ui-synthetic','--pages-ui','--section-ui') {
                    Invoke-BuildStep $checks @($suite)
                }
            } else {
                Invoke-BuildStep $checks @('--section-core')
            }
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
        $wix = '.\.tools\wix\wix.exe'
        if (!(Test-Path $wix)) {
            Invoke-BuildStep dotnet @('tool','install','wix','--version','4.0.6','--tool-path','.tools/wix')
        }
        Invoke-BuildStep $wix @('build','installer/WinNotch.wxs','-arch','x64','-d',"AppVersion=$version",'-o','artifacts/WinNotch-x64.msi')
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
