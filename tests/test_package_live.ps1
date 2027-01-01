# Requires the Store build of PowerShell and UAC for the temporary test sublayer.
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
$alias="$env:LOCALAPPDATA\Microsoft\WindowsApps\pwsh.exe"
if(!(Test-Path $alias) -or (Get-AppxPackage Microsoft.PowerShell).PackageFamilyName -ne 'Microsoft.PowerShell_8wekyb3d8bbwe'){throw 'Microsoft Store PowerShell required'}
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$exe="$pwd\dist\PackageTest.exe"
$src=(Get-ChildItem src/guard/*.cs -Exclude LoopbackPolicy.cs).FullName
# Narrow every package condition in this test build to a single source port.
$policy=Get-Content src/guard/LoopbackPolicy.cs -Raw -Encoding utf8
$marker='if (!write) return Matches(key, family, conditions);'
if(!$policy.Contains($marker)){throw 'Cannot scope test filters'}
$scope=@"
if (conditions[0].Field == PackageFamily)
    conditions = conditions.Concat(new[]{new Condition(new Guid("0c1ba1af-5765-453f-af22-a8f791ac775b"),Equal,U16,new IntPtr(PackageTest.Source))}).ToArray();
"@
$policy.Replace($marker,$scope+$marker)|Set-Content dist/ScopedPolicy.cs -Encoding utf8
& $csc /nologo /target:winexe /platform:x64 /main:PackageTest /codepage:65001 "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Management.dll @src "$pwd\dist\ScopedPolicy.cs" "$PSScriptRoot\PackageTest.cs"
if ($LASTEXITCODE) {throw 'Build failed'}
Copy-Item -LiteralPath $exe -Destination ([IO.Path]::ChangeExtension($exe,"alternate.exe")) -Force
Set-Content "$exe.log" ''
$p=Start-Process -FilePath $exe -Verb RunAs -WindowStyle Hidden -PassThru
$last=0
while(!$p.HasExited){
    $line=Get-Content "$exe.log" -Tail 1
    if ($line -match '^case (\d+) (\d+) (\d+) ([\d.:]+) (allow|deny)$' -and $last -ne [int]$Matches[1]){
        $last=[int]$Matches[1]
        $local=[int]$Matches[2]
        $remote=[int]$Matches[3]
        $addr=$Matches[4]
        $expected=$Matches[5]
        $code=@"
if ((Get-Process -Id `$PID).Path -notlike '*\WindowsApps\Microsoft.PowerShell_*') {exit 4}
`$ip=[Net.IPAddress]::Parse('$addr')
`$s=[Net.Sockets.TcpClient]::new(`$ip.AddressFamily)
`$s.Client.Bind([Net.IPEndPoint]::new(`$ip,$local))
try { `$s.Connect(`$ip,$remote);exit 0 } catch {if (`$_.Exception.GetBaseException().NativeErrorCode -eq 10013){exit 3};exit 4}
"@
        & $alias -NoProfile -NonInteractive -Command $code
        $result=$LASTEXITCODE
        "Case $last expected $expected result=$result"
        if(($expected -eq 'allow' -and $result -eq 0) -or ($expected -eq 'deny' -and $result -eq 3)){Set-Content "$exe.ok" "$last" -Encoding ascii}
    }
    Start-Sleep -Milliseconds 100
}
Get-Content "$exe.log"
if($p.ExitCode -ne 0 -or $last -ne 6){throw 'Package isolation test failed'}
