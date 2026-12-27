$ErrorActionPreference = 'Stop'
$version = $PSVersionTable.PSVersion
if ($version.Major -ne 5 -or $version.Minor -ne 1 -or [Threading.Thread]::CurrentThread.GetApartmentState() -ne [Threading.ApartmentState]::STA) {
    throw 'Run with offline Windows PowerShell 5.1 -STA'
}

$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw 'csc.exe (.NET Framework 4.x) not found' }

# Compile into an isolated temp directory; never launch the app or touch the installed binary.
$work = Join-Path ([IO.Path]::GetTempPath()) ('cg-tray-test-' + [Guid]::NewGuid().ToString('N'))
$build = Join-Path $work 'build'
[void][IO.Directory]::CreateDirectory($build)
$dll = Join-Path $build 'ClaudeGuard.Tray.Test.dll'
$envRoot = Join-Path $work 'env'
$local = Join-Path $envRoot 'LocalAppData'
$roaming = Join-Path $envRoot 'RoamingAppData'
$profileDir = Join-Path $envRoot 'Profile'
$runtimeDir = Join-Path $envRoot 'Runtime'
$tempDir = Join-Path $envRoot 'Temp'
$type = $null
$ctx = $null
$show = $null
$saved = @{}
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$anyInstance = [Reflection.BindingFlags]'Instance,Public,NonPublic'

function Get-SettingsSnapshot {
    # Preferred transparent-proxy settings live under LOCALAPPDATA; catch any JSON/settings write in the sandbox.
    return @(Get-ChildItem -LiteralPath $envRoot -Recurse -Force -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '(?i)settings|config|\.json$' } |
        Sort-Object FullName |
        ForEach-Object { $_.FullName.Substring($envRoot.Length) + '|' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash })
}

