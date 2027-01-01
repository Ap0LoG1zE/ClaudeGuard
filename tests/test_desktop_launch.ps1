$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$job=$a.GetType('ClaudeGuard.TransparentJob')
$d=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$exe="$d\TestClient.exe"
try {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" "$PSScriptRoot\CodexTestClient.cs"
    if ($LASTEXITCODE) { throw 'Compilation failed' }
    foreach ($name in 'StartCodex','StartClaude','StartAntigravity') {
        foreach ($value in $null,'http://127.0.0.1:7897') {
            $env:ALL_PROXY=$env:HTTPS_PROXY=$env:HTTP_PROXY=$value
            $env:NO_PROXY='*'
            # The registered MSIX alias is covered separately in test_codex_identity.
            $p=if ($name -ne 'StartClaude') {
                $arg=$job.GetMethod(($name.Substring(5)+'Argument'),$flags).Invoke($null,@(21981))
                $job.GetMethod('StartWithProxy',$flags).Invoke($null,@($exe,$arg,$d,21981))
            } else { $job.GetMethod($name,$flags).Invoke($null,@($exe,21981)) }
            try {
                if (!$p.WaitForExit(6000) -or $p.ExitCode) { throw "$name failed: $($p.ExitCode)" }
                if ($env:HTTPS_PROXY -ne $value) { throw 'Parent environment changed' }
            } finally { $p.Dispose() }
        }
    }
    'Three explicit GUI launches passed with conflicting and unset proxy environments'
} finally {
    [IO.File]::Delete($exe)
    [IO.Directory]::Delete($d)
}
