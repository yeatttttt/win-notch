[CmdletBinding()]
param(
    [ValidateSet('Run','Verify','SelfTest')][string]$Mode = 'Verify',
    [string]$ExpectedSha,
    [string]$RunId,
    [string]$ChecksPath
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$ledgerPath = Join-Path $PSScriptRoot 'acceptance-journeys.json'

function Assert-PlainDirectory([string]$path) {
    $folder = Get-Item -LiteralPath $path -ErrorAction Stop
    if (!$folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected owned, ordinary directory: $path"
    }
}
function Get-Hash([string]$path) {
    $file = Get-Item -LiteralPath $path -ErrorAction Stop
    if ($file.PSIsContainer -or !$file.Length -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected nonempty regular evidence file: $path"
    }
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
}
function Assert-CleanSource([string]$sha) {
    if ($sha -cnotmatch '^[0-9a-f]{40}$') { throw 'Expected exact full lowercase source SHA' }
    $head = & git -C $repo rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -cne $sha) { throw 'Acceptance source SHA changed or unavailable' }
    $status = @(& git -C $repo status --porcelain --untracked-files=normal)
    if ($LASTEXITCODE -ne 0 -or $status.Count) { throw 'Acceptance requires a clean checkout, including untracked source' }
}
function Assert-RunId([string]$id) {
    if ($id -cnotmatch '^[0-9a-f]{32}$') { throw 'Expected a fresh 32-character lowercase run ID' }
}
function Get-Ledger([string]$path) {
    $ledger = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
    if ($ledger.schema -ne 1 -or !$ledger.suites.Count -or !$ledger.journeys.Count) { throw 'Invalid acceptance ledger schema' }
    $suiteSet = @{}
    foreach ($suite in $ledger.suites) {
        if ($suite -cnotmatch '^[a-z][a-z-]+$' -or $suiteSet.ContainsKey($suite)) { throw "Invalid or duplicate suite: $suite" }
        $suiteSet[$suite] = $false
    }
    $ids = @{}
    foreach ($journey in $ledger.journeys) {
        if ($journey.id -cnotmatch '^[a-z][a-z-]+$' -or $ids.ContainsKey($journey.id) -or
            !$journey.scope -or !$suiteSet.ContainsKey($journey.suite) -or !$journey.markers.Count) {
            throw "Malformed or duplicate journey: $($journey.id)"
        }
        foreach ($marker in $journey.markers) {
            if (!$marker -or $marker -match '[\r\n]') { throw "Invalid acceptance marker: $($journey.id)" }
        }
        foreach ($frame in $journey.frames) {
            if ($frame -cnotmatch '^[A-Za-z0-9_-]+(?:/[A-Za-z0-9_-]+)*/?[A-Za-z0-9_.-]*\.png$' -or
                $frame -match '(^|/)\.\.?(/|$)') { throw "Invalid acceptance frame: $frame" }
        }
        $ids[$journey.id] = $true
        $suiteSet[$journey.suite] = $true
    }
    if ($suiteSet.Values -contains $false) { throw 'Every mandatory suite must have at least one named risk journey' }
    return $ledger
}
function Get-TestBinaries([string]$path,[string]$sha) {
    $bin = Split-Path -Parent (Resolve-Path -LiteralPath $path).Path
    if ((Split-Path -Leaf $path) -cne 'Checks.exe') { throw 'Expected Checks.exe' }
    $result = [ordered]@{}
    foreach ($name in 'Checks.exe','Checks.dll','WinNotch.exe','WinNotch.dll') {
        $file = Join-Path $bin $name
        $result[$name] = Get-Hash $file
        if (!(Get-Item -LiteralPath $file).VersionInfo.ProductVersion.EndsWith("+$sha",[StringComparison]::Ordinal)) {
            throw "Compiled test/application artifact does not carry candidate SHA: $name"
        }
    }
    return $result
}
function Get-EvidenceRows([string]$root) {
    Assert-PlainDirectory $root
    foreach ($sub in 'logs','artifacts','review') { Assert-PlainDirectory (Join-Path $root $sub) }
    $logs = @(Get-ChildItem -LiteralPath (Join-Path $root 'logs') -File -Force)
    $children = @(Get-ChildItem -LiteralPath (Join-Path $root 'artifacts') -Force -Recurse)
    if (@($children | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
        throw 'Acceptance evidence may not contain reparse points'
    }
    # All rendered PNGs in this freshly owned synthetic run, not arbitrary
    # screenshots in a user's general artifacts folder. Other fixture scratch
    # files are not evidence and are never uploaded.
    $files = $logs + @($children | Where-Object { !$_.PSIsContainer -and $_.Extension -ceq '.png' })
    $files += Get-Item -LiteralPath (Join-Path $root 'review/index.html')
    foreach ($file in $files | Sort-Object FullName) {
        $relative = [IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/')
        [pscustomobject]@{ path=$relative; sha256=(Get-Hash $file.FullName) }
    }
}
function Assert-Journeys([string]$root,$ledger) {
    # The runner captured native process exit separately. Semantic markers
    # must appear on success lines, not merely somewhere in a log.
    $logs = @{}
    foreach ($suite in $ledger.suites) {
        $path = Join-Path $root "logs/$suite.log"
        $null = Get-Hash $path
        $lines = @(Get-Content -LiteralPath $path)
        if ($lines -match '^(FAIL|ERROR|Unhandled exception|System\.[A-Za-z]+Exception|Exception|Test failed)\b') {
            throw "Explicit failed result in $suite"
        }
        $success = @($lines -match '^(OK|PASS)\b')
        if (!$success.Count) { throw "No positive result in $suite" }
        # Markers are validated as nonempty single-line strings by Get-Ledger.
        # Joining ONLY success lines with a newline is therefore equivalent
        # to an ordinal Contains on any one success line, without repeatedly
        # piping a large WPF fixture log through Where-Object per marker.
        $logs[$suite] = $success -join "`n"
    }
    foreach ($journey in $ledger.journeys) {
        foreach ($marker in $journey.markers) {
            if (!$logs[$journey.suite].Contains($marker,[StringComparison]::Ordinal)) {
                throw "Missing journey result [$($journey.id)] in --$($journey.suite): $marker"
            }
        }
        foreach ($frame in $journey.frames) {
            $file = Join-Path $root "artifacts/$frame"
            $null = Get-Hash $file
            $header = @(Get-Content -LiteralPath $file -AsByteStream -TotalCount 24)
            if ($header.Count -lt 24 -or $header[0] -ne 137 -or $header[1] -ne 80 -or
                $header[2] -ne 78 -or $header[3] -ne 71) { throw "Missing PNG evidence for $($journey.id): $frame" }
        }
    }
    # Strict lists and actual image validation are owned by the existing
    # Review-VisualBaseline script. Here require its successful report.
    $review = Join-Path $root 'review/index.html'
    $null = Get-Hash $review
    foreach ($label in 'interaction','section') {
        if (!(Select-String -LiteralPath $review -Pattern "Required $label evidence: ([1-9][0-9]*)/\1 candidate frames present\. Presence is not visual approval\." -Quiet)) {
            throw "No strict $label evidence result"
        }
    }
}
function Assert-Receipt([string]$root,[string]$sha,[string]$id,$ledger,[string]$ledgerHash,$binaries) {
    Assert-PlainDirectory $root
    $manifestPath = Join-Path $root 'manifest.json'
    $null = Get-Hash $manifestPath
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    if ($manifest.schema -ne 1 -or $manifest.sourceSha -cne $sha -or $manifest.runId -cne $id -or
        $manifest.ledgerSha256 -cne $ledgerHash -or !$manifest.completedUtc) {
        throw 'Acceptance receipt is absent, stale or not for this exact source/ledger/run'
    }
    if ($manifest.testBinaries.Count -ne $binaries.Count) { throw 'Test binary set mismatch' }
    foreach ($name in $binaries.Keys) {
        if ($manifest.testBinaries[$name] -cne $binaries[$name]) { throw "Test binary hash mismatch: $name" }
    }
    if ($manifest.suites.Count -ne $ledger.suites.Count) { throw 'Incomplete suite receipt' }
    $received = @{}
    foreach ($suite in $manifest.suites) {
        if ($suite.name -cnotin $ledger.suites -or $received.ContainsKey($suite.name) -or $null -eq $suite.exitCode -or $suite.exitCode -ne 0) {
            throw 'Unexpected, duplicated or failed suite receipt'
        }
        $received[$suite.name] = $true
    }
    $actual = @{}
    foreach ($row in Get-EvidenceRows $root) { $actual[$row.path] = $row.sha256 }
    if ($actual.Count -ne $manifest.files.Count) { throw 'Evidence file set changed since acceptance' }
    $seen = @{}
    foreach ($row in $manifest.files) {
        # Resolve against our enumerated files, never a path from the receipt.
        if (!$row.path -or !$actual.ContainsKey($row.path) -or $seen.ContainsKey($row.path) -or
            $row.sha256 -cne $actual[$row.path]) { throw "Acceptance evidence hash/path mismatch: $($row.path)" }
        $seen[$row.path] = $true
    }
    Assert-Journeys $root $ledger
}
function Write-Receipt([string]$root,[string]$sha,[string]$id,$ledger,[string]$ledgerHash,$binaries,$completed) {
    Assert-Journeys $root $ledger
    $manifest = [ordered]@{
        schema=1; sourceSha=$sha; runId=$id; completedUtc=[DateTime]::UtcNow.ToString('o')
        ledgerSha256=$ledgerHash; testBinaries=$binaries; suites=@($completed)
        files=@(Get-EvidenceRows $root)
    }
    # A failed run never emits a completed receipt.
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $root 'manifest.json') -Encoding utf8NoBOM
}
function Test-AcceptanceReceipt {
    # All fixture bytes are invented; no devices, actual settings, live WPF
    # or existing evidence touched. Preserve this small owned fixture for inspection.
    $fixture = Join-Path $repo ("artifacts/acceptance-selftest-" + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $fixture
    foreach ($sub in 'logs','artifacts','review') { $null = New-Item -ItemType Directory -Path (Join-Path $fixture $sub) }
    $sha = 'a' * 40; $id = 'b' * 32; $ledgerHash = 'C' * 64; $binaries = @{ 'Checks.dll' = ('D' * 64) }
    $ledger = @{ suites=@('synthetic'); journeys=@(@{ id='synthetic'; scope='test'; suite='synthetic'; markers=@('real journey'); frames=@('frame.png') }) }
    $log = Join-Path $fixture 'logs/synthetic.log'
    $manifestPath = Join-Path $fixture 'manifest.json'
    'OK real journey' | Set-Content -LiteralPath $log
    [IO.File]::WriteAllBytes((Join-Path $fixture 'artifacts/frame.png'),[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jV1sAAAAASUVORK5CYII='))
    'Required interaction evidence: 1/1 candidate frames present. Presence is not visual approval. Required section evidence: 1/1 candidate frames present. Presence is not visual approval.' | Set-Content -LiteralPath (Join-Path $fixture 'review/index.html')
    function Must-Reject([string]$label,[scriptblock]$action) {
        $rejected=$false
        try { & $action } catch { $rejected=$true; Write-Host "OK rejects $label ($($_.Exception.Message))" }
        if (!$rejected) { throw "Acceptance fixture unexpectedly accepted $label" }
    }
    # Compare the optimized and historical oracle on valid literal markers.
    $allLines = @('OK exact Case','INFO hidden marker','PASS left','OK right','OK repeated','OK repeated','FAIL unrelated')
    $successLines = @($allLines -match '^(OK|PASS)\b')
    $joined = $successLines -join "`n"
    foreach ($case in @(
        @{marker='exact Case';expected=$true}, @{marker='exact case';expected=$false},
        @{marker='hidden marker';expected=$false}, @{marker='unrelated';expected=$false},
        @{marker='leftOK right';expected=$false}, @{marker='left OK right';expected=$false},
        @{marker='repeated';expected=$true}, @{marker='absent';expected=$false}
    )) {
        $old = [bool]($successLines | Where-Object { $_.Contains($case.marker,[StringComparison]::Ordinal) } | Select-Object -First 1)
        $new = $joined.Contains($case.marker,[StringComparison]::Ordinal)
        if ($old -ne $new -or $new -ne $case.expected) { throw "Success-marker oracle mismatch: $($case.marker)" }
    }
    Write-Host 'OK literal success-marker oracle equivalence (case, hidden, split-line, duplicate, absent)'

    # Validate that the actual ledger reader rejects malformed line-spanning
    # marker and duplicated declarations; the joined-string assumption is
    # guaranteed by the same input admission, not by trust in fixture text.
    $testLedger = @{schema=1;suites=@('synthetic');journeys=@(@{id='synthetic';scope='test';suite='synthetic';markers=@('real journey');frames=@('frame.png')})}
    $testLedgerPath = Join-Path $fixture 'ledger.synthetic.json'
    $testLedger | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $testLedgerPath -Encoding utf8NoBOM
    $null = Get-Ledger $testLedgerPath
    $testLedger.journeys[0].markers = @("left`nOK right")
    $testLedger | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $testLedgerPath -Encoding utf8NoBOM
    Must-Reject 'line-spanning marker' { Get-Ledger $testLedgerPath }
    $testLedger.journeys[0].markers = @('real journey')
    $testLedger.suites = @('synthetic','synthetic')
    $testLedger | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $testLedgerPath -Encoding utf8NoBOM
    Must-Reject 'duplicated suite' { Get-Ledger $testLedgerPath }
    $testLedger.suites = @('synthetic')
    $testLedger.journeys = @($testLedger.journeys[0],$testLedger.journeys[0])
    $testLedger | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $testLedgerPath -Encoding utf8NoBOM
    Must-Reject 'duplicated journey' { Get-Ledger $testLedgerPath }

    Must-Reject 'missing manifest' { Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries }
    Write-Receipt $fixture $sha $id $ledger $ledgerHash $binaries @(@{name='synthetic';exitCode=0})
    Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries
    Write-Host 'OK exact fresh evidence accepted'
    Must-Reject 'old source SHA' { Assert-Receipt $fixture ('e'*40) $id $ledger $ledgerHash $binaries }
    Must-Reject 'wrong run ID' { Assert-Receipt $fixture $sha ('f'*32) $ledger $ledgerHash $binaries }
    Must-Reject 'wrong ledger' { Assert-Receipt $fixture $sha $id $ledger ('1'*64) $binaries }
    Must-Reject 'wrong compiled binary' { Assert-Receipt $fixture $sha $id $ledger $ledgerHash @{'Checks.dll'=('1'*64)} }
    $original = Get-Content -LiteralPath $manifestPath -Raw
    'OK other result' | Set-Content -LiteralPath $log
    Must-Reject 'modified check result' { Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries }
    $edited = $original | ConvertFrom-Json -AsHashtable
    foreach ($row in $edited.files) { if ($row.path -ceq 'logs/synthetic.log') { $row.sha256 = Get-Hash $log } }
    $edited | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    Must-Reject 'missing semantic result even with new digest' { Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries }
    @('OK real journey','ERROR explicit failed result') | Set-Content -LiteralPath $log
    foreach ($row in $edited.files) { if ($row.path -ceq 'logs/synthetic.log') { $row.sha256 = Get-Hash $log } }
    $edited | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    Must-Reject 'failed log with matching marker and digest' { Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries }
    'OK real journey' | Set-Content -LiteralPath $log
    $original | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    $edited = $original | ConvertFrom-Json -AsHashtable
    $edited.suites[0].exitCode=1
    $edited | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    Must-Reject 'failed suite' { Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries }
    $original | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    Move-Item -LiteralPath (Join-Path $fixture 'artifacts/frame.png') -Destination (Join-Path $fixture 'frame.held')
    Must-Reject 'missing frame' { Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries }
    Move-Item -LiteralPath (Join-Path $fixture 'frame.held') -Destination (Join-Path $fixture 'artifacts/frame.png')
    Assert-Receipt $fixture $sha $id $ledger $ledgerHash $binaries
    Write-Host 'PASS acceptance receipt fixtures: 13 refused, exact/recovered accepted'
}
if ($Mode -eq 'SelfTest') { Test-AcceptanceReceipt; return }
Assert-RunId $RunId
Assert-CleanSource $ExpectedSha
$ledger = Get-Ledger $ledgerPath
$ledgerHash = Get-Hash $ledgerPath
$binPath = (Resolve-Path -LiteralPath $ChecksPath).Path
$binaries = Get-TestBinaries $binPath $ExpectedSha
$artifactRoot = Join-Path $repo 'artifacts'
Assert-PlainDirectory $artifactRoot
$root = Join-Path $artifactRoot "acceptance-$RunId"

if ($Mode -eq 'Run') {
    # Never recycle a previous path, even if its manifest was removed.
    $null = New-Item -ItemType Directory -Path $root -ErrorAction Stop
    foreach ($sub in 'artifacts','logs','review') { $null = New-Item -ItemType Directory -Path (Join-Path $root $sub) }
    $completed = @()
    Push-Location $root
    try {
        foreach ($suite in $ledger.suites) {
            $log = Join-Path $root "logs/$suite.log"
            Write-Host "Acceptance --$suite"
            & $binPath "--$suite" 2>&1 | Out-File -LiteralPath $log -Encoding utf8
            $exit = $LASTEXITCODE
            if ($exit -ne 0) { Get-Content -LiteralPath $log -Tail 30; throw "Acceptance --$suite failed ($exit)" }
            $completed += [ordered]@{name=$suite;exitCode=$exit}
        }
    } finally { Pop-Location }
    # Use the same exact strict interaction/section allowlists and native
    # comparison report as the previous CI step, before any packaging.
    & (Join-Path $PSScriptRoot 'Review-VisualBaseline.ps1') -Candidate (Join-Path $root 'artifacts') -Output (Join-Path $root 'review/index.html') -RequireInteractionEvidence -RequireSectionEvidence
    Assert-CleanSource $ExpectedSha
    $after = Get-TestBinaries $binPath $ExpectedSha
    foreach ($name in $binaries.Keys) { if ($after[$name] -cne $binaries[$name]) { throw "Test binary changed during acceptance: $name" } }
    if ((Get-Hash $ledgerPath) -cne $ledgerHash) { throw 'Acceptance ledger changed during run' }
    Write-Receipt $root $ExpectedSha $RunId $ledger $ledgerHash $binaries $completed
}
Assert-Receipt $root $ExpectedSha $RunId $ledger $ledgerHash $binaries
Assert-CleanSource $ExpectedSha
Write-Host "PASS exact synthetic acceptance $ExpectedSha run $RunId ($(($ledger.journeys).Count) risk journeys; $($ledger.suites.Count) suites). Evidence presence is not visual approval."
