[CmdletBinding()]
param([string]$Root = (Split-Path -Parent $PSScriptRoot),
      [string]$MsiPath)
$ErrorActionPreference = 'Stop'
$count = 0
function Check([bool]$ok,[string]$label) { if (!$ok) { throw $label }; $script:count++ }
$dir = Join-Path ([IO.Path]::GetTempPath()) ('wn-terms-test-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
try {
    $generator = Join-Path $Root 'scripts/Get-MicrosoftRedistributableTerms.ps1'
    $noticePath = Join-Path $Root 'src/NOTICE.txt'
    $rtfPath = Join-Path $dir 'terms.rtf'
    $terms = & $generator -NoticePath $noticePath -RtfPath $rtfPath
    $version = 'WN-MS-REDIST-2027-01-01-v1'
    Check ($terms.Version -ceq $version) 'Unexpected agreement version'
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($terms.Text)))
    Check ($hash -ceq '187A11A15A0E1270E0128F429153EC91AAB087CE7C78E82104527F3B48281DAF') 'Agreement text changed: review terms and bump acceptance version'
    $expectedRtf = '{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs20 '+$terms.Text.Replace('\','\\').Replace('{','\{').Replace('}','\}').Replace("`n","\par`n")+'\par}'
    Check (([IO.File]::ReadAllText($rtfPath) -ceq $expectedRtf)) 'RTF not exact canonical text'
    foreach ($url in 'https://dotnet.microsoft.com/en-us/dotnet_library_license.htm',
        'https://learn.microsoft.com/en-us/legal/windows-sdk/license',
        'https://aka.ms/WinSDKLicenseURL','https://learn.microsoft.com/en-us/legal/windows-sdk/redist') {
        Check ($terms.Text.Contains($url)) "missing official link $url"
    }
    $notice = [IO.File]::ReadAllText($noticePath)
    foreach ($bad in @(
        $notice.Replace('--- BEGIN MICROSOFT REDISTRIBUTABLE AGREEMENT ---','missing'),
        $notice.Replace('--- END MICROSOFT REDISTRIBUTABLE AGREEMENT ---','missing'),
        $notice.Replace($version,'invalid'),
        $notice.Replace($version,($version+[char]0xE9)),
        ($notice+"`n--- BEGIN MICROSOFT REDISTRIBUTABLE AGREEMENT ---"))) {
        $badPath = Join-Path $dir 'invalid.txt'
        [IO.File]::WriteAllText($badPath,$bad)
        $rejected = $false
        try { & $generator -NoticePath $badPath -RtfPath (Join-Path $dir 'invalid.rtf') | Out-Null } catch { $rejected = $true }
        Check $rejected 'Malformed notice was accepted'
    }
    [xml]$wix = Get-Content -Raw (Join-Path $Root 'installer/WinNotch.wxs')
    $ns = [Xml.XmlNamespaceManager]::new($wix.NameTable)
    $ns.AddNamespace('w','http://wixtoolset.org/schemas/v4/wxs')
    $ns.AddNamespace('ui','http://wixtoolset.org/schemas/v4/wxs/ui')
    $condition = 'Installed OR UILevel = 5 OR WINNOTCH_MS_TERMS_ACCEPTED = "$(var.MicrosoftTermsVersion)"'
    Check ($wix.SelectSingleNode('//w:Package/w:Launch[contains(@Condition,"WINNOTCH_MS_TERMS_ACCEPTED")]',$ns).Condition -ceq $condition) 'Installer launch gate changed'
    $prop = $wix.SelectSingleNode('//w:Property[@Id="WINNOTCH_MS_TERMS_ACCEPTED"]',$ns)
    Check ($prop.Secure -ceq 'yes' -and !$prop.HasAttribute('Value')) 'Acceptance must not default to true'
    Check ($wix.SelectSingleNode('//ui:WixUI',$ns).Id -ceq 'WixUI_Minimal') 'Mandatory license UI missing'
    $names=@($wix.SelectNodes('//w:File',$ns) | ForEach-Object { Split-Path $_.Source -Leaf })
    $expected=@('WinNotch.exe','NOTICE.txt','DOTNET-LICENSE.txt','DOTNET-NOTICES.txt','ZXING-LICENSE.txt','TINYASR-LICENSE.txt','MONTSERRAT-OFL.txt')
    Check ($names.Count -eq 7 -and !(Compare-Object $names $expected -CaseSensitive)) 'MSI payload names changed'
    $build = Get-Content -Raw (Join-Path $Root 'build.ps1')
    Check ($build.Contains('E92C4DDAC5D17F5360291AB856C676E19FD92AF14DAFFB5D5D4B8E1E9C716B47')) 'WiX package digest missing'
    Check ($build.Contains('WixUILicenseRtf=$($terms.RtfPath)') -and $build.Contains('MicrosoftTermsVersion=$($terms.Version)')) 'Terms version and RTF must come from notice'
    $updater=Get-Content -Raw (Join-Path $Root 'src/Integration/Updates.cs')
    Check ($updater.Contains('ArgumentList = { "/i", physicalPayload, "/qf", "/norestart", "/L*v", log }') -and !$updater.Contains('WINNOTCH_MS_TERMS_ACCEPTED')) 'Updater must show installer without making acceptance assertion'
    $portable=[regex]::Match($updater,'static readonly string\[\] PortableFiles\s*=\s*\[([^\]]+)\]',[Text.RegularExpressions.RegexOptions]::Singleline)
    $portableNames=@([regex]::Matches($portable.Groups[1].Value,'"([^"]+)"')|ForEach-Object{$_.Groups[1].Value})
    Check ($portableNames.Count -eq 7 -and !(Compare-Object $portableNames $expected -CaseSensitive)) 'Portable contract changed'
    if ($MsiPath) {
        # Read MSI database only, never invoke msiexec or an install sequence.
        $installer=New-Object -ComObject WindowsInstaller.Installer
        $db=$installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@((Resolve-Path -LiteralPath $MsiPath).Path,0))
        function Query([string]$sql,[int]$cols) {
            $view=$db.GetType().InvokeMember('OpenView','InvokeMethod',$null,$db,@($sql))
            try {
                $view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,$null)|Out-Null
                while($record=$view.GetType().InvokeMember('Fetch','InvokeMethod',$null,$view,$null)) {
                    ,@(foreach($j in 1..$cols){$record.GetType().InvokeMember('StringData','GetProperty',$null,$record,@($j))})
                }
            } finally { $view.GetType().InvokeMember('Close','InvokeMethod',$null,$view,$null)|Out-Null }
        }
        $rows=@(Query 'SELECT `Condition` FROM `LaunchCondition`' 1)
        Check (@($rows|Where-Object{$_[0] -ceq $condition.Replace('$(var.MicrosoftTermsVersion)',$version)}).Count -eq 1) 'Compiled launch table missing'
        $rows=@(Query 'SELECT `Control`, `Property`, `Text` FROM `Control` WHERE `Dialog_` = ''WelcomeEulaDlg''' 3)
        $license=@($rows|Where-Object{$_[0] -ceq 'LicenseText'})
        Check ($license.Count -eq 1 -and ($license[0][2] -replace "`r`n","`n") -ceq $expectedRtf) 'Compiled RTF differs'
        Check (@($rows|Where-Object{$_[0] -ceq 'LicenseAcceptedCheckBox' -and $_[1] -ceq 'LicenseAccepted'}).Count -eq 1) 'Acceptance checkbox missing'
        $rows=@(Query 'SELECT `Control_`, `Action`, `Condition` FROM `ControlCondition` WHERE `Dialog_` = ''WelcomeEulaDlg''' 3)
        foreach($button in 'Install','InstallNoShield') {
            Check (@($rows | Where-Object{$_[0] -ceq $button -and $_[1] -ceq 'Enable' -and $_[2] -ceq 'LicenseAccepted = "1"'}).Count -eq 1) "Enable gate $button"
            Check (@($rows | Where-Object{$_[0] -ceq $button -and $_[1] -ceq 'Disable' -and $_[2] -ceq 'LicenseAccepted <> "1"'}).Count -eq 1) "Disable gate $button"
        }
    }
    "Microsoft redistributable terms checks PASS: $count"
} finally {
    # Delete only the two named ephemeral files and empty unique test folder.
    foreach($name in 'terms.rtf','invalid.txt','invalid.rtf') {
        $file = Join-Path $dir $name
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    Remove-Item -LiteralPath $dir
}
