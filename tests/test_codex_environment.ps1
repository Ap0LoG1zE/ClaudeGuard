# Run in Windows PowerShell. No actual user configuration or clients are used.
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$s=[Reflection.BindingFlags]'Static,NonPublic'
$i=[Reflection.BindingFlags]'Instance,NonPublic'
$type=$a.GetType('ClaudeGuard.CodexEnvironment')
$patch=$type.GetMethod('Patch',$s)
$update=$type.GetMethod('Update',$s)
$td=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$env:CODEX_HOME="$td\codex"
$env:CLAUDE_CONFIG_DIR="$td\claude"
$env:LOCALAPPDATA=$td
$base=$a.GetType('ClaudeGuard.TransparentDesktop').GetField('Root',$s).GetValue($null)
if(!$base.StartsWith($td+'\')){throw 'Unisolated settings'}
[void][IO.Directory]::CreateDirectory($base)
$path="$env:CODEX_HOME\config.toml"
$claude="$env:CLAUDE_CONFIG_DIR\settings.json"
$cfgType=$a.GetType('ClaudeGuard.TransparentConfig')
$sample=Get-Content "$PSScriptRoot\..\docs\transparent.example.json" -Raw|ConvertFrom-Json
$sample.node.server='8.8.8.8'
$sample.expectedExitIP='1.1.1.1'
$sync=$a.GetType('ClaudeGuard.AppProxy').GetMethod('Sync',$s)
function Invoke-Sync([int]$port){
    $sample.port=$port
    $cfg=$cfgType.GetMethod('Parse',$s).Invoke($null,@([string]($sample|ConvertTo-Json -Depth 8)))
    foreach($name in 'ProtectCodex','ProtectClaudeCode'){$cfgType.GetProperty($name,$i).SetValue($cfg,$true,$null)}
    $sync.Invoke($null,@($cfg))
}
try{
    Invoke-Sync 19981
    if(!(Test-Path $path) -or !(Test-Path $claude)){throw 'Missing user settings'}
    $original="[shell_environment_policy]`ninherit = 'core'`n[shell_environment_policy.set]`nOTHER = 'a,b'`nhttps_proxy = 'old' # saved`nALL_PROXY = 'old'`n[desktop]`nkey = 'untouched'`n"
    [IO.File]::WriteAllText($path,$original)
    $sample.desktop='C:\Apps\Updated\Claude.exe'
    Invoke-Sync 20102
    $text=[IO.File]::ReadAllText($path)
    foreach($item in "OTHER = 'a,b'","key = 'untouched'",'# saved','HTTP_PROXY = "http://127.0.0.1:20102"','HTTPS_PROXY = "http://127.0.0.1:20102"','NO_PROXY = "localhost,127.0.0.1,::1"'){
        if(!$text.Contains($item)){throw "Missing $item"}
    }
    if($text.Contains('old') -or [IO.File]::ReadAllText("$path.before-claudeguard.bak") -ne $original){throw 'Merge/backup error'}
    if((Get-Content $claude -Raw|ConvertFrom-Json).env.HTTP_PROXY -ne 'http://127.0.0.1:20102'){throw 'Claude drift'}
    $time=[IO.File]::GetLastWriteTimeUtc($path)
    Invoke-Sync 20102
    if($time -ne [IO.File]::GetLastWriteTimeUtc($path)){throw 'Unnecessary rewrite'}
    $inline="[shell_environment_policy]`nset = { EXISTING = 'a,b', http_proxy = 'old' } # keep"
    $next=$patch.Invoke($null,@($inline,20102))
    if(!$next.Contains("EXISTING = 'a,b'") -or !$next.Contains('# keep') -or $next.Contains('old') -or $next -ne $patch.Invoke($null,@($next,20102))){throw 'Inline table error'}
    foreach($quotes in '"""',"'''"){
        $prompt='developer_instructions = '+$quotes+"`n[shell_environment_policy.set]`nHTTP_PROXY = 'literal'`n# text`n"+$quotes+"`n"
        $next=$patch.Invoke($null,@(($prompt+$original),20102))
        if(!$next.StartsWith($prompt) -or !$next.Contains('http://127.0.0.1:20102') -or $next -ne $patch.Invoke($null,@($next,20102))){throw 'Multiline prompt changed'}
    }
    $bad="shell_environment_policy.set.PATH='x'"
    [IO.File]::WriteAllText($path,$bad)
    try{$update.Invoke($null,@($path,20202));throw 'Unsupported form accepted'}catch{if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
    if([IO.File]::ReadAllText($path) -ne $bad){throw 'Unsafe rewrite'}
    'Both user configs, app refresh, port change, unrelated keys, backup, inline, no-op and unsupported forms passed'
}finally{
    foreach($f in $path,$claude,"$path.before-claudeguard.bak","$claude.before-claudeguard.bak","$base\app-env.json"){[IO.File]::Delete($f)}
}
