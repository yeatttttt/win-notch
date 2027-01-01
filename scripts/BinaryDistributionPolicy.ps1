#requires -Version 7.0
# GitHub runner only; no runtime app settings or user data.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EventPath,
    [AllowEmptyString()][string]$Approval = '',
    [Parameter(Mandatory)][string]$RefType,
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
# Do not infer private status from missing, malformed, or string-valued metadata.
$private = $false
try {
    $event = Get-Content -Raw -LiteralPath $EventPath | ConvertFrom-Json
    $private = ($event.repository.private -is [bool]) -and $event.repository.private
} catch {
    $private = $false
}
# The repository variable is owner-controlled. Case-sensitive exact opt-in.
$approved = $private -or ($Approval -ceq 'true')
Add-Content -LiteralPath $OutputPath -Value "approved=$($approved.ToString().ToLowerInvariant())" -Encoding utf8
if (!$approved -and $RefType -ceq 'tag') {
    throw 'Binary distribution is locked: public or unknown repository visibility requires the owner-approved WINNOTCH_BINARY_DISTRIBUTION_APPROVED=true variable. No release will be published.'
}
if (!$approved) {
    Write-Output 'Binary distribution is locked. Build and tests may run locally on the runner; package, evidence and release uploads are disabled.'
}
