#requires -Version 7.0
# Execute the actual workflow policy against disposable JSON fixtures; no GitHub calls.
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..'
$policy = Join-Path $PSScriptRoot 'BinaryDistributionPolicy.ps1'
$workflow = Get-Content -Raw -LiteralPath (Join-Path $root '.github/workflows/windows.yml')
$gate = "if: steps.distribution_policy.outputs.approved == 'true'"
if ([regex]::Matches($workflow,[regex]::Escape($gate)).Count -ne 3) { throw 'Expected three guarded upload/source archive steps' }
$guardedUploads = '(?m)^      - uses: actions/upload-artifact@[^\r\n]+\r?\n        ' + [regex]::Escape($gate)
if ([regex]::Matches($workflow,$guardedUploads).Count -ne 2) { throw 'Every upload must use the exact gate' }
$guardedSourceArchive = '(?m)^      - name: Package the TinyASR helper source\r?\n        ' + [regex]::Escape($gate)
if ($workflow -notmatch $guardedSourceArchive) { throw 'Source archive packaging must use the exact gate' }
if ($workflow -notmatch '(?m)^      - name: Determine binary distribution permission\r?\n        id: distribution_policy\r?\n' -or
    $workflow.IndexOf('id: distribution_policy') -gt $workflow.IndexOf('uses: actions/upload-artifact@')) { throw 'Distribution policy must precede uploads' }
if ($workflow -notmatch "(?m)^\s+if: github\.event_name == 'push' && startsWith\(github\.ref, 'refs/tags/v'\) && needs\.build\.outputs\.binary_distribution_approved == 'true'\r?$") { throw 'Release job lacks output gate' }
if ($workflow -notmatch '(?m)^\s+binary_distribution_approved: \$\{\{ steps\.distribution_policy\.outputs\.approved \}\}\r?$') { throw 'Missing build job output' }
if ([regex]::Matches($workflow,'(?m)^\s+- uses: actions/upload-artifact@').Count -ne 2) { throw 'New upload route requires review' }
if ($workflow -notmatch '(?m)^      - name: Build, test and verify both packages\r?\n        shell: pwsh' -or
    $workflow -notmatch '(?m)^      - name: Verify exact synthetic acceptance receipt\r?\n        shell: pwsh') { throw 'Existing ephemeral build or acceptance was disabled' }
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('wn-distribution-policy-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $tmp) { throw 'Fixture directory exists' }
New-Item -ItemType Directory -Path $tmp | Out-Null
$eventPath = Join-Path $tmp 'event.json'
$outputPath = Join-Path $tmp 'output.txt'
$cases = @(
    @{Name='private'; Json='{"repository":{"private":true}}'; Private=$true},
    @{Name='public'; Json='{"repository":{"private":false}}'; Private=$false},
    @{Name='missing'; Json='{}'; Private=$false},
    @{Name='null'; Json='{"repository":{"private":null}}'; Private=$false},
    @{Name='string'; Json='{"repository":{"private":"true"}}'; Private=$false},
    @{Name='invalid'; Json='{'; Private=$false},
    @{Name='numeric'; Json='{"repository":{"private":1}}'; Private=$false},
    @{Name='array'; Json='{"repository":{"private":[true]}}'; Private=$false}
)
$count = 0
try {
    foreach ($case in $cases) {
        Set-Content -LiteralPath $eventPath -Value $case.Json -Encoding utf8
        foreach ($approval in @($null, '', 'true', 'false', 'TRUE', ' true ')) {
            foreach ($refType in 'branch', 'tag') {
                Set-Content -LiteralPath $outputPath -Value '' -NoNewline -Encoding utf8
                $expected = $case.Private -or ($approval -ceq 'true')
                $failed = $false
                try { & $policy -EventPath $eventPath -Approval $approval -RefType $refType -OutputPath $outputPath | Out-Null }
                catch { $failed = $true }
                if ($failed -ne (!$expected -and $refType -ceq 'tag')) { throw "Unexpected exit: $($case.Name)/$approval/$refType" }
                if ((Get-Content -Raw -LiteralPath $outputPath).Trim() -cne "approved=$($expected.ToString().ToLowerInvariant())") {
                    throw "Unexpected output: $($case.Name)/$approval/$refType"
                }
                $count++
            }
        }
    }
} finally {
    Remove-Item -LiteralPath $eventPath,$outputPath -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $tmp -ErrorAction SilentlyContinue
}
Write-Output "PASS $count binary-distribution policy cases and workflow route guards; no uploads, releases, or network."
