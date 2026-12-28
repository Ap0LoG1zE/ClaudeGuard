$ErrorActionPreference = 'Stop'

$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'bin\ClaudeGuard.exe not found; build first'
}

$asm = [Reflection.Assembly]::LoadFrom($exe)
$type = $asm.GetType('ClaudeGuard.DesktopUpdate', $true)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$isManagedMethod = $type.GetMethod('IsManaged', $flags)
$isUpgradeMethod = $type.GetMethod('IsUpgrade', $flags)
$rewriteMethod = $type.GetMethod('Rewrite', $flags)
if ($null -eq $isManagedMethod) { throw 'ClaudeGuard.DesktopUpdate.IsManaged not found' }
if ($null -eq $isUpgradeMethod) { throw 'ClaudeGuard.DesktopUpdate.IsUpgrade not found' }
if ($null -eq $rewriteMethod) { throw 'ClaudeGuard.DesktopUpdate.Rewrite not found' }

$script:programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
if ([string]::IsNullOrWhiteSpace($script:programFiles)) {
    throw 'ProgramFiles folder is unavailable'
}
$script:winApps = Join-Path $script:programFiles 'WindowsApps'
$script:familyId = 'pzs8sxrjxfjjc'
$otherFamily = 'abcdefghijklm'
$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$programFilesX86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)

$oldVersion = '20.3155.1.0'
$newVersion = '20.3156.1.0'
$oldPath = ''
$newPath = ''
$oldPatch9 = ''
$newPatch10 = ''
$oldMinor9 = ''
$newMinor10 = ''
$oldRevision9 = ''
$newRevision10 = ''
$oldMax = ''
$newMajor = ''
$traversal = ''
$customProgramFiles = ''
$customLocal = ''

function New-PackagePath {
    param(
        [string]$Version,
        [string]$Architecture = 'x64',
        [string]$Family = $script:familyId,
        [string]$Name = 'Claude',
        [string]$AppDir = 'app',
        [string]$Exe = 'Claude.exe',
        [string]$Root = $script:winApps
    )
    $package = $Name + '_' + $Version + '_' + $Architecture + '__' + $Family
    return (Join-Path (Join-Path (Join-Path $Root $package) $AppDir) $Exe)
}

function Invoke-IsManaged($path) {
    $arguments = New-Object object[] 1
    if ($null -eq $path) { $arguments[0] = $null } else { $arguments[0] = [string]$path }
    return [bool]$isManagedMethod.Invoke($null, $arguments)
}

function Invoke-IsUpgrade($oldDesktop, $newDesktop) {
    $arguments = New-Object object[] 2
    if ($null -eq $oldDesktop) { $arguments[0] = $null } else { $arguments[0] = [string]$oldDesktop }
    if ($null -eq $newDesktop) { $arguments[1] = $null } else { $arguments[1] = [string]$newDesktop }
    return [bool]$isUpgradeMethod.Invoke($null, $arguments)
}

function Invoke-Rewrite($settingsJson, $newDesktop) {
    $arguments = New-Object object[] 2
    if ($null -eq $settingsJson) { $arguments[0] = $null } else { $arguments[0] = [string]$settingsJson }
    if ($null -eq $newDesktop) { $arguments[1] = $null } else { $arguments[1] = [string]$newDesktop }
    return $rewriteMethod.Invoke($null, $arguments)
}

$script:passed = 0
$script:failed = 0

function Run([string]$name, [scriptblock]$body) {
    try {
        & $body
        $script:passed++
        Write-Host ('ok   ' + $name)
    } catch {
        $script:failed++
        Write-Host ('FAIL ' + $name + ': ' + $_.Exception.Message)
    }
}

function Test-Managed([string]$name, $path, [bool]$expected) {
    Run ('IsManaged ' + $name) {
        $actual = Invoke-IsManaged $path
        if ($actual -ne $expected) {
            throw ('expected ' + $expected + ', got ' + $actual)
        }
    }
}

function Test-Upgrade([string]$name, $oldDesktop, $newDesktop, [bool]$expected) {
    Run ('IsUpgrade ' + $name) {
        $actual = Invoke-IsUpgrade $oldDesktop $newDesktop
        if ($actual -ne $expected) {
            throw ('expected ' + $expected + ', got ' + $actual)
        }
    }
}

