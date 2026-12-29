param(
    [string]$Candidate = (Join-Path $PSScriptRoot '../artifacts'),
    [string]$Baseline = (Join-Path $PSScriptRoot '../docs/visual-baselines'),
    [string]$Output = (Join-Path $PSScriptRoot '../artifacts/visual-review/index.html')
)
$ErrorActionPreference = 'Stop'
$Candidate = (Resolve-Path -LiteralPath $Candidate).Path
$Baseline = (Resolve-Path -LiteralPath $Baseline).Path
function Get-Snapshots([string]$root) {
    $files = @(Get-ChildItem -LiteralPath $root -File -Filter 'oled-*.png') + @(Get-ChildItem -LiteralPath $root -File -Filter 'notch-*.png')
    $design = Join-Path $root 'design-review'
    if (Test-Path -LiteralPath $design) { $files += @(Get-ChildItem -LiteralPath $design -File -Filter '*.png') }
    $pages = Join-Path $root 'pages-review'
    if (Test-Path -LiteralPath $pages) { $files += @(Get-ChildItem -LiteralPath $pages -File -Filter '*.png') }
    $dict = @{}
    foreach ($f in $files) { $dict[[IO.Path]::GetRelativePath($root,$f.FullName).Replace('\','/')] = $f.FullName }
    return $dict
}
function Get-Image([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 24 -or $bytes[0] -ne 137 -or $bytes[1] -ne 80 -or $bytes[2] -ne 78 -or $bytes[3] -ne 71) { throw 'Expected a PNG' }
    $w = ([long]$bytes[16] * 16777216 + [long]$bytes[17] * 65536 + [long]$bytes[18] * 256 + $bytes[19])
    $h = ([long]$bytes[20] * 16777216 + [long]$bytes[21] * 65536 + [long]$bytes[22] * 256 + $bytes[23])
    [pscustomobject]@{ Width=$w; Height=$h; Hash=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash; Uri='data:image/png;base64,'+[Convert]::ToBase64String($bytes) }
}
function Encode-Html([string]$value) { [Net.WebUtility]::HtmlEncode($value) }
$c = Get-Snapshots $Candidate; $b = Get-Snapshots $Baseline
if ($c.Count -eq 0) { throw 'No synthetic WPF candidate renders: run --oled-ui and --design-ui first.' }
$keys = @(@($c.Keys) + @($b.Keys) | Sort-Object -Unique)
$rows = foreach ($key in $keys) {
    $reference = if ($b.ContainsKey($key)) { Get-Image $b[$key] } else { $null }
    $candidateImage = if ($c.ContainsKey($key)) { Get-Image $c[$key] } else { $null }
    $status = if (!$candidateImage) { 'Missing candidate' } elseif (!$reference) { 'Awaiting approved baseline' } elseif ($reference.Width -ne $candidateImage.Width -or $reference.Height -ne $candidateImage.Height) { 'Different dimensions — review required' } elseif ($reference.Hash -eq $candidateImage.Hash) { 'Identical file' } else { 'Changed — review required' }
    $before = if ($reference) { '<p>'+ $reference.Width +' × '+ $reference.Height +'</p><img alt="Approved reference" src="'+$reference.Uri+'">' } else { '<p>No approved baseline.</p>' }
    $after = if ($candidateImage) { '<p>'+ $candidateImage.Width +' × '+ $candidateImage.Height +'</p><img alt="Candidate" src="'+$candidateImage.Uri+'">' } else { '<p>Candidate missing.</p>' }
    '<section><h2>'+ (Encode-Html $key) +'</h2><p class="status">'+ (Encode-Html $status) +'</p><div class="pair"><div><h3>Approved baseline</h3>'+$before+'</div><div><h3>Candidate WPF render</h3>'+$after+'</div></div></section>'
}
$header = '<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>WinNotch visual review</title><style>body{background:#121417;color:#f5f5f5;font:14px system-ui;margin:28px auto;max-width:1600px;padding:0 20px}h1{font-size:26px}h2{font-size:17px}h3{font-size:13px;color:#b9ea69;margin-bottom:4px}p{color:#aaa}.pair{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:16px}.pair>div{background:#191c20;padding:12px;border:1px solid #2c3036;border-radius:8px}img{max-width:100%;height:auto;display:block;margin:auto}section{border-bottom:1px solid #303339;padding:12px 0 20px}.status{font-weight:600;color:#b9ea69}@media(max-width:700px){.pair{grid-template-columns:1fr}}</style><h1>WinNotch · Visual review</h1><p>Synthetic WPF fixtures only. A changed image requires human review. CI success is not owner approval. This tool never writes the baseline.</p>'
$fullPath = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Path (Split-Path -Parent $fullPath) -Force | Out-Null
[IO.File]::WriteAllText($fullPath,($header + ($rows -join "`n")),[Text.UTF8Encoding]::new($false))
Write-Output "Visual review: $fullPath ($($c.Count) candidate, $($b.Count) approved baseline files)"