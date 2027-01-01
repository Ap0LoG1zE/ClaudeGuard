# Requires a compatible, existing system service. Smoke builds cannot install drivers
# or services, create desktop shortcuts, or register an uninstaller.
param([switch]$Offline)
$defines=@()
if($Offline){$defines+='/DOffline'}
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
Set-Location $root
if(!(Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\ProxiFyreService')){throw 'Existing test service required'}
& dist/setup-stage/compiler/tools/ISCC.exe /Q /DSmoke @defines installer/ClaudeGuard.iss
if($LASTEXITCODE){throw 'Smoke compile failed'}
$dir=Join-Path $root ("dist\中文 test "+[guid]::NewGuid().ToString('N')+'\ClaudeGuard')
function Test-LaunchIcons {
    $shell=New-Object -ComObject WScript.Shell
    $names=@('Claude','Codex')
    $ag="$env:LOCALAPPDATA\Programs\antigravity\Antigravity.exe"
    if(Test-Path $ag){$names+='Antigravity'}
    foreach($name in $names){
        $link=$shell.CreateShortcut("$dir\$name (Guard).lnk")
        $icon="$dir\Icons\$name.ico"
        if($name -eq 'Antigravity'){ $icon=$ag }
        if($name -eq 'Codex'){
            $icon="$dir\Icons\Codex-white-tile.ico"
            if((Get-FileHash $icon).Hash -ne (Get-FileHash "$root\assets\Codex-white-tile.ico").Hash){ throw "Codex icon mismatch" }
        }
        if($link.TargetPath -ne "$dir\ClaudeGuard.exe" -or $link.Arguments -cne "--launch $($name.ToLowerInvariant())" -or
           !(Test-Path $icon) -or $link.IconLocation -ne "$icon,0"){throw "Incorrect $name shortcut $($link.IconLocation)"}
        if($icon.EndsWith('.ico')){
            Add-Type -AssemblyName System.Drawing
            $image=[Drawing.Icon]::new($icon,48,48)
            $image.Dispose()
        }
    }
}
function Install-TestBuild {
    $proc=Start-Process -FilePath "$root\dist\ClaudeGuard-Smoke.exe" -WindowStyle Hidden -ArgumentList ('/VERYSILENT /NORESTART /SUPPRESSMSGBOXES /DIR="'+$dir+'" /LOG="'+$root+'\dist\setup-smoke.log"') -Wait -PassThru
    if($proc.ExitCode -ne 0){throw "Smoke setup failed $($proc.ExitCode)"}
    Test-LaunchIcons
}
Install-TestBuild
$cfg=Get-Content "$dir\runtime\config.json" -Raw -Encoding utf8 | ConvertFrom-Json
$settings=Get-Content "$dir\runtime\settings.json" -Raw -Encoding utf8 | ConvertFrom-Json
if($settings.core -ne "$dir\Mihomo-B\mihomo.exe" -or !(Test-Path $settings.core) -or !(Test-Path $settings.desktop) -or
    $cfg.PSObject.Properties.Name -contains 'localProxyPort' -or $cfg.PSObject.Properties.Name -contains 'requireTun' -or
    $cfg.PSObject.Properties.Name -contains 'requireSystemProxy' -or
    (Test-Path "$dir\Prepare.exe") -or (Test-Path "$dir\ClaudeGuard.initial")){throw 'Unexpected install layout'}
if((Get-FileHash "$dir\ClaudeGuard.exe").Hash -ne (Get-FileHash dist/setup-stage/bin/ClaudeGuard.exe).Hash){throw 'Binary mismatch'}
if((Test-Path "$dir\Cleaner") -or $cfg.PSObject.Properties.Name -contains 'pythonExe'){throw 'Obsolete dependencies installed'}
$files=@("$dir\runtime\settings.json","$dir\runtime\config.json")
foreach($file in $files){Add-Content -LiteralPath $file -Value ' ' -Encoding utf8}
$before=(Get-FileHash -LiteralPath $files).Hash -join ','
Install-TestBuild
if($before -ne ((Get-FileHash -LiteralPath $files).Hash -join ',')){throw 'Upgrade touched configuration'}
"Install and upgrade passed in $dir"