function ConvertTo-SettingsJson($settings) {
    return (ConvertTo-Json -InputObject $settings -Depth 8)
}

function New-Settings([string]$desktop) {
    return [ordered]@{
        desktop = $desktop
        core = Join-Path $script:programFiles 'ClaudeGuard-B\mihomo.exe'
        interface = 'Ethernet 2'
        port = 19981
        expectedExitIP = '8.8.8.8'
        node = [ordered]@{
            type = 'ss'
            server = '1.1.1.1'
            port = 8388
            cipher = 'aes-256-gcm'
            password = 'dummy-password-for-synthetic-tests'
            udp = $true
        }
    }
}

function Test-SameJsonValue($left, $right) {
    if ($null -eq $left) { return ($null -eq $right) }
    if ($null -eq $right) { return $false }
    if ($left -is [System.Management.Automation.PSCustomObject]) {
        if (-not ($right -is [System.Management.Automation.PSCustomObject])) { return $false }
        $leftProps = @($left.PSObject.Properties)
        $rightProps = @($right.PSObject.Properties)
        if ($leftProps.Count -ne $rightProps.Count) { return $false }
        foreach ($property in $leftProps) {
            $other = $right.PSObject.Properties[$property.Name]
            if ($null -eq $other) { return $false }
            if (-not (Test-SameJsonValue $property.Value $other.Value)) { return $false }
        }
        return $true
    }
    if ($left -is [System.Array]) {
        if (-not ($right -is [System.Array])) { return $false }
        if ($left.Length -ne $right.Length) { return $false }
        for ($i = 0; $i -lt $left.Length; $i++) {
            if (-not (Test-SameJsonValue $left[$i] $right[$i])) { return $false }
        }
        return $true
    }
    return [object]::Equals($left, $right)
}

function Assert-RewritePreserves($settingsJson, [string]$newDesktop) {
    $output = Invoke-Rewrite $settingsJson $newDesktop
    if ($null -eq $output) { throw 'Rewrite returned null' }
    if (-not ($output -is [string])) { throw 'Rewrite did not return a string' }
    if ([string]::IsNullOrWhiteSpace($output)) { throw 'Rewrite returned empty settings' }

    $before = $settingsJson | ConvertFrom-Json
    $after = $output | ConvertFrom-Json

    $beforeNames = @($before.PSObject.Properties | ForEach-Object { $_.Name } | Sort-Object)
    $afterNames = @($after.PSObject.Properties | ForEach-Object { $_.Name } | Sort-Object)
    if (($beforeNames -join "`n") -cne ($afterNames -join "`n")) {
        throw 'top-level fields changed'
    }
    if ([string]$after.desktop -cne $newDesktop) {
        throw ('desktop not rewritten to expected path: ' + [string]$after.desktop)
    }
    foreach ($property in $before.PSObject.Properties) {
        if ($property.Name -ceq 'desktop') { continue }
        $other = $after.PSObject.Properties[$property.Name]
        if ($null -eq $other -or -not (Test-SameJsonValue $property.Value $other.Value)) {
            throw ('settings field changed: ' + $property.Name)
        }
    }
}

function Test-RewritePreserve([string]$name, $settingsJson, [string]$newDesktop) {
    Run ('Rewrite accepts ' + $name) {
        Assert-RewritePreserves $settingsJson $newDesktop
    }
}

function Assert-RewriteThrows($settingsJson, $newDesktop) {
    $caught = $null
    try {
        [void](Invoke-Rewrite $settingsJson $newDesktop)
    } catch {
        $caught = $_.Exception
    }
    if ($null -eq $caught) { throw 'expected Rewrite to throw' }

    $current = $caught
    while ($current -is [System.Management.Automation.MethodInvocationException] -and $null -ne $current.InnerException) {
        $current = $current.InnerException
    }
    if ($current -is [System.Reflection.TargetInvocationException] -and $null -ne $current.InnerException) {
        $current = $current.InnerException
    }
    if (-not ($current -is [System.IO.InvalidDataException])) {
        throw ('expected InvalidDataException from Rewrite, got ' + $current.GetType().FullName + ': ' + $current.Message)
    }
}

