[CmdletBinding()]
param([Parameter(Mandatory)][string]$NoticePath,
      [Parameter(Mandatory)][string]$RtfPath)
$ErrorActionPreference = 'Stop'
$text = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $NoticePath)) -replace "`r`n", "`n"
$start = '--- BEGIN MICROSOFT REDISTRIBUTABLE AGREEMENT ---'
$end = '--- END MICROSOFT REDISTRIBUTABLE AGREEMENT ---'
if (([regex]::Matches($text,[regex]::Escape($start))).Count -ne 1 -or
    ([regex]::Matches($text,[regex]::Escape($end))).Count -ne 1) { throw 'Expected exactly one Microsoft terms block.' }
$match = [regex]::Match($text,([regex]::Escape($start)+"`n"+'(?<terms>.*?)'+"`n"+[regex]::Escape($end)),[Text.RegularExpressions.RegexOptions]::Singleline)
if (!$match.Success) { throw 'Malformed Microsoft terms block.' }
$terms = $match.Groups['terms'].Value
$versionMatch = [regex]::Match($terms,'^MICROSOFT REDISTRIBUTABLE COMPONENTS - AGREEMENT (?<version>WN-MS-REDIST-[0-9]{4}-[0-9]{2}-[0-9]{2}-v[1-9][0-9]*)\n')
if (!$versionMatch.Success -or $terms -match '[^\x0A\x20-\x7E]') { throw 'Malformed terms or unsupported RTF characters.' }
$version = $versionMatch.Groups['version'].Value
# One canonical text block serves BOTH ZIP companion notice and MSI agreement.
$escaped = $terms.Replace('\','\\').Replace('{','\{').Replace('}','\}').Replace("`n","\par`n")
$rtf = '{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs20 '+$escaped+'\par}'
[IO.File]::WriteAllText($RtfPath,$rtf,[Text.Encoding]::ASCII)
[pscustomobject]@{Version=$version;Text=$terms;RtfPath=$RtfPath}
