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

function Invoke-ClockValidation([string]$before, [string]$after, [string]$server) {
    $invariant = [Globalization.CultureInfo]::InvariantCulture
    $b = [DateTimeOffset]::Parse($before, $invariant, [Globalization.DateTimeStyles]::None)
    $a = [DateTimeOffset]::Parse($after, $invariant, [Globalization.DateTimeStyles]::None)
    $s = [DateTimeOffset]::Parse($server, $invariant, [Globalization.DateTimeStyles]::None)
    [void]$validateClock.Invoke($null, [object[]]@($b.PSObject.BaseObject, $a.PSObject.BaseObject, $s.PSObject.BaseObject))
}
function Assert-ClockAccepted([string]$name, [string]$before, [string]$after, [string]$server) {
    try { Invoke-ClockValidation $before $after $server }
    catch {
        $ex = $_.Exception.GetBaseException()
        throw ('ValidateClock ' + $name + ': unexpected ' + $ex.GetType().Name + ': ' + $ex.Message)
    }
}
function Assert-ClockRejected([string]$name, [string]$before, [string]$after, [string]$server) {
    $caught = $null
    try { Invoke-ClockValidation $before $after $server }
    catch { $caught = $_.Exception.GetBaseException() }
    if ($null -eq $caught) { throw ('ValidateClock ' + $name + ': expected InvalidDataException') }
    if ($caught -isnot [System.IO.InvalidDataException]) { throw ('ValidateClock ' + $name + ': expected InvalidDataException, got ' + $caught.GetType().FullName) }
}
try {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    $refs = @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Management.dll', 'Microsoft.CSharp.dll') | ForEach-Object { '/reference:' + $_ }
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src\guard') -Filter '*.cs' -File | ForEach-Object { $_.FullName })
    if ($sources.Count -eq 0) { throw 'src\guard sources not found' }
    $resources = @(
        ('/resource:' + (Join-Path $root 'assets\claude-tray-dark.ico') + ',ClaudeGuard.Resources.claude-tray-dark.ico'),
        ('/resource:' + (Join-Path $root 'assets\claude-tray-light.ico') + ',ClaudeGuard.Resources.claude-tray-light.ico')
    )
    & $csc '/nologo' '/target:library' '/optimize+' '/codepage:65001' "/out:$dll" @refs @sources @resources
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw ('csc failed with exit code ' + $LASTEXITCODE) }
    $asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll))

    # Synthetic ValidateClock unit cases: fixed timestamps only; no system clock, network, files, or UI.
    $environmentType = $asm.GetType('ClaudeGuard.TransparentEnvironment', $true)
    if ($environmentType.IsPublic) { throw 'ClaudeGuard.TransparentEnvironment must be internal' }
    $validateClock = $environmentType.GetMethod('ValidateClock', [Reflection.BindingFlags]'Static,NonPublic')
    if ($null -eq $validateClock -or -not $validateClock.IsStatic -or -not $validateClock.IsAssembly -or $validateClock.ReturnType -ne [System.Void]) {
        throw 'ClaudeGuard.TransparentEnvironment.ValidateClock must be an internal static void method'
    }
    $clockParams = @($validateClock.GetParameters())
    if ($clockParams.Count -ne 3 -or @($clockParams | Where-Object { $_.ParameterType -ne [DateTimeOffset] }).Count -ne 0) {
        throw 'ValidateClock must take three DateTimeOffset parameters'
    }
    $before = '2026-03-01T10:00:00+08:00'
    $after = '2026-03-01T10:00:02+08:00'
    Assert-ClockAccepted 'server inside interval' $before $after '2026-03-01T10:00:01+08:00'
    Assert-ClockAccepted 'server at start' $before $after '2026-03-01T10:00:00+08:00'
    Assert-ClockAccepted 'server at end' $before $after '2026-03-01T10:00:02+08:00'
    Assert-ClockAccepted 'just under +2m skew' $before $after '2026-03-01T10:01:59+08:00'
    Assert-ClockAccepted 'just under -2m skew' $before $after '2026-03-01T09:58:03+08:00'
    Assert-ClockAccepted 'offset conversion' '2026-02-28T21:00:00-05:00' '2026-03-01T03:00:02+01:00' '2026-03-01T10:00:01+08:00'
    Assert-ClockRejected 'skew over +2m' $before $after '2026-03-01T10:02:03+08:00'
    Assert-ClockRejected 'skew over -2m' $before $after '2026-03-01T09:57:59+08:00'
    Assert-ClockRejected 'same wall clock, wrong offset' $before $after '2026-03-01T10:00:01+00:00'
    Assert-ClockRejected 'end before start' $after $before '2026-03-01T10:00:01+08:00'
    Write-Host 'ValidateClock synthetic in-range, skew, ordering and offset cases passed'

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
    if ($null -eq $menu -or $menu -isnot [System.Windows.Forms.ContextMenuStrip]) { throw 'Private menu field is not a ContextMenuStrip' }
    # Codex dark menu: RGB(41,41,41) surface, no image/check gutter, custom dark renderer.
    if (![Windows.Forms.SystemInformation]::HighContrast) {
        $expectedMenuBack = [System.Drawing.Color]::FromArgb(41, 41, 41)
        if ($menu.BackColor.ToArgb() -ne $expectedMenuBack.ToArgb()) { throw ('Tray menu BackColor must be RGB 41,41,41; got ' + $menu.BackColor.ToString()) }
        if ($menu.ShowImageMargin) { throw 'Tray menu must hide the image margin' }
        if ($menu.ShowCheckMargin) { throw 'Tray menu must hide the check margin' }
        $renderer = $menu.Renderer
        if ($null -eq $renderer) { throw 'Tray menu must use the custom dark TrayMenuRenderer' }
        $rendererType = $renderer.GetType()
        if ($rendererType.Name -cne 'TrayMenuRenderer' -or $rendererType.Assembly -ne $asm) { throw ('Tray menu must use custom TrayMenuRenderer from this assembly; got ' + $rendererType.FullName) }
    }

    # Only inspect state; constructor only: never PerformClick, raise Click, QueueStartup, or invoke any action.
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
    $firstFileTool = 4
    $tools = $items[4]
    if ($tools.Text -cne '上传工具' -or $tools.DropDownItems.Count -ne 6) { throw 'Missing upload submenu' }
    $entries = @($tools.DropDownItems | Where-Object { $_ -is [Windows.Forms.ToolStripMenuItem] } | ForEach-Object { $_.Text })
    if (($entries -join '|') -cne '清理文件…|清理文件夹…|打开安全上传区|打开收件箱|打开隔离区') { throw 'Missing file actions' }
    if ($items.Count -ne 8 -or $items[5].Text -cne '运行日志' -or $items[6] -isnot [Windows.Forms.ToolStripSeparator]) { throw 'Unexpected top-level menu' }
    $prefix = @($items[0..($firstFileTool - 1)])
    $status = $prefix[0]
    if ($status -is [System.Windows.Forms.ToolStripSeparator] -or $status -isnot [System.Windows.Forms.ToolStripMenuItem]) { throw 'First tray item must be the status item' }
    if ([string]::IsNullOrWhiteSpace([string]$status.Text)) { throw 'Status item must have non-empty text' }
    if ($status.Enabled) { throw 'Status item must be disabled' }
    if ($items[1].Text -cne '启动 Claude Desktop' -or $items[1].Enabled) { throw 'Expected disabled Desktop action' }
    if ($items[2].Text -cne '启动 Codex' -or $items[2].Enabled) { throw 'Expected disabled Codex action' }
    if ($items[3] -isnot [Windows.Forms.ToolStripSeparator]) { throw 'Missing launch group separator' }
    if (@($items | Where-Object { $_ -is [System.Windows.Forms.ToolStripMenuItem] -and [string]$_.Text -ceq '停止' }).Count -ne 0) { throw 'Stop menu must not be present' }
    $exitItems = @($items | Where-Object { $_ -is [System.Windows.Forms.ToolStripMenuItem] -and [string]$_.Text -ceq '退出 ClaudeGuard' })
    if ($exitItems.Count -ne 1 -or -not $exitItems[0].Enabled) { throw 'Normal enabled 退出 ClaudeGuard item must be retained' }
    # Simulate readiness updates without starting any application or network task.
    $controller = $type.GetField('transparent', $anyInstance).GetValue($ctx)
    $setCodex = $controller.GetType().GetMethod('SetCodex', $anyInstance)
    $controller.GetType().GetMethod('CodexStatus', $anyInstance).Invoke($controller, @('未启用'))
    if ($menu.Items[2].Enabled -or $menu.Items[2].Tag -cne '未启用') { throw 'Inactive Codex action is unsafe' }
    $setCodex.Invoke($controller, @($true))
    if ($menu.Items[2].Text -cne '启动 Codex' -or !$menu.Items[2].Enabled) { throw 'Codex launch unavailable after opt-in' }
    $setCodex.Invoke($controller, @($false))
    if ($menu.Items.Count -ne 8 -or $menu.Items[2].Tag -cne '运行中' -or $menu.Items[2].Enabled) { throw 'Codex launch state or menu duplication' }
    if ($menu.DropShadowEnabled -or $items[$firstFileTool].DropDown.DropShadowEnabled) { throw 'Directional shadow still enabled' }
    $draw = $asm.GetType('ClaudeGuard.MenuShadow',$true).GetMethod('Draw',[Reflection.BindingFlags]'NonPublic,Static')
    $shadow = $draw.Invoke($null,@([Drawing.Size]::new(200,100),14,8))
    try {
        $alpha = $shadow.GetPixel(114,12).A
        if ($shadow.GetPixel(114,64).A -ne 0 -or $alpha -le $shadow.GetPixel(114,5).A -or $alpha -ne $shadow.GetPixel(114,115).A -or
            $alpha -ne $shadow.GetPixel(12,64).A -or $alpha -ne $shadow.GetPixel(215,64).A) { throw 'Shadow is not centered' }
    } finally { $shadow.Dispose() }
    $testMenu = New-Object Windows.Forms.ContextMenuStrip
    $testTray = $controller.GetType().GetConstructors($anyInstance)[0].Invoke(@($testMenu.PSObject.BaseObject,[Action[string,bool]]{param($msg,$err)},$null))
    try {
        $update = $testTray.GetType().GetMethod('OnProgress',$anyInstance)
        $session = $asm.GetType('ClaudeGuard.TransparentSession',$true)
        foreach($case in @('Checking,检查中…','Waiting,等待退出','Running,运行中','Ready,可启动')){
            $key,$label = $case.Split(',')
            $msg = if ($key -eq 'Checking') { 'Checking' } else { $session.GetField($key,[Reflection.BindingFlags]'NonPublic,Static').GetRawConstantValue() }
            $update.Invoke($testTray,@($msg))
            $row = $testMenu.Items[0]
            if ($row.Tag -cne $label -or $row.Enabled -ne ($key -eq 'Ready') -or $row.AccessibleDescription -cne $label) { throw "Claude state $key" }
        }
        $notice = $testTray.GetType().GetMethod('ReadyMessage',$anyInstance)
        if ($notice.Invoke($testTray,@()) -notlike '*启动 Claude Desktop。') { throw 'Claude only notice' }
        $setCodex.Invoke($testTray,@($true))
        if ($notice.Invoke($testTray,@()) -notlike '*启动 Claude Desktop 和 Codex。') { throw 'Both apps notice' }
        $row.PerformClick()
        if ($notice.Invoke($testTray,@()) -notlike '*启动 Codex。') { throw 'Codex only notice' }
        $setCodex.Invoke($testTray,@($false))
        if ($null -ne $notice.Invoke($testTray,@())) { throw 'No app ready' }
        if ($row.Enabled -or $row.Tag -cne '启动中…') { throw 'Claude launch status missing' }
    } finally { $testMenu.Dispose() }
    Write-Host 'Claude status transitions and four-sided shadow passed'
    # LoadSettings remains read-only; exercise it without invoking the menu or launching any process.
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
    Write-Host 'Hidden tray init passed: dark RGB(41,41,41) Codex menu with TrayMenuRenderer and no margins, disabled status, separators, disabled Start until ready, no Stop, enabled Exit; no visible forms or settings writes'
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
