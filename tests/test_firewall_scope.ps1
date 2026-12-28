$ErrorActionPreference = 'Stop'
$asm = [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'))
$flags = [Reflection.BindingFlags]'NonPublic,Static'
$query = $asm.GetType('ClaudeGuard.TransparentPolicy').GetField('Query',$flags).GetRawConstantValue()
# This harness only supplies synthetic filters. Block module auto-loading as well.
$PSModuleAutoLoadingPreference = 'None'
function Get-NetFirewallProfile { 1..3 | ForEach-Object { @{Enabled='True';AllowLocalFirewallRules='True'} } }
function Get-NetFirewallRule { $sample }
function Get-NetFirewallApplicationFilter { process { $_ } }
function Get-NetFirewallAddressFilter { process { $_ } }
function Get-NetFirewallPortFilter { process { $_ } }
function Get-NetFirewallSecurityFilter { process { $_ } }
function Get-NetFirewallInterfaceFilter { process { $_ } }
function Get-NetFirewallInterfaceTypeFilter { process { $_ } }
function Get-NetFirewallServiceFilter { process { $_ } }
$base = @{
    PolicyStoreSource='PersistentStore'; PolicyStoreSourceType='Local'
    DisplayName='ClaudeGuard-Lock-fixture'; Profile='Any'; PrimaryStatus='OK'
    Program='C:\Synthetic\Claude.exe'; LocalAddress='Any'; RemoteAddress='Any'
    LocalPort='Any'; RemotePort='Any'; Protocol='Any'; DynamicTarget='Any'
    Service='Any'; InterfaceAlias='Any'; InterfaceType='Any'
    LocalUser='Any'; RemoteUser='Any'; RemoteMachine='Any'
    RemoteDynamicKeywordAddresses=@(); Platform=@()
}
$sample = $base.Clone()
$scriptBlock = [scriptblock]::Create($query)
$ok = @(& $scriptBlock)
if ($ok.Count -ne 1 -or [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($ok[0])) -ne $base.Program) {
    throw 'Full program lock was not recognized'
}
$cases = @{
    PolicyStoreSource='ActiveStore'; PolicyStoreSourceType='Dynamic'
    Program='Any'; Platform=@('6.1'); Profile='Private'; PrimaryStatus='Error'
    RemoteAddress=@('34.8.0.0/16','160.79.104.0/21'); LocalAddress='LocalSubnet'
    RemoteDynamicKeywordAddresses=@('{00000000-0000-0000-0000-000000000001}')
    RemotePort=443; Protocol='TCP'; LocalPort=443; PolicyAppId='tag'; DynamicTarget='ProximityApps'
    LocalUser='S-1-5-18'; RemoteUser='user'; RemoteMachine='host'
    InterfaceAlias='Ethernet'; InterfaceType='Wireless'; Service='test'; Package='test'
}
foreach ($key in $cases.Keys) {
    $sample = $base.Clone()
    $sample[$key] = $cases[$key]
    if (@(& $scriptBlock).Count) { throw "Limited $key rule incorrectly counted as full coverage" }
}
"Full coverage and $($cases.Count) restricted firewall filters passed"

# Run only the isolated lock fragment. Rename the writer before parsing, even
# though module auto-load is disabled, so no system firewall cmdlet can run.
$install = $asm.GetType('ClaudeGuard.DesktopUpdate').GetField('InstallLocks',$flags).GetRawConstantValue()
$install = $install.Replace('New-NetFirewallRule','Add-FixtureRule').Replace('exit 18',"throw 'not covered'")
if ($install -match 'New-Net|Set-Net|Remove-Net|Start-Service|Stop-Service|Start-Process') { throw 'Unsafe fixture' }
$script:records = @()
function Get-NetFirewallRule { $script:records }
function Add-FixtureRule($PolicyStore,$DisplayName,$Program,$Direction,$Profile,$Protocol,$RemoteAddress,$Action,$Enabled) {
    if ($PolicyStore -ne 'PersistentStore' -or $Direction -ne 'Outbound' -or $Profile -ne 'Any' -or
        $Protocol -ne 'Any' -or $RemoteAddress -ne 'Any' -or $Action -ne 'Block' -or
        $Enabled -ne 'True' -or !$Program -or $Program -eq 'Any') { throw 'Wrong lock scope' }
    $record=$base.Clone()
    $record.DisplayName=$DisplayName
    $record.Program=$Program
    if (!$script:drop) { $script:records += $record }
}
$dir=[IO.Directory]::CreateDirectory([IO.Path]::Combine([IO.Path]::GetTempPath(),[guid]::NewGuid().ToString('N'))).FullName
$registered=$dir+'\Claude.exe'
$helper=$dir+'\helper.exe'
$extra=@('C:\Test\Codex\ChatGPT.exe','C:\Test\Codex\resources\codex.exe','C:\Test\ClaudeCode\claude.exe')
try {
    [IO.File]::WriteAllText($registered,'')
    [IO.File]::WriteAllText($helper,'')
    $installer=[scriptblock]::Create($install)
    & $installer
    & $installer
    if ($script:records.Count -ne 5) { throw 'Unexpected rule count after reinstall' }
    foreach($exe in @($registered,$helper)+$extra) {
        if ($script:records.Program -notcontains $exe) { throw 'Missing target' }
    }
    $script:records=$script:records[0..3]
    $script:drop=$true
    try { & $installer; throw 'Missing rule accepted' }
    catch { if ($_.Exception.Message -ne 'not covered') { throw } }
    'Simulated five persistent locks, repeat installation and missing-rule detection passed'
} finally {
    [IO.File]::Delete($registered)
    [IO.File]::Delete($helper)
    [IO.Directory]::Delete($dir)
}