try {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    $refs = @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'Microsoft.CSharp.dll') | ForEach-Object { '/reference:' + $_ }
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src\guard') -Filter '*.cs' -File | ForEach-Object { $_.FullName })
    if ($sources.Count -eq 0) { throw 'src\guard sources not found' }
    $resources = @(
        ('/resource:' + (Join-Path $root 'assets\claude-tray-dark.ico') + ',ClaudeGuard.Resources.claude-tray-dark.ico'),
        ('/resource:' + (Join-Path $root 'assets\claude-tray-light.ico') + ',ClaudeGuard.Resources.claude-tray-light.ico')
    )
    & $csc '/nologo' '/target:library' '/optimize+' '/codepage:65001' "/out:$dll" @refs @sources @resources
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw ('csc failed with exit code ' + $LASTEXITCODE) }
    $asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll))
    $type = $asm.GetType('ClaudeGuard.TrayContext', $true)
    if (-not [System.Windows.Forms.ApplicationContext].IsAssignableFrom($type)) { throw 'ClaudeGuard.TrayContext is not an ApplicationContext' }
    $menuField = $type.GetField('menu', $instance)
    if ($null -eq $menuField -or -not $menuField.IsPrivate) { throw 'ClaudeGuard.TrayContext must expose a private menu field' }
    if ($null -ne $type.GetMethod('ShowProxy', $anyInstance)) {
        throw 'Pending integration: TrayContext is still the legacy visible-window implementation; refusing to instantiate it'
    }
    $ctor = $type.GetConstructor($anyInstance, $null, [Type[]]@($asm.GetType('ClaudeGuard.GuardConfig', $true), [bool], [System.Threading.EventWaitHandle]), $null)
    if ($null -eq $ctor) { throw 'TrayContext(GuardConfig, bool, EventWaitHandle) constructor not found' }

    foreach ($name in @('LOCALAPPDATA', 'APPDATA', 'USERPROFILE', 'HOMEDRIVE', 'HOMEPATH', 'TEMP', 'TMP', 'CLAUDEGUARD_RUNTIME')) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    foreach ($dir in @($local, $roaming, $profileDir, $runtimeDir, $tempDir)) { [void][IO.Directory]::CreateDirectory($dir) }
    $isolated = @{ LOCALAPPDATA = $local; APPDATA = $roaming; USERPROFILE = $profileDir; TEMP = $tempDir; TMP = $tempDir; CLAUDEGUARD_RUNTIME = $runtimeDir }
    foreach ($name in $isolated.Keys) { [Environment]::SetEnvironmentVariable($name, $isolated[$name], 'Process') }
    $homeRoot = [IO.Path]::GetPathRoot($profileDir)
    [Environment]::SetEnvironmentVariable('HOMEDRIVE', $homeRoot.TrimEnd('\'), 'Process')
    [Environment]::SetEnvironmentVariable('HOMEPATH', $profileDir.Substring($homeRoot.Length - 1), 'Process')

    $configType = $asm.GetType('ClaudeGuard.GuardConfig', $true)
    $config = [Activator]::CreateInstance($configType, $true)
    $syntheticTools = Join-Path $envRoot 'SyntheticTools'
    $config.pythonExe = Join-Path $syntheticTools 'python.exe'
    $config.sanitizerScript = Join-Path $syntheticTools 'sanitize_uploads.py'
    $config.tunAdapterName = 'ClaudeGuard-Synthetic-None'
    $show = New-Object System.Threading.EventWaitHandle -ArgumentList @($false, [System.Threading.EventResetMode]::AutoReset)

    $before = @(Get-SettingsSnapshot)
    if ($before.Count -ne 0) { throw 'Synthetic settings sandbox was not empty before init' }
    $ctx = $ctor.Invoke([object[]]@($config.PSObject.BaseObject, $true, $show.PSObject.BaseObject))
    if ($null -eq $ctx) { throw 'TrayContext constructor returned null' }

    $menu = $menuField.GetValue($ctx)
    if ($null -eq $menu -or $menu -isnot [System.Windows.Forms.ToolStrip]) { throw 'Private menu field is not a ToolStrip' }

    # Only inspect state: never PerformClick, raise Click, or invoke Start/Stop/Act.
    foreach ($form in @([System.Windows.Forms.Application]::OpenForms)) {
        if ($form.Visible) { throw ('Unexpected visible form after init: ' + $form.Text) }
    }
    foreach ($field in $type.GetFields($anyInstance)) {
        if ([System.Windows.Forms.Form].IsAssignableFrom($field.FieldType)) {
            $value = $field.GetValue($ctx)
            if ($null -ne $value -and $value.Visible) { throw ('Unexpected visible form field after init: ' + $field.Name) }
        }
    }
    $after = @(Get-SettingsSnapshot)
    if (($after -join "`n") -cne ($before -join "`n")) {
        throw ('Init wrote preferred settings or config files: ' + (($after | Where-Object { $before -notcontains $_ }) -join ', '))
    }

    $items = @()
    for ($i = 0; $i -lt $menu.Items.Count; $i++) { $items += $menu.Items[$i] }
    $fileTools = @('清理文件后用于上传...', '清理文件夹后用于上传...', '打开安全上传区（cleaned）', '打开收件箱（拖入自动清理）', '打开隔离区（未安全清理）')
    $firstFileTool = -1
    for ($i = 0; $i -lt $items.Count; $i++) {
        if ($fileTools -ccontains [string]$items[$i].Text) { $firstFileTool = $i; break }
    }
    if ($firstFileTool -lt 1) { throw 'File tools entry not found in tray menu' }
    $prefix = @($items[0..($firstFileTool - 1)])
    $status = $prefix[0]
    if ($status -is [System.Windows.Forms.ToolStripSeparator] -or $status -isnot [System.Windows.Forms.ToolStripMenuItem]) { throw 'First tray item must be the status item' }
    if ([string]::IsNullOrWhiteSpace([string]$status.Text)) { throw 'Status item must have non-empty text' }
    if ($status.Enabled) { throw 'Status item must be disabled' }
    $actions = @()
    $separators = 0
    for ($i = 1; $i -lt $prefix.Count; $i++) {
        $item = $prefix[$i]
        if ($item -is [System.Windows.Forms.ToolStripSeparator]) { $separators++; continue }
        if ($item -isnot [System.Windows.Forms.ToolStripMenuItem]) { throw ('Unexpected tray item before file tools: ' + $item.GetType().Name) }
        if ([string]$item.Text -cne '启动 Claude Desktop' -and [string]$item.Text -cne '停止') { throw ('Unexpected tray action before file tools: ' + $item.Text) }
        $actions += $item
    }
    if ($actions.Count -ne 2 -or [string]$actions[0].Text -cne '启动 Claude Desktop' -or [string]$actions[1].Text -cne '停止') {
        throw ('Before file tools expected only 启动 Claude Desktop then 停止; got: ' + (($actions | ForEach-Object { [string]$_.Text }) -join ', '))
    }
    if (-not $actions[0].Enabled) { throw '启动 Claude Desktop must be enabled initially' }
    if ($actions[1].Enabled) { throw '停止 must be disabled initially' }
    if ($separators -lt 2) { throw ('Expected separators around the tray actions; got ' + $separators) }
    # Exercise settings reload without invoking the menu or launching any process.
    $trayType = $asm.GetType('ClaudeGuard.TransparentTray',$true)
    $read = $trayType.GetMethod('LoadSettings',[Reflection.BindingFlags]'Static,NonPublic')
    $path = Join-Path $local 'ClaudeGuard\Transparent\settings.json'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    $data = [IO.File]::ReadAllText((Join-Path $root 'docs\transparent.example.json')) | ConvertFrom-Json
    $data.node.server = '1.1.1.1'
    $data.node.cipher = '2022-blake3-aes-256-gcm'
    $data.node.password = [Convert]::ToBase64String((New-Object byte[] 32))
    $data.expectedExitIP = '8.8.8.8'
    foreach ($port in 19981,19982) {
        $data.port = $port
        $json = ConvertTo-Json $data -Depth 6
        [IO.File]::WriteAllText($path, $json)
        $parsed = $read.Invoke($null, $null)
        if ($parsed.GetType().GetProperty('Port',$instance).GetValue($parsed,$null) -ne $port) {throw 'Stale settings'}
        if ([IO.File]::ReadAllText($path) -cne $json) {throw 'Settings rewritten'}
    }
    $data.expectedExitIP = '192.0.2.10'
    [IO.File]::WriteAllText($path, (ConvertTo-Json $data -Depth 6))
    $rejected = $false
    try { [void]$read.Invoke($null, $null) }
    catch { $rejected = $_.Exception.GetBaseException() -is [System.IO.InvalidDataException] }
    if (!$rejected) {throw 'Invalid new pin was ignored'}
    Write-Host 'Settings reload, SS 2022, reserved IP rejection and read-only checks passed'
    Write-Host 'Hidden tray init passed: disabled status, separators, enabled Start, disabled Stop; no visible forms or settings writes'
} finally {
    if ($null -ne $ctx -and $null -ne $type) {
        $fields = @($type.GetFields($anyInstance))
        foreach ($field in $fields) {
            if (-not [System.Windows.Forms.Timer].IsAssignableFrom($field.FieldType)) { continue }
            $timer = $null
            try { $timer = $field.GetValue($ctx); if ($null -ne $timer) { $timer.Stop() } } catch { }
            try { if ($null -ne $timer) { $timer.Dispose() } } catch { }
        }
        foreach ($field in $fields) {
            if (-not [System.Windows.Forms.NotifyIcon].IsAssignableFrom($field.FieldType)) { continue }
            $tray = $null
            try { $tray = $field.GetValue($ctx); if ($null -ne $tray) { $tray.Visible = $false } } catch { }
            try { if ($null -ne $tray) { $tray.Dispose() } } catch { }
        }
    }
    if ($null -ne $show) { try { $show.Dispose() } catch { } }
    foreach ($name in @($saved.Keys)) {
        try { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') } catch { }
    }
    if (Test-Path -LiteralPath $work) {
        try { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction Stop } catch { Write-Warning ('Temp cleanup pending: ' + $work) }
    }
}
exit 0