function Test-RewriteThrows([string]$name, $settingsJson, $newDesktop) {
    Run ('Rewrite rejects ' + $name) {
        Assert-RewriteThrows $settingsJson $newDesktop
    }
}

$oldPath = New-PackagePath -Version $oldVersion
$newPath = New-PackagePath -Version $newVersion
$oldPatch9 = New-PackagePath -Version '20.3155.9.0'
$newPatch10 = New-PackagePath -Version '20.3155.10.0'
$oldMinor9 = New-PackagePath -Version '20.9.0.0'
$newMinor10 = New-PackagePath -Version '20.10.0.0'
$oldRevision9 = New-PackagePath -Version '20.3155.1.9'
$newRevision10 = New-PackagePath -Version '20.3155.1.10'
$oldMax = New-PackagePath -Version '20.9999.9999.9999'
$newMajor = New-PackagePath -Version '21.0.0.0'
$customProgramFiles = Join-Path $script:programFiles 'Claude\Claude.exe'
$customLocal = Join-Path $localAppData 'Programs\Claude\Claude.exe'
$traversal = $script:winApps + '\Claude_' + $oldVersion + '_x64__' + $script:familyId +
    '\app\..\..\..\Claude_' + $newVersion + '_x64__' + $script:familyId + '\app\Claude.exe'

Test-Managed 'official x64 package' $oldPath $true
Test-Managed 'newer package' $newPath $true
Test-Managed 'multi-digit numeric version' $newPatch10 $true
Test-Managed 'case-insensitive path' $oldPath.ToUpperInvariant() $true
Test-Managed 'mixed-case path' ($newPath.Replace('WindowsApps', 'windowsapps').Replace('Claude.exe', 'claude.exe')) $true

Test-Managed 'ProgramFiles non-MSIX install' $customProgramFiles $false
Test-Managed 'LocalAppData install' $customLocal $false
Test-Managed 'LocalAppData WindowsApps' (New-PackagePath -Version $newVersion -Root (Join-Path $localAppData 'WindowsApps')) $false
Test-Managed 'WindowsApps prefix trap' (New-PackagePath -Version $newVersion -Root ($script:programFiles + '\WindowsAppsOther')) $false
Test-Managed 'nested WindowsApps root' (New-PackagePath -Version $newVersion -Root (Join-Path $script:programFiles 'Vendor\WindowsApps')) $false
Test-Managed 'UNC location' (New-PackagePath -Version $newVersion -Root '\\server\share') $false
if (-not [string]::IsNullOrWhiteSpace($programFilesX86) -and
    -not [string]::Equals($programFilesX86, $script:programFiles, [StringComparison]::OrdinalIgnoreCase)) {
    Test-Managed 'ProgramFilesX86 WindowsApps' (New-PackagePath -Version $newVersion -Root (Join-Path $programFilesX86 'WindowsApps')) $false
}

Test-Managed 'other family' (New-PackagePath -Version $newVersion -Family $otherFamily) $false
Test-Managed 'arm64 package' (New-PackagePath -Version $newVersion -Architecture 'arm64') $false
Test-Managed 'x86 package' (New-PackagePath -Version $newVersion -Architecture 'x86') $false
Test-Managed 'wrong package name' (New-PackagePath -Version $newVersion -Name 'ClaudeBeta') $false
Test-Managed 'extra family suffix' (New-PackagePath -Version $newVersion -Family ($script:familyId + 'x')) $false
Test-Managed 'missing double underscore' ($script:winApps + '\Claude_' + $newVersion + '_x64_' + $script:familyId + '\app\Claude.exe') $false
Test-Managed 'three-part version' (New-PackagePath -Version '20.3156.1') $false
Test-Managed 'five-part version' (New-PackagePath -Version '20.3156.1.0.0') $false
Test-Managed 'nonnumeric version' (New-PackagePath -Version '20.3156.x.0') $false
Test-Managed 'prefixed version' (New-PackagePath -Version 'v20.3156.1.0') $false

