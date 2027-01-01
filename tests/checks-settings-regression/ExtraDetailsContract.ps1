#requires -Version 7.0
<#
Fast source contract for Settings > Collapsed > Extra details.
Complements the actual WPF layout/DPI/render checks in SectionShellCheck.cs;
does not replace them or claim native keyboard traversal coverage.
Run: pwsh -NoProfile -File checks-settings-regression/ExtraDetailsContract.ps1 -SelfTest
#>
[CmdletBinding()]
param([string]$Repository = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)), [string]$Commit, [switch]$SelfTest)
$ErrorActionPreference = 'Stop'
$Repository = (Resolve-Path -LiteralPath $Repository).Path
$gitArgs = @('-c', ('safe.directory=' + $Repository.Replace('\','/')), '-C', $Repository)
$env:GIT_OPTIONAL_LOCKS = '0'
function Read-Source([string]$Path, [string]$Revision) {
    if ([string]::IsNullOrWhiteSpace($Revision)) {
        return Get-Content -LiteralPath (Join-Path $Repository $Path) -Encoding UTF8 -Raw
    }
    # Git blobs are UTF-8; decode explicitly instead of depending on the active
    # Windows console code page (which corrupts Russian text in old commits).
    $psi = [System.Diagnostics.ProcessStartInfo]::new((Get-Command git).Source)
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    foreach ($arg in $gitArgs + @('show', ('{0}:{1}' -f $Revision, $Path))) { $psi.ArgumentList.Add($arg) }
    $process = [System.Diagnostics.Process]::Start($psi)
    try {
        $text = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Git source lookup failed: $Revision $Path" }
        return $text
    } finally { $process.Dispose() }
}
function Read-Inputs([string]$Revision) {
    return @{
        Section = Read-Source 'src/Settings/Options.Section.cs' $Revision
        General = Read-Source 'src/Settings/Options.xaml.cs' $Revision
        Parallel = Read-Source 'src/Settings/Options.Parallel.cs' $Revision
    }
}
function Block-After([string]$Source, [string]$Pattern) {
    $m = [regex]::Match($Source, $Pattern)
    if (-not $m.Success) { return '' }
    $begin = $Source.IndexOf('{', $m.Index + $m.Length)
    if ($begin -lt 0) { return '' }
    $depth = 1
    for ($i = $begin + 1; $i -lt $Source.Length; ++$i) {
        if ($Source[$i] -eq '{') { ++$depth }
        elseif ($Source[$i] -eq '}') {
            --$depth
            if ($depth -eq 0) { return $Source.Substring($begin + 1, $i - $begin - 1) }
        }
    }
    return ''
}
function Test-Contract([hashtable]$InputText) {
    $errors = [System.Collections.Generic.List[string]]::new()
    # Parse argument tokens, not whole lines. The row order is the approved UI order.
    $expected = @(
        @('detailMedia', 'Название трека', 'Track title', 'CollapsedMediaTitle'),
        @('detailReset', 'Время сброса Codex', 'Codex reset time', 'CollapsedQuotaReset'),
        @('detailWeather', 'Температура', 'Temperature', 'CollapsedWeatherTemperature'),
        @('detailBattery', 'Процент заряда', 'Battery percent', 'CollapsedBatteryPercent')
    )
    $pattern = 'AddDetail\s*\(\s*(?<control>\w+)\s*,\s*Ui\s*\.\s*Pick\s*\(\s*"(?<ru>[^"\r\n]*)"\s*,\s*"(?<en>[^"\r\n]*)"\s*\)\s*,\s*previous\s*\.\s*(?<property>\w+)\s*\)'
    $calls = [regex]::Matches($InputText.Section, $pattern)
    if ($calls.Count -ne $expected.Count) { $errors.Add('DETAIL_ROWS: exactly four bilingual preference-backed rows required') }
    for ($i = 0; $i -lt [Math]::Min($calls.Count, $expected.Count); ++$i) {
        $m = $calls[$i]
        $actual = @($m.Groups['control'].Value, $m.Groups['ru'].Value, $m.Groups['en'].Value, $m.Groups['property'].Value)
        for ($j = 0; $j -lt $actual.Count; ++$j) {
            if ($actual[$j] -cne $expected[$i][$j]) {
                $errors.Add("DETAIL_LABEL_OR_READ_MAPPING: $($expected[$i][0]) row $i has wrong control, language or preference")
                break
            }
        }
    }
    # Crossed or duplicate controls would silently save another switch's state.
    foreach ($row in $expected) {
        $prop = [regex]::Escape($row[3])
        $assignments = [regex]::Matches($InputText.General, "\b$prop\s*=\s*(?<value>\w+)\s*\.\s*IsChecked\s*==\s*true\b")
        if ($assignments.Count -ne 1 -or $assignments[0].Groups['value'].Value -cne $row[0]) {
            $errors.Add("DETAIL_WRITE_MAPPING: $($row[3]) must read only $($row[0]).IsChecked")
        }
    }
    $add = Block-After $InputText.Section 'void\s+AddDetail\s*\([^)]*\)'
    if ($add -notmatch 'choice\s*\.\s*Content\s*=\s*label\b' -or
        $add -notmatch 'choice\s*\.\s*IsChecked\s*=\s*value\b' -or
        $add -notmatch 'DetailChoices\s*\.\s*Children\s*\.\s*Add\s*\(\s*choice\s*\)') {
        $errors.Add('DETAIL_ROW_BINDING: actual choice must receive the label, previous value and parent')
    }
    $refresh = Block-After $InputText.Section 'void\s+RefreshCodexChoices\s*\([^)]*\)'
    if ($refresh -notmatch 'detailReset\s*\.\s*IsEnabled\s*=\s*installed\s*==\s*true\b' -or
        $refresh -match 'detailReset\s*\.\s*IsChecked\s*=(?!=)') {
        $errors.Add('DETAIL_PROVIDER_STATE: disabled Codex reset must retain its saved checked value')
    }
    $init = [regex]::Match($InputText.General, 'InitializeSectionOptions\s*\(\s*\)\s*;')
    $build = [regex]::Match($InputText.General, 'BuildParallelSettings\s*\(\s*\)\s*;')
    if (-not $init.Success -or -not $build.Success -or $init.Index -ge $build.Index) {
        $errors.Add('DETAIL_INIT_ORDER: rows must exist before canonical styling')
    }
    $loop = Block-After $InputText.Parallel 'foreach\s*\(\s*CheckBox\s+detail\s+in\s+DetailChoices\s*\.\s*Children\s*\)'
    # Original f777ad0^ assigned nullable parallelToggle before Toggle() populated it.
    if ($loop -notmatch 'detail\s*\.\s*Style\s*=\s*(?:parallelToggle\s*\?\?=\s*)?ToggleStyle\s*\(') {
        $errors.Add('DETAILS_STYLE_LAZY_INIT: each row must initialize or directly obtain its branded style, not use a nullable cache')
    }
    if ($loop -notmatch 'detail\s*\.\s*SetBinding\s*\(\s*WidthProperty\s*,[\s\S]*?nameof\s*\(\s*ActualWidth\s*\)[\s\S]*?Source\s*=\s*DetailChoices\b') {
        $errors.Add('DETAILS_WIDTH_BINDING: branded row must follow its actual detail lane')
    }
    # Parse embedded WPF template XML and inspect structure and semantics.
    $xaml = [regex]::Match($InputText.Parallel, 'static\s+Style\s+ToggleStyle\s*\(\s*\)\s*\{[\s\S]*?XamlReader\s*\.\s*Parse\s*\(\s*"""(?<xml>[\s\S]*?)"""')
    if (-not $xaml.Success) { $errors.Add('DETAIL_TEMPLATE: missing branded XAML template') }
    else {
        try {
            [xml]$doc = $xaml.Groups['xml'].Value.Trim()
            $template = $doc.SelectSingleNode("//*[local-name()='ControlTemplate']")
            $label = $template.SelectSingleNode(".//*[local-name()='TextBlock']")
            $track = $template.SelectSingleNode(".//*[local-name()='Border'][@*[local-name()='Name']='Track']")
            $thumb = $template.SelectSingleNode(".//*[local-name()='Ellipse'][@*[local-name()='Name']='Thumb']")
            if ($template.GetAttribute('TargetType') -ne 'CheckBox' -or -not $track -or -not $thumb -or
                -not $label -or ($label.GetAttribute('Text') -replace '\s','') -ne '{TemplateBindingContent}' -or
                ($label.GetAttribute('Foreground') -replace '\s','') -ne '{TemplateBindingForeground}' -or
                $label.GetAttribute('TextWrapping') -ne 'Wrap') {
                $errors.Add('DETAIL_TEMPLATE: actual label binding/wrapping and branded track/thumb required')
            }
            $style = $doc.DocumentElement
            $focus = $style.SelectSingleNode("./*[local-name()='Setter'][@Property='FocusVisualStyle']")
            $keyboardOff = $style.SelectSingleNode("./*[local-name()='Setter'][(@Property='Focusable' or @Property='IsTabStop') and @Value='False']")
            $checked = $template.SelectSingleNode(".//*[local-name()='Trigger'][@Property='IsChecked' and @Value='True']")
            $disabled = $template.SelectSingleNode(".//*[local-name()='Trigger'][@Property='IsEnabled' and @Value='False']")
            if (-not $focus -or $focus.GetAttribute('Value') -notmatch 'SectionNavFocus' -or $keyboardOff -or -not $checked -or -not $disabled) {
                $errors.Add('DETAIL_TEMPLATE_STATES: focus affordance, checked and disabled state contract required')
            }
        } catch { $errors.Add('DETAIL_TEMPLATE: embedded XAML could not be parsed/inspected') }
    }
    return $errors.ToArray()
}
$inputs = Read-Inputs $Commit
$violations = @(Test-Contract $inputs)
if ($violations.Count) { throw ('Extra details contract failed:' + [char]10 + ($violations -join [char]10)) }
Write-Output 'PASS canonical extra-details contract: bilingual identity, independent save mapping, provider retention, branded row and template state wiring.'
if ($SelfTest) {
    $old = Read-Inputs 'f777ad0^'
    $oldFailures = @(Test-Contract $old)
    if (-not ($oldFailures -match '^DETAILS_STYLE_LAZY_INIT:')) { throw 'Negative control failed: original pre-fix code did not trigger style guard' }
    Write-Output 'PASS negative control: actual f777ad0^ pre-fix nullable style bug rejected.'
    $blank = $inputs.Clone(); $blank.Section = $blank.Section.Replace('Название трека', '')
    if (-not ((@(Test-Contract $blank)) -match '^DETAIL_LABEL_OR_READ_MAPPING:')) { throw 'Negative control failed: blank localized label accepted' }
    $wrong = $inputs.Clone(); $wrong.General = [regex]::Replace($wrong.General, 'CollapsedWeatherTemperature\s*=\s*detailWeather\s*\.\s*IsChecked\s*==\s*true', 'CollapsedWeatherTemperature=detailBattery.IsChecked==true')
    if (-not ((@(Test-Contract $wrong)) -match '^DETAIL_WRITE_MAPPING:')) { throw 'Negative control failed: crossed save mapping accepted' }
    Write-Output 'PASS negative controls: blank RU label and crossed weather/battery preference rejected.'
}

