[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
    [switch]$VerifyOnly
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$artifactRoot=(Resolve-Path -LiteralPath (Join-Path $root 'artifacts')).Path
$package=(Resolve-Path -LiteralPath $PackagePath).Path
if((Get-Item -LiteralPath $artifactRoot).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Invalid artifact root."}
if((Split-Path -Parent $package) -ine $artifactRoot -or
   (Split-Path -Leaf $package) -cne ('WinNotch-FlightRecorder-SyntheticSmoke-'+$SourceCommit.Substring(0,12))){throw 'Unexpected smoke package directory.'}
$packageItem=Get-Item -LiteralPath $package
if(!$packageItem.PSIsContainer -or ($packageItem.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid package directory.'}
if(Get-ChildItem -LiteralPath $package -Recurse -Force | Where-Object {($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0}){throw 'Package must not contain links or reparse points.'}
$manifestName='SMOKE-MANIFEST.json';$manifestPath=Join-Path $package $manifestName
$entryExpected='WinNotch.Integration.FlightRecorderSmokeShell.Main'
function Read-EntryPoint([string]$path){
    $stream=[IO.File]::OpenRead($path)
    try{
        $reader=[System.Reflection.PortableExecutable.PEReader]::new($stream)
        $md=[System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
        $token=$reader.PEHeaders.CorHeader.EntryPointTokenOrRelativeVirtualAddress
        if(($token -band 0xff000000) -ne 0x06000000){throw 'Unexpected managed entry-point token.'}
        $methodHandle=[System.Reflection.Metadata.Ecma335.MetadataTokens]::MethodDefinitionHandle($token -band 0x00ffffff)
        $method=$md.GetMethodDefinition($methodHandle);$type=$md.GetTypeDefinition($method.GetDeclaringType())
        return $md.GetString($type.Namespace)+'.'+$md.GetString($type.Name)+'.'+$md.GetString($method.Name)
    }finally{$stream.Dispose()}
}
$assembly=Join-Path $package 'WinNotch.dll'
$exe=Join-Path $package 'WinNotch.exe'
if(!(Test-Path -LiteralPath $assembly -PathType Leaf) -or !(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Missing isolated smoke assembly or apphost.'}
$actualEntry=Read-EntryPoint $assembly
if($actualEntry -cne $entryExpected){throw 'Refusing package: entry point is not the synthetic smoke shell.'}
$entries=@(Get-ChildItem -LiteralPath $package -File -Recurse -Force | Where-Object {$_.FullName -cne $manifestPath} | ForEach-Object {
    $relative=([IO.Path]::GetRelativePath($package,$_.FullName)).Replace('\','/')
    if($relative.StartsWith('../') -or [IO.Path]::IsPathRooted($relative)){throw 'Invalid relative package path.'}
    [ordered]@{path=$relative;bytes=[long]$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
} | Sort-Object path)
if($entries.Count -lt 2){throw 'Empty smoke package.'}
if(!$VerifyOnly){
    if(Test-Path -LiteralPath $manifestPath){throw 'Manifest already exists; use VerifyOnly.'}
    $actualCommit=(git -C $root rev-parse HEAD).Trim()
    if($LASTEXITCODE -ne 0 -or $actualCommit -cne $SourceCommit){throw 'Source commit does not match canonical checkout.'}
    if(git -C $root status --porcelain --untracked-files=all -- src voice-worker global.json){throw 'Source tree changed; refuse to label package exact.'}
    $manifest=[ordered]@{schema='winnotch.flight-recorder.synthetic-smoke';version=1;sourceCommit=$SourceCommit;entryPoint=$entryExpected;
        syntheticOnly=$true;normalCore=$false;realMetrics=$false;userProfile=$false;filesystemExport=$false;network=$false;
        build=[ordered]@{FlightRecorderCandidate=$true;FlightRecorderSmokeOnly=$true;ConnectLocalCandidate=$false;ConnectLanCandidate=$false;ConnectSmokeOnly=$false};files=$entries}
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding utf8
}
if(!(Test-Path -LiteralPath $manifestPath -PathType Leaf)){throw 'Manifest missing.'}
$verified=Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json
if($verified.schema -cne 'winnotch.flight-recorder.synthetic-smoke' -or $verified.version -ne 1 -or $verified.sourceCommit -cne $SourceCommit -or
   $verified.entryPoint -cne $entryExpected -or $verified.syntheticOnly -ne $true -or $verified.normalCore -ne $false -or $verified.realMetrics -ne $false -or
   $verified.userProfile -ne $false -or $verified.filesystemExport -ne $false -or $verified.network -ne $false -or
   $verified.build.FlightRecorderCandidate -ne $true -or $verified.build.FlightRecorderSmokeOnly -ne $true -or
   $verified.build.ConnectLocalCandidate -ne $false -or $verified.build.ConnectLanCandidate -ne $false -or $verified.build.ConnectSmokeOnly -ne $false){throw 'Invalid smoke manifest.'}
$expected=@($verified.files)
if($expected.Count -ne $entries.Count){throw 'Package file count changed.'}
$seen=@{}
foreach($file in $expected){
    if([string]::IsNullOrWhiteSpace($file.path) -or $seen.ContainsKey($file.path)){throw 'Invalid or duplicate manifest path.'}
    $seen[$file.path]=$true
    $match=@($entries|Where-Object {$_.path -ceq $file.path})
    if($match.Count -ne 1 -or $match[0].bytes -ne $file.bytes -or $match[0].sha256 -cne $file.sha256){throw ('Package content mismatch: '+$file.path)}
}
Write-Host ('PASS synthetic Flight Recorder smoke manifest: '+$entries.Count+' files; '+$SourceCommit+'; entry '+$actualEntry)
Write-Host ('WinNotch.exe SHA256 '+(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash)
