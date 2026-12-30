# No UAC, firewall cmdlets, installed packages or network required.
$ErrorActionPreference='Stop'
# Guard targets .NET Framework (System.Web.Extensions). Run reflection tests there.
if ($PSVersionTable.PSEdition -eq 'Core') {
    & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File $PSCommandPath
    exit $LASTEXITCODE
}
$root=Split-Path -Parent $PSScriptRoot
$asm=[Reflection.Assembly]::LoadFrom((Join-Path $root 'bin\ClaudeGuard.exe'))
$static=[Reflection.BindingFlags]'NonPublic,Static'
$inst=[Reflection.BindingFlags]'NonPublic,Instance'
if ($asm.GetType('ClaudeGuard.GuardEngine') -or $asm.GetType('ClaudeGuard.Firewall')) {throw 'Rebuild before testing retired CLI arguments'}
$order=$asm.GetType('ClaudeGuard.TransparentSession').GetMethod('TryInOrder',$static)
$seen=New-Object 'Collections.Generic.List[string]'
$attempt=[Func[string,bool]]{param($name) $seen.Add($name); return ($name -eq 'WLAN')}
$order.Invoke($null,@([string[]]@('Dr.COM','WLAN','Ethernet'),$attempt))
if (($seen -join ',') -cne 'Dr.COM,WLAN') {throw 'Adapter order or stop condition failed'}
$seen.Clear()
try { $order.Invoke($null,@([string[]]@('Ethernet','Dr.COM'),$attempt)); throw 'All adapters failed open' }
catch [System.Management.Automation.MethodInvocationException] {
    if ($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]) {throw}
}
if (($seen -join ',') -cne 'Ethernet,Dr.COM') {throw 'Unexpected fallback outside list'}
# The Windows checks must not pick up modules from a PowerShell 7 parent.
$execute=$asm.GetType('ClaudeGuard.TransparentSession').GetMethod('Execute',$static)
$before=$env:PSModulePath
$probe='if ($env:PSModulePath -like "*CG-Incompatible*" -or $env:PSModulePath -notlike "*$PSHOME\Modules*") {exit 1}; "ok"'
$cmd='-NoProfile -NonInteractive -EncodedCommand '+[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($probe))
try {
    $env:PSModulePath='C:\CG-Incompatible'
    if ($execute.Invoke($null,@('WindowsPowerShell\v1.0\powershell.exe',$cmd,10000,'')) -ne 'ok' -or $env:PSModulePath -ne 'C:\CG-Incompatible') {throw 'Module isolation failed'}
} finally { $env:PSModulePath=$before }
# Reject retired shortcuts before taking the tray mutex or starting a helper.
$program=$asm.GetType('ClaudeGuard.Program',$true)
foreach ($arg in '--start-stack','--START-STACK','--tray','--service','--check-once','--unblock','--apply-direct-lock','--unlock-direct-lock','--config','--unknown') {
    if ($program::Main([string[]]@($arg)) -ne 2) {throw "Retired argument accepted: $arg"}
}
$health=$asm.GetType('ClaudeGuard.TransparentEnvironment').GetMethod('CheckAdapterAndTimeZone',$static)
$opt=[Activator]::CreateInstance($asm.GetType('ClaudeGuard.GuardConfig'))
$nic=[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()|Where-Object OperationalStatus -eq Up|Select-Object -First 1
$opt.expectedTimeZoneId=[TimeZoneInfo]::Local.Id
$health.Invoke($null,@($opt,$nic.Name))
$opt.expectedTimeZoneId='missing-test-timezone'
try { $health.Invoke($null,@($opt,$nic.Name)); throw 'Wrong timezone accepted' }
catch { if ($_.Exception.GetBaseException().Message -notmatch 'system_timezone_mismatch') { throw } }
$opt.expectedTimeZoneCheck=$false
$health.Invoke($null,@($opt,$nic.Name))
try { $health.Invoke($null,@($opt,'missing-test-interface')); throw 'Missing selected adapter accepted' }
catch { if ($_.Exception.GetBaseException().Message -notmatch 'dedicated_adapter_down') { throw } }
$config=$asm.GetType('ClaudeGuard.TransparentConfig')
$update=$asm.GetType('ClaudeGuard.DesktopUpdate')
$apply=$asm.GetType('ClaudeGuard.CodexPackage').GetMethod('ApplyInventory',$static)
$parse=$config.GetMethod('Parse',$static)
$rules=$asm.GetType('ClaudeGuard.TransparentDesktop').GetMethod('Rules',$static)
$strict=$asm.GetType('ClaudeGuard.StrictJson').GetMethod('Parse',$static)
$repair=$update.GetMethod('RepairLocks',$static)
$base=[Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$raw=Get-Content (Join-Path $root 'docs\transparent.example.json') -Raw|ConvertFrom-Json
$raw.desktop="$base\WindowsApps\Claude_20.3155.2.0_x64__pzs8sxrjxfjjc\app\Claude.exe"
$raw.expectedExitIP='1.1.1.1'
$raw.node.server='8.8.8.8'
$codex="$base\WindowsApps\OpenAI.Codex_26.1218.6710.0_x64__2p2nqsd0c76g0\app"
$code="$local\Claude-Data\claude_pzs8sxrjxfjjc\claude-code\2.1.358\30b9c0b19dc4\claude.exe"
$extra=[string[]]@("$codex\ChatGPT.exe","$codex\resources\codex.exe","$codex\Codex.exe",$code)
function New-SampleConfig { $parse.Invoke($null,@([string]($raw|ConvertTo-Json -Depth 8))) }
foreach($mask in 0,1,2,3) {
    $cfg=New-SampleConfig
    $paths=@()
    if($mask -band 1){$paths+=$extra[0..2]}
    if($mask -band 2){$paths+=$code}
    $apply.Invoke($null,@($cfg,[string[]]$paths))
    if($config.GetProperty('ProtectCodex',$inst).GetValue($cfg,$null) -ne [bool]($mask -band 1)){throw 'Codex detection failed'}
    if($config.GetProperty('ProtectClaudeCode',$inst).GetValue($cfg,$null) -ne [bool]($mask -band 2)){throw 'Code detection failed'}
    $mihomo=$config.GetProperty('MihomoJson',$inst).GetValue($cfg,$null)|ConvertFrom-Json
    if([bool]$mihomo.'mixed-port' -ne $true){throw 'Listener mismatch'}
}
$initial=$update.GetMethod('InitialScript',$static).Invoke($null,@($cfg))
$parseErrors=$null
$null=[Management.Automation.Language.Parser]::ParseInput($initial,[ref]$null,[ref]$parseErrors)
if($parseErrors -or [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($initial)).Length -gt 30800){throw 'Invalid initial policy script'}
if(!$initial.Contains('Test-Path -LiteralPath $file') -or !$initial.Contains('[IO.File]::Move($tmp,$file)') -or
   $initial.Contains('Stop-Service') -or $initial.Contains('REPLACE_LOCALLY') -or
   $initial.IndexOf('New-NetFirewallRule') -lt 0 -or $initial.IndexOf('New-NetFirewallRule') -gt $initial.IndexOf('[IO.File]::Move')){throw 'Unsafe provisioning'}
$json=$rules.Invoke($null,@($cfg))
$bytes=[Text.Encoding]::UTF8.GetBytes($json)
$scriptText=$update.GetMethod('RecoveryScript',$static).Invoke($null,@($cfg,$bytes))
$parseErrors=$null
$null=[Management.Automation.Language.Parser]::ParseInput($scriptText,[ref]$null,[ref]$parseErrors)
if($parseErrors -or $scriptText -match 'Stop-Service|WriteAllBytes|New-NetFirewallRule|REPLACE_LOCALLY' -or
    !$scriptText.Contains('Get-FileHash') -or !$scriptText.Contains('Start-Service ProxiFyreService') -or
    !$scriptText.Contains('WaitForStatus') -or [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($scriptText)).Length -gt 30800){throw 'Unsafe recovery script'}
$finish=$update.GetMethod('FinishRecovery',$static)
$tempRoot=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$null=[IO.Directory]::CreateDirectory($tempRoot)
$file=Join-Path $tempRoot 'policy.json'
$marker=Join-Path $tempRoot 'ClaudeGuard.initial'
try {
    [IO.File]::WriteAllText($marker,'')
    [IO.File]::WriteAllText($file,'{}')
    try {$finish.Invoke($null,@([string]$file,[string]$marker,$bytes));throw 'Changed policy accepted'}
    catch {if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
    if(!(Test-Path $marker) -or [IO.File]::ReadAllText($file) -ne '{}'){throw 'Foreign policy or marker changed'}
    [IO.File]::WriteAllBytes($file,$bytes)
    $finish.Invoke($null,@([string]$file,[string]$marker,$bytes))
    if((Test-Path $marker) -or [IO.File]::ReadAllText($file) -ne $json){throw 'Recovery commit failed'}
} finally {
    [IO.File]::Delete($file);[IO.File]::Delete($marker);[IO.Directory]::Delete($tempRoot)
}
function Test-OwnedPolicy([string]$text) {
    $policy=$strict.Invoke($null,@($text))
    $update.GetMethod('Owned',$static).Invoke($null,@($cfg,$policy))
}
if(!(Test-OwnedPolicy $json.Replace('20.3155.2.0','20.3155.1.0').Replace('26.1218.6710.0','26.1218.6700.0'))){throw 'Older policy rejected'}
if(Test-OwnedPolicy $json.Replace('20.3155.2.0','20.3155.3.0')){throw 'Downgrade allowed'}
$oldPolicy=ConvertFrom-Json $json
if ($oldPolicy.excludes.Count -ne 1 -or $oldPolicy.excludes[0] -cne [IO.Path]::GetFullPath($raw.core)) {throw 'Dedicated core must have a path-specific exclusion'}
$oldPolicy.excludes=@()
if (!(Test-OwnedPolicy ($oldPolicy|ConvertTo-Json -Depth 8))) {throw 'Legacy empty exclusions rejected'}
$oldPolicy.excludes=@('mihomo.exe')
if (Test-OwnedPolicy ($oldPolicy|ConvertTo-Json -Depth 8)) {throw 'Broad exclusion accepted'}
$oldPolicy.excludes=@($raw.core,'cmd.exe')
if (Test-OwnedPolicy ($oldPolicy|ConvertTo-Json -Depth 8)) {throw 'Additional exclusion accepted'}
if(Test-OwnedPolicy $json.Replace('ChatGPT.exe','Other.exe')){throw 'Foreign policy allowed'}
if (!(Test-OwnedPolicy ($json -replace '127\.0\.0\.1:\d+', '127.0.0.1:23456'))) {throw 'Valid local port migration rejected'}
if (Test-OwnedPolicy ($json -replace '127\.0\.0\.1:\d+', '127.0.0.1:65536')) {throw 'Invalid local port accepted'}
if(Test-OwnedPolicy $json.Replace('127.0.0.1','127.0.0.2')){throw 'Endpoint mismatch allowed'}
$raw|Add-Member -NotePropertyName protectCodex -NotePropertyValue $false
$raw|Add-Member -NotePropertyName protectClaudeCode -NotePropertyValue $false
$cfg=New-SampleConfig
$apply.Invoke($null,@($cfg,[string[]]@()))
if($config.GetProperty('HasExtras',$inst).GetValue($cfg,$null)){throw 'Opt-out ignored'}

$dir=[IO.Directory]::CreateDirectory([IO.Path]::Combine([IO.Path]::GetTempPath(),[guid]::NewGuid().ToString('N'))).FullName
$raw.desktop="$dir\Claude.exe"
try {
    [IO.File]::WriteAllText($raw.desktop,'')
    $cfg=New-SampleConfig
    $script:locks=[string[]]@("$dir\old\Claude.exe")
    $script:writes=0
    $read=[Func[string[]]]{return ,$script:locks}
    $install=[Action]{$script:writes++;$script:locks+=[string]$raw.desktop}
    if(!$repair.Invoke($null,@($cfg,$read,$install))){throw 'New installation not repaired'}
    if($repair.Invoke($null,@($cfg,$read,$install)) -or $script:writes -ne 1){throw 'Unnecessary UAC request'}
    $script:locks=[string[]]@()
    try {$repair.Invoke($null,@($cfg,$read,[Action]{}));throw 'Partial install accepted'}
    catch {if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
    try {$repair.Invoke($null,@($cfg,[Func[string[]]]{throw 'read failed'},$install));throw 'Read failure ignored'}
    catch {if($_.Exception.GetBaseException().Message -notlike '*read failed*'){throw}}
    if($script:writes -ne 1){throw 'Read failure triggered writes'}
} finally {[IO.File]::Delete($raw.desktop);[IO.Directory]::Delete($dir)}
Write-Host 'Startup defaults, explicit opt-out, version alignment, missing lock repair and safe failure passed'
