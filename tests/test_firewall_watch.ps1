# Offline, no writes to Windows policy.
$ErrorActionPreference='Stop'
$asm=[Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $PSScriptRoot) 'bin\ClaudeGuard.exe'))
$watch=$asm.GetType('ClaudeGuard.FirewallWatch',$true)
$static=[Reflection.BindingFlags]'NonPublic,Static'
$inst=[Reflection.BindingFlags]'NonPublic,Instance'
Add-Type -Path "$PSScriptRoot\MockFirewall.cs"
$expected=[Collections.Generic.Dictionary[string,string]]::new()
$expected.Add('test','C:\GuardTest\Claude.exe')
$probe=$watch.GetMethod('Probe',$static)
function Assert-Rejected($fw) {
    try { $probe.Invoke($null,@($fw,$expected)) }
    catch { if($_.Exception.GetBaseException() -is [IO.InvalidDataException]){return}; throw }
    throw 'Expected changed firewall policy to be rejected'
}
$probe.Invoke($null,@([MockFirewall]::new(),$expected))
$fw=[MockFirewall]::new()
$fw.LocalPolicyModifyState=2
$probe.Invoke($null,@($fw,$expected))
$fw.LocalPolicyModifyState=3
Assert-Rejected $fw
$bad=@{Enabled=$false;Direction=1;Action=1;Profiles=3;Protocol=6;LocalPorts='80';RemotePorts='443';LocalAddresses='127.0.0.1';RemoteAddresses='10.0.0.1';ServiceName='Test';InterfaceTypes='Wireless';ApplicationName='C:\Other.exe';LocalPolicyModifyState=1}
foreach($key in $bad.Keys){$fw=[MockFirewall]::new();$fw.$key=$bad[$key];Assert-Rejected $fw}
foreach($profile in 1,2,4){$fw=[MockFirewall]::new();$fw.FirewallEnabled[$profile]=$false;Assert-Rejected $fw}
$expected.Add('missing','C:\GuardTest\Other.exe')
Assert-Rejected ([MockFirewall]::new())
$fake=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($watch)
$watch.GetField('startedAt',$inst).SetValue($fake,[long]([Diagnostics.Stopwatch]::GetTimestamp()-5*[Diagnostics.Stopwatch]::Frequency))
try {$watch.GetMethod('EnsureHealthy',$inst).Invoke($fake,@());throw 'Stale check accepted'}
catch {if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
Write-Host 'Watch checks passed: healthy, disabled/changed/missing locks, policy override, three profiles and stalled probe.'
