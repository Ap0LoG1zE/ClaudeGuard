# Interactive Windows PowerShell 5.1 -STA test. Displays the real tray menu without starting protection.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$asm=[Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$cfg=[Activator]::CreateInstance($asm.GetType('ClaudeGuard.GuardConfig'),$true)
$ev=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::AutoReset)
$type=$asm.GetType('ClaudeGuard.TrayContext')
$ctx=$type.GetConstructor($flags,$null,[Type[]]@($cfg.GetType(),[bool],[Threading.EventWaitHandle]),$null).Invoke(@($cfg,$true,$ev))
$timer=$type.GetField('uiTimer',$flags).GetValue($ctx)
$timer.Stop()
$icon=$type.GetField('icon',$flags).GetValue($ctx)
$menu=$type.GetField('menu',$flags).GetValue($ctx)
$form=[Windows.Forms.Form]::new()
$form.Text='ClaudeGuard tray test'
$form.ShowInTaskbar=$false
function Wait-MenuEvents {
    for($i=0;$i -lt 10;$i++){[Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 25}
}
try {
    $form.Show()
    $form.Activate()
    [Windows.Forms.Application]::DoEvents()
    $show=$icon.GetType().GetMethod('ShowContextMenu',$flags)
    for($j=0;$j -lt 3;$j++){
        $show.Invoke($icon,$null)
        Wait-MenuEvents
        if(!$menu.AutoClose -or !$menu.Visible){throw "Tray menu dismissed on open $j"}
        $tools=$menu.Items[4]
        $tools.ShowDropDown()
        Wait-MenuEvents
        if(!$menu.Visible -or !$tools.DropDown.Visible){throw 'Submenu lost focus'}
        $tools.HideDropDown()
        $menu.Close()
        [Windows.Forms.Application]::DoEvents()
        if($menu.Visible -or $tools.DropDown.Visible){throw 'Menu failed to close'}
    }
    'NotifyIcon menu and submenu opened and closed three times with AutoClose enabled'
} finally {
    $timer.Dispose()
    $icon.Dispose()
    $menu.Dispose()
    $form.Dispose()
    $ctx.Dispose()
    $ev.Dispose()
}