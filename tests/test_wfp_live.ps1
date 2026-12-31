$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$exe="$pwd\dist\LoopbackTest.exe"
$src=(Get-ChildItem src/guard/*.cs).FullName
& $csc /nologo /target:winexe /platform:x64 /main:LoopbackTest /codepage:65001 "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Management.dll @src "$PSScriptRoot\LoopbackTest.cs"
if ($LASTEXITCODE) {throw 'Build failed'}
Set-Content "$exe.log" ''
$p=Start-Process -FilePath $exe -Verb RunAs -WindowStyle Hidden -PassThru
$read=$false
while(!$p.HasExited) {
    $line=Get-Content "$exe.log" -Raw
    if(!$read -and $line -match 'installed (\d+) (\d+)'){
        $port=$Matches[1]
        $control=[Net.Sockets.TcpClient]::new()
        try { $control.Connect([Net.IPAddress]::Loopback,[int]$Matches[2]) } finally { $control.Dispose() }
        $child=Start-Process -FilePath $exe -ArgumentList $port -WindowStyle Hidden -PassThru -Wait
        $read=$child.ExitCode -eq 0
        if($read){'Read verified'}
    }
    Start-Sleep -Milliseconds 200
}
Get-Content "$exe.log"
if($p.ExitCode -ne 0 -or !$read){throw 'Isolation test failed'}
