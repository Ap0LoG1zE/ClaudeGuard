# Only disposable synthetic applications. No changes to installed apps or services.
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$t=$a.GetType('ClaudeGuard.DesktopHandoff',$true)
$i=[Reflection.BindingFlags]'NonPublic,Instance'
$ctor=$t.GetConstructors($i)[0]
$poll=$t.GetMethod('Poll',$i)
$d=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$exe="$d\CGManualFixture.exe"
$job=$a.GetType('ClaudeGuard.TransparentJob',$true)
$launch=[Action]{
    $script:launches++
    $method=if ($codex) {'StartCodex'} else {'StartClaude'}
    $script:replacement=$job.GetMethod($method,[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($exe,21981))
}
$notify=[Action]{$script:notices++}
function New-Observer([int]$port) { $ctor.Invoke(@([string[]]@($exe),$port,$codex)) }
function Read-State { $poll.Invoke($observer,@($false,$launch,$notify)).ToString() }
function Wait-State([string]$expected) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        $actual=Read-State
        if ($actual -eq $expected) { return }
        Start-Sleep -Milliseconds 100
    } while ($timer.ElapsedMilliseconds -lt 6000)
    throw "Expected $expected got $actual"
}
function Stop-Fixture($proc) {
    if ($proc -and !$proc.HasExited) { $proc.Kill(); [void]$proc.WaitForExit(3000) }
}
try {
    Add-Type -TypeDefinition 'public class Fixture { public static void Main() { System.Threading.Thread.Sleep(60000); } }' -OutputAssembly $exe -OutputType ConsoleApplication
    foreach ($codex in $true,$false) {
        $script:notices=$script:launches=0
        $observer=New-Observer 21981
        $main=Start-Process $exe -WindowStyle Hidden -PassThru
        $helper=Start-Process $exe -ArgumentList '--type=renderer' -WindowStyle Hidden -PassThru
        Wait-State Waiting
        Wait-State Waiting
        if ($main.HasExited -or $script:notices -ne 1 -or $script:launches) { throw 'Prompt or manual exit broken' }
        Stop-Fixture $main
        Wait-State Running
        if ($helper.HasExited) { throw 'Renderer should still be running' }
        if ($script:launches -ne 1 -or !$replacement -or $replacement.HasExited) { throw 'Expected one live replacement' }
        $scheme=if($codex){'http'}else{'socks5'}
        $main=$replacement
        $observer=New-Observer 21981
        Wait-State Running
        Start-Sleep -Milliseconds 800
        Wait-State Running
        if ($script:notices -ne 1) { throw 'False prompt after Guard restart' }
        $observer=New-Observer 21982
        Wait-State Waiting
        if ($script:notices -ne 2) { throw 'Wrong port accepted' }
        $observer=New-Observer 21981
        Wait-State Running
        Stop-Fixture $main
        Stop-Fixture $helper
        Wait-State Idle
        Start-Sleep -Milliseconds 800
        Wait-State Idle
        if ($script:launches -ne 1) { throw 'Reopened a correctly launched app' }
        Write-Host "$scheme manual prompt, one relaunch, helper filtering, restart and port change passed"
    }
} finally {
    Stop-Fixture $replacement
    Stop-Fixture $main
    Stop-Fixture $helper
    [IO.File]::Delete($exe)
    [IO.Directory]::Delete($d)
}
