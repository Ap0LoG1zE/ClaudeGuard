$ErrorActionPreference = 'Stop'

$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'bin\ClaudeGuard.exe not found; build first'
}

$asm = [Reflection.Assembly]::LoadFrom($exe)
$type = $asm.GetType('ClaudeGuard.CodexPackage', $true)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$resolveMethod = $type.GetMethod('Resolve', $flags)
if ($null -eq $resolveMethod) { throw 'ClaudeGuard.CodexPackage.Resolve not found' }

$script:programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
if ([string]::IsNullOrWhiteSpace($script:programFiles)) {
    throw 'ProgramFiles folder is unavailable'
}
$script:winApps = Join-Path $script:programFiles 'WindowsApps'
$script:familyId = '2p2nqsd0c76g0'
$otherFamily = '2p2nqsd0c76g1'
$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$programFilesX86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)

function New-CodexPackage {
    param(
        [string]$Version = '26.1218.6710.0',
        [string]$Architecture = 'x64',
        [string]$Family = $script:familyId,
        [string]$Name = 'OpenAI.Codex',
        [string]$Root = $script:winApps
    )
    $package = $Name + '_' + $Version + '_' + $Architecture + '__' + $Family
    if ([string]::IsNullOrEmpty($Root)) { return $package }
    return (Join-Path $Root $package)
}

function Invoke-Resolve($installLocation, $entry) {
    $arguments = New-Object object[] 2
    if ($null -eq $installLocation) { $arguments[0] = $null } else { $arguments[0] = [string]$installLocation }
    if ($null -eq $entry) { $arguments[1] = $null } else { $arguments[1] = [string]$entry }
    $result = $resolveMethod.Invoke($null, $arguments)
    if ($null -eq $result) { return $null }
    return ,$result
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

function Assert-Resolve([string]$name, [string]$installLocation, [string]$entry, [string]$expectedInstall, [string]$expectedEntry, [bool]$caseSensitive = $true) {
    Run ('Resolve ' + $name) {
        $result = Invoke-Resolve $installLocation $entry
        if ($null -eq $result) { throw 'Resolve returned null' }
        $items = @($result)
        if ($items.Count -ne 2) { throw ('expected 2 paths, got ' + $items.Count) }
        foreach ($item in $items) {
            if (-not ($item -is [string])) { throw ('returned path is not a string: ' + $item.GetType().FullName) }
            if ([string]::IsNullOrWhiteSpace($item)) { throw 'returned empty path' }
        }
        $expectedGui = Join-Path $expectedInstall $expectedEntry
        $expectedResource = Join-Path $expectedInstall 'app\resources\codex.exe'
        if ($caseSensitive) {
            if ([string]$items[0] -cne $expectedGui) { throw ('GUI path mismatch: ' + [string]$items[0]) }
            if ([string]$items[1] -cne $expectedResource) { throw ('resource path mismatch: ' + [string]$items[1]) }
        } else {
            if ([string]$items[0] -ine $expectedGui) { throw ('GUI path mismatch: ' + [string]$items[0]) }
            if ([string]$items[1] -ine $expectedResource) { throw ('resource path mismatch: ' + [string]$items[1]) }
        }
    }
}

function Assert-ResolveThrows([string]$name, $installLocation, $entry) {
    Run ('Resolve rejects ' + $name) {
        $caught = $null
        try {
            [void](Invoke-Resolve $installLocation $entry)
        } catch {
            $caught = $_.Exception
        }
        if ($null -eq $caught) { throw 'expected Resolve to throw' }

        $current = $caught
        while ($current -is [System.Management.Automation.MethodInvocationException] -and $null -ne $current.InnerException) {
            $current = $current.InnerException
        }
        if ($current -is [System.Reflection.TargetInvocationException] -and $null -ne $current.InnerException) {
            $current = $current.InnerException
        }
        if (-not ($current -is [System.IO.InvalidDataException])) {
            throw ('expected InvalidDataException from Resolve, got ' + $current.GetType().FullName + ': ' + $current.Message)
        }
    }
}

$baseInstall = New-CodexPackage
$otherRevisionInstall = New-CodexPackage -Version '26.1218.6710.10'
$shortVersionInstall = New-CodexPackage -Version '1.2.3.4'
$syntheticVersionInstall = New-CodexPackage -Version '99.8877.1234.5'

Assert-Resolve 'ChatGPT entry with forward slash' $baseInstall 'app/ChatGPT.exe' $baseInstall 'app\ChatGPT.exe' $true
Assert-Resolve 'Codex entry with forward slash' $baseInstall 'app/Codex.exe' $baseInstall 'app\Codex.exe' $true
Assert-Resolve 'ChatGPT entry with backslash' $baseInstall 'app\ChatGPT.exe' $baseInstall 'app\ChatGPT.exe' $true
Assert-Resolve 'Codex entry with backslash' $baseInstall 'app\Codex.exe' $baseInstall 'app\Codex.exe' $true
Assert-Resolve 'mixed-case installation and ChatGPT entry' $baseInstall.ToUpperInvariant() 'APP/CHATGPT.EXE' $baseInstall 'app\ChatGPT.exe' $false
Assert-Resolve 'lowercase installation and Codex entry' $baseInstall.ToLowerInvariant() 'app\codex.exe' $baseInstall 'app\Codex.exe' $false
$mixedInstall = $baseInstall.Replace('WindowsApps', 'windowsapps').Replace('OpenAI.Codex', 'openAI.codex').Replace('_x64__', '_X64__')
Assert-Resolve 'mixed-case installation and mixed-case entry' $mixedInstall 'App/ChatGpt.Exe' $baseInstall 'app\ChatGPT.exe' $false
Assert-Resolve 'other numeric revision' $otherRevisionInstall 'app/ChatGPT.exe' $otherRevisionInstall 'app\ChatGPT.exe' $true
Assert-Resolve 'short numeric version' $shortVersionInstall 'app/Codex.exe' $shortVersionInstall 'app\Codex.exe' $true
Assert-Resolve 'synthetic nonexistent version' $syntheticVersionInstall 'app\Codex.exe' $syntheticVersionInstall 'app\Codex.exe' $true

Assert-ResolveThrows 'null install location' $null 'app/ChatGPT.exe'
Assert-ResolveThrows 'null entry' $baseInstall $null
Assert-ResolveThrows 'both null' $null $null

$badInstallLocations = @(
    @{ name = 'empty install location'; value = '' },
    @{ name = 'whitespace install location'; value = '   ' },
    @{ name = 'relative install location'; value = ('WindowsApps\OpenAI.Codex_26.1218.6710.0_x64__' + $script:familyId) },
    @{ name = 'other family'; value = (New-CodexPackage -Family $otherFamily) },
    @{ name = 'extra family suffix'; value = (New-CodexPackage -Family ($script:familyId + 'x')) },
    @{ name = 'missing double underscore'; value = ($script:winApps + '\OpenAI.Codex_26.1218.6710.0_x64_' + $script:familyId) },
    @{ name = 'arm64 package'; value = (New-CodexPackage -Architecture 'arm64') },
    @{ name = 'x86 package'; value = (New-CodexPackage -Architecture 'x86') },
    @{ name = 'wrong package name'; value = (New-CodexPackage -Name 'OpenAI.CodexBeta') },
    @{ name = 'missing package name'; value = (New-CodexPackage -Name 'Codex') },
    @{ name = 'wrong package vendor'; value = (New-CodexPackage -Name 'OpenAI.Other') },
    @{ name = 'three-part version'; value = (New-CodexPackage -Version '26.1218.6710') },
    @{ name = 'five-part version'; value = (New-CodexPackage -Version '26.1218.6710.0.0') },
    @{ name = 'nonnumeric version'; value = (New-CodexPackage -Version '26.1218.x.0') },
    @{ name = 'empty version segment'; value = (New-CodexPackage -Version '26.1218..0') },
    @{ name = 'trailing version dot'; value = (New-CodexPackage -Version '26.1218.6710.') },
    @{ name = 'prefixed version'; value = (New-CodexPackage -Version 'v26.1218.6710.0') },
    @{ name = 'suffixed version'; value = (New-CodexPackage -Version '26.1218.6710.0beta') },
    @{ name = 'negative version'; value = (New-CodexPackage -Version '-1.2.3.4') },
    @{ name = 'ProgramFiles custom install'; value = (New-CodexPackage -Root (Join-Path $script:programFiles 'Programs')) },
    @{ name = 'LocalAppData install'; value = (New-CodexPackage -Root $localAppData) },
    @{ name = 'LocalAppData WindowsApps'; value = (New-CodexPackage -Root (Join-Path $localAppData 'WindowsApps')) },
    @{ name = 'WindowsApps prefix trap'; value = (New-CodexPackage -Root ($script:programFiles + '\WindowsAppsOther')) },
    @{ name = 'nested WindowsApps root'; value = (New-CodexPackage -Root (Join-Path $script:programFiles 'Vendor\WindowsApps')) },
    @{ name = 'UNC location'; value = (New-CodexPackage -Root '\\server\share') },
    @{ name = 'forward-slash install location'; value = $baseInstall.Replace('\', '/') },
    @{ name = 'trailing backslash'; value = ($baseInstall + '\') },
    @{ name = 'trailing forward slash'; value = ($baseInstall + '/') },
    @{ name = 'trailing space'; value = ($baseInstall + ' ') },
    @{ name = 'trailing newline'; value = ($baseInstall + "`n") },
    @{ name = 'quoted install location'; value = ('"' + $baseInstall + '"') },
    @{ name = 'child app directory as install'; value = ($baseInstall + '\app') },
    @{ name = 'double separator in install'; value = ($script:programFiles + '\\WindowsApps\\OpenAI.Codex_26.1218.6710.0_x64__' + $script:familyId) },
    @{ name = 'traversal above WindowsApps'; value = ($script:winApps + '\..\OpenAI.Codex_26.1218.6710.0_x64__' + $script:familyId) },
    @{ name = 'traversal inside package path'; value = ($script:winApps + '\..\WindowsApps\OpenAI.Codex_26.1218.6710.0_x64__' + $script:familyId) },
    @{ name = 'traversal after package'; value = ($baseInstall + '\..\OpenAI.Codex_26.1218.6710.0_x64__' + $script:familyId) },
    @{ name = 'alternate data stream'; value = ($baseInstall + ':stream') }
)
foreach ($case in $badInstallLocations) {
    Assert-ResolveThrows ('install location: ' + $case.name) $case.value 'app/ChatGPT.exe'
}
if (-not [string]::IsNullOrWhiteSpace($programFilesX86) -and
    -not [string]::Equals($programFilesX86, $script:programFiles, [StringComparison]::OrdinalIgnoreCase)) {
    Assert-ResolveThrows 'install location: ProgramFilesX86 WindowsApps' (New-CodexPackage -Root (Join-Path $programFilesX86 'WindowsApps')) 'app/ChatGPT.exe'
}

$badEntries = @(
    @{ name = 'empty entry'; value = '' },
    @{ name = 'whitespace entry'; value = '   ' },
    @{ name = 'absolute entry with backslash'; value = ($baseInstall + '\app\ChatGPT.exe') },
    @{ name = 'absolute entry with slash'; value = ($baseInstall.Replace('\', '/') + '/app/Codex.exe') },
    @{ name = 'rooted backslash entry'; value = '\app\ChatGPT.exe' },
    @{ name = 'rooted slash entry'; value = '/app/Codex.exe' },
    @{ name = 'UNC entry'; value = '\\server\share\app\ChatGPT.exe' },
    @{ name = 'drive-relative entry'; value = 'C:app\ChatGPT.exe' },
    @{ name = 'entry traversal back to app'; value = 'app/../app/ChatGPT.exe' },
    @{ name = 'entry traversal out'; value = 'app/../../ChatGPT.exe' },
    @{ name = 'entry backslash traversal'; value = 'app\..\app\Codex.exe' },
    @{ name = 'entry dot segment'; value = 'app/./ChatGPT.exe' },
    @{ name = 'entry double forward slash'; value = 'app//ChatGPT.exe' },
    @{ name = 'entry double backslash'; value = 'app\\ChatGPT.exe' },
    @{ name = 'entry trailing dot segment'; value = 'app/ChatGPT.exe/..' },
    @{ name = 'entry filename traversal'; value = 'app/ChatGPT.exe\..\Codex.exe' },
    @{ name = 'wrong exe Other'; value = 'app/Other.exe' },
    @{ name = 'wrong exe Claude'; value = 'app\Claude.exe' },
    @{ name = 'wrong exe suffix'; value = 'app/ChatGPT.exe.bak' },
    @{ name = 'wrong exe no extension'; value = 'app/ChatGPT' },
    @{ name = 'wrong exe dll'; value = 'app/Codex.dll' },
    @{ name = 'resource backend as entry slash'; value = 'app/resources/codex.exe' },
    @{ name = 'resource backend as entry backslash'; value = 'app\resources\codex.exe' },
    @{ name = 'missing app directory ChatGPT'; value = 'ChatGPT.exe' },
    @{ name = 'missing app directory Codex'; value = 'Codex.exe' },
    @{ name = 'wrong directory'; value = 'bin/ChatGPT.exe' },
    @{ name = 'trailing space entry'; value = 'app/ChatGPT.exe ' },
    @{ name = 'leading space entry'; value = ' app/ChatGPT.exe' },
    @{ name = 'trailing newline entry'; value = ('app/ChatGPT.exe' + "`n") },
    @{ name = 'entry extra suffix path'; value = 'app/ChatGPT.exe/extra' },
    @{ name = 'entry alternate data stream'; value = 'app/ChatGPT.exe:stream' },
    @{ name = 'entry wildcard'; value = 'app/*.exe' },
    @{ name = 'entry encoded traversal'; value = 'app/%2e%2e/ChatGPT.exe' },
    @{ name = 'entry quoted'; value = ('"' + 'app/ChatGPT.exe' + '"') },
    @{ name = 'entry mixed trailing slash'; value = 'app\ChatGPT.exe/' }
)
foreach ($case in $badEntries) {
    Assert-ResolveThrows ('entry: ' + $case.name) $baseInstall $case.value
}

Write-Host ('CodexPackage tests passed=' + $script:passed + ' failed=' + $script:failed)
if ($script:failed -gt 0) { exit 1 }
exit 0