Test-Managed 'wrong executable name' (New-PackagePath -Version $newVersion -Exe 'Other.exe') $false
Test-Managed 'wrong executable suffix' (New-PackagePath -Version $newVersion -Exe 'Claude.exe.bak') $false
Test-Managed 'wrong extension' (New-PackagePath -Version $newVersion -Exe 'Claude.dll') $false
Test-Managed 'wrong app directory' (New-PackagePath -Version $newVersion -AppDir 'bin') $false
Test-Managed 'nested executable directory' (New-PackagePath -Version $newVersion -AppDir 'app\resources') $false
Test-Managed 'missing app directory' (Join-Path (Join-Path $script:winApps ('Claude_' + $newVersion + '_x64__' + $script:familyId)) 'Claude.exe') $false

Test-Managed 'traversal escape' $traversal $false
Test-Managed 'null path' $null $false
Test-Managed 'empty path' '' $false
Test-Managed 'whitespace path' '   ' $false
Test-Managed 'relative path' ('WindowsApps\Claude_' + $newVersion + '_x64__' + $script:familyId + '\app\Claude.exe') $false
Test-Managed 'trailing space' ($newPath + ' ') $false
Test-Managed 'trailing newline' ($newPath + "`n") $false
Test-Managed 'quoted path' ('"' + $newPath + '"') $false
Test-Managed 'trailing separator' ($newPath + '\') $false
Test-Managed 'directory only' $script:winApps $false

Test-Upgrade 'newer patch' $oldPath $newPath $true
Test-Upgrade 'numeric patch 9 to 10' $oldPatch9 $newPatch10 $true
Test-Upgrade 'numeric minor 9 to 10' $oldMinor9 $newMinor10 $true
Test-Upgrade 'numeric revision 9 to 10' $oldRevision9 $newRevision10 $true
Test-Upgrade 'major bump' $oldMax $newMajor $true
Test-Upgrade 'case-insensitive paths' $oldPath.ToUpperInvariant() $newPath.ToUpperInvariant() $true
Test-Upgrade 'mixed-case new path' $oldPath ($newPath.ToUpperInvariant()) $true

Test-Upgrade 'equal path' $oldPath $oldPath $false
Test-Upgrade 'equal path different case' $oldPath ($oldPath.ToUpperInvariant()) $false
Test-Upgrade 'downgrade patch' $newPath $oldPath $false
Test-Upgrade 'downgrade numeric patch 10 to 9' $newPatch10 $oldPatch9 $false
Test-Upgrade 'downgrade numeric revision 10 to 9' $newRevision10 $oldRevision9 $false
Test-Upgrade 'downgrade major' $newMajor $oldMax $false
Test-Upgrade 'old custom location' $customProgramFiles $newPath $false
Test-Upgrade 'new custom location' $oldPath $customLocal $false
Test-Upgrade 'old other family' (New-PackagePath -Version $oldVersion -Family $otherFamily) $newPath $false
Test-Upgrade 'new other family' $oldPath (New-PackagePath -Version $newVersion -Family $otherFamily) $false
Test-Upgrade 'old wrong filename' (New-PackagePath -Version $oldVersion -Exe 'Other.exe') $newPath $false
Test-Upgrade 'new wrong filename' $oldPath (New-PackagePath -Version $newVersion -Exe 'Other.exe') $false
Test-Upgrade 'new arm64 package' $oldPath (New-PackagePath -Version $newVersion -Architecture 'arm64') $false
Test-Upgrade 'old traversal' $traversal $newPath $false
Test-Upgrade 'new traversal' $oldPath $traversal $false
Test-Upgrade 'old null' $null $newPath $false
Test-Upgrade 'new null' $oldPath $null $false
Test-Upgrade 'both null' $null $null $false
Test-Upgrade 'old empty' '' $newPath $false
Test-Upgrade 'new empty' $oldPath '' $false
Test-Upgrade 'old whitespace' '   ' $newPath $false
Test-Upgrade 'new whitespace' $oldPath '   ' $false

$baseJson = ConvertTo-SettingsJson (New-Settings $oldPath)
$numericJson = ConvertTo-SettingsJson (New-Settings $oldPatch9)

Test-RewritePreserve 'upgrade and preserve settings' $baseJson $newPath
Test-RewritePreserve 'numeric upgrade and preserve settings' $numericJson $newPatch10

Run 'Rewrite accepts desktop field not first and preserves settings' {
    $settings = [ordered]@{
        core = Join-Path $script:programFiles 'ClaudeGuard-B\mihomo.exe'
        interface = 'Ethernet 2'
        port = 19981
        expectedExitIP = '8.8.8.8'
        node = [ordered]@{
            type = 'ss'
            server = '1.1.1.1'
            port = 8388
            cipher = 'aes-256-gcm'
            password = 'dummy-password-for-synthetic-tests'
            udp = $true
        }
        desktop = $oldPath
    }
    Assert-RewritePreserves (ConvertTo-SettingsJson $settings) $newPath
}

Test-RewriteThrows 'equal version' $baseJson $oldPath
Test-RewriteThrows 'downgrade' (ConvertTo-SettingsJson (New-Settings $newPatch10)) $oldPatch9
Test-RewriteThrows 'unmanaged old desktop' (ConvertTo-SettingsJson (New-Settings $customProgramFiles)) $newPath
Test-RewriteThrows 'other family old desktop' (ConvertTo-SettingsJson (New-Settings (New-PackagePath -Version $oldVersion -Family $otherFamily))) $newPath
Test-RewriteThrows 'custom new location' $baseJson $customLocal
Test-RewriteThrows 'other family new path' $baseJson (New-PackagePath -Version $newVersion -Family $otherFamily)
Test-RewriteThrows 'wrong filename new path' $baseJson (New-PackagePath -Version $newVersion -Exe 'Other.exe')
Test-RewriteThrows 'arm64 new path' $baseJson (New-PackagePath -Version $newVersion -Architecture 'arm64')
Test-RewriteThrows 'traversal new path' $baseJson $traversal
Test-RewriteThrows 'null new path' $baseJson $null
Test-RewriteThrows 'empty new path' $baseJson ''
Test-RewriteThrows 'whitespace new path' $baseJson '   '

Test-RewriteThrows 'null settings' $null $newPath
Test-RewriteThrows 'empty settings' '' $newPath
Test-RewriteThrows 'whitespace settings' '   ' $newPath
Test-RewriteThrows 'malformed JSON' '{"desktop":' $newPath
Test-RewriteThrows 'top-level array' '[]' $newPath

$settings = New-Settings $oldPath
[void]$settings.Remove('desktop')
Test-RewriteThrows 'missing desktop field' (ConvertTo-SettingsJson $settings) $newPath

$settings = New-Settings $oldPath
[void]$settings.Remove('core')
Test-RewriteThrows 'missing core field' (ConvertTo-SettingsJson $settings) $newPath

$settings = New-Settings $oldPath
$settings['unexpected'] = 'synthetic'
Test-RewriteThrows 'unknown top-level field' (ConvertTo-SettingsJson $settings) $newPath

$settings = New-Settings $oldPath
$settings['port'] = 1023
Test-RewriteThrows 'invalid top-level port' (ConvertTo-SettingsJson $settings) $newPath

$settings = New-Settings $oldPath
$settings['node']['udp'] = $false
Test-RewriteThrows 'invalid node configuration' (ConvertTo-SettingsJson $settings) $newPath

$settings = New-Settings $oldPath
$settings['desktop'] = 'Claude.exe'
Test-RewriteThrows 'invalid desktop path' (ConvertTo-SettingsJson $settings) $newPath

Run 'Rewrite rejects duplicate top-level key' {
    $validJson = ConvertTo-SettingsJson (New-Settings $oldPath)
    $duplicateJson = $validJson -replace '"port":\s*19981', '"port":19981,"port":19982'
    if ($duplicateJson -eq $validJson) { throw 'duplicate fixture was not applied' }
    Assert-RewriteThrows $duplicateJson $newPath
}

Write-Host ('DesktopUpdate tests passed=' + $script:passed + ' failed=' + $script:failed)
if ($script:failed -gt 0) { exit 1 }
exit 0
