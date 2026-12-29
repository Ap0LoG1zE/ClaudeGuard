#requires -Version 7.0
param([switch]$StageOnly,[switch]$Offline)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
Set-Location $root
$cache="$root\dist\setup-tools"
New-Item -ItemType Directory -Force $cache | Out-Null
function Get-VerifiedFile($name,$url,$digest) {
    $file=Join-Path $cache $name
    if (!(Test-Path -LiteralPath $file)) {
        & curl.exe -fsSL --retry 3 --proto '=https' --proto-redir '=https' -o "$file.part" $url
        if($LASTEXITCODE){throw "Download failed: $name"}
        Move-Item -LiteralPath "$file.part" -Destination $file -Force
    }
    if((Get-FileHash -LiteralPath $file).Hash -ne $digest){throw "Invalid SHA256: $name"}
}
Get-VerifiedFile tools.zip 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'
Get-VerifiedFile zh.isl 'https://raw.githubusercontent.com/jrsoftware/issrc/is-6_7_3/Files/Languages/Unofficial/ChineseSimplified.isl' '7D544B9BB1D142CFA11F2E5D3CC8ABE2E55F8E066C5124E3772675AA236E1278'
Get-VerifiedFile python.zip 'https://www.python.org/ftp/python/3.14.6/python-3.14.6-embed-amd64.zip' 'DF901E84A896FF1EE720AD03377E0C8D8C2244FDA79808AEEAFF6316DF1CB75C'
$defines=@()
if($Offline){
    Get-VerifiedFile mihomo.zip 'https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-amd64-v1-v1.19.36.zip' 'A8D1ED596CF647BCC6075A4B277C75B5A11335E4C8D894EFC3D663C412F99DA1'
    Get-VerifiedFile prox.exe 'https://github.com/wiresock/proxifyre/releases/download/v2.13.1/ProxiFyre-2.13.1-win-x64-setup.exe' '95E27F766E74686F3787760A3E668534F399DBA19E3DB8E1375AAA8A3BA99C7B'
    $defines+='/DOffline'
}
$stage="$root\dist\setup-stage"
if(Test-Path -LiteralPath $stage){throw "Use an empty staging folder. Existing build: $stage"}
New-Item -ItemType Directory $stage | Out-Null
Expand-Archive "$cache\tools.zip" "$stage\compiler"
Expand-Archive "$cache\python.zip" "$stage\Cleaner"
foreach($exe in 'compiler\tools\ISCC.exe','compiler\tools\ISCmplr.dll','Cleaner\python.exe'){
    if((Get-AuthenticodeSignature "$stage\$exe").Status -ne 'Valid'){throw "Signature: $exe"}
}
$wheels="$cache\wheels"
python -m pip download --only-binary=:all: --platform win_amd64 --implementation cp --python-version 3.14 --abi cp314 --require-hashes --no-deps --dest $wheels -r installer/wheels.lock
if($LASTEXITCODE){throw 'Wheel fetch failed'}
foreach($line in Get-Content installer/wheels.lock){
    $hash=$line.Split(':')[-1]
    $wheel=Get-ChildItem "$wheels\*.whl"|Where-Object {(Get-FileHash $_).Hash -eq $hash}|Select-Object -First 1
    if(!$wheel){throw "Missing wheel: $line"}
    [IO.Compression.ZipFile]::ExtractToDirectory($wheel.FullName,"$stage\Cleaner")
}
Copy-Item src/sanitize_uploads.py "$stage\Cleaner"
Copy-Item src/claudeguard_sanitize "$stage\Cleaner" -Recurse -Exclude '*.pyc','__pycache__'
& "$stage\Cleaner\python.exe" -B "$stage\Cleaner\sanitize_uploads.py" --help | Out-Null
if($LASTEXITCODE){throw 'Cleaner smoke test failed'}
foreach($item in 'assets','scripts','src','tests','docs','config.example.json'){
    Copy-Item $item $stage -Recurse -Exclude '*.pyc','__pycache__'
}
& pwsh -NoProfile -File "$stage\scripts\build.ps1"
if($LASTEXITCODE -or !(Test-Path "$stage\bin\ClaudeGuard.exe")){throw 'Guard build failed'}
$refs='System.Core','System.Drawing','System.Windows.Forms','System.Web.Extensions','System.Management','Microsoft.CSharp','System.IO.Compression','System.IO.Compression.FileSystem' | ForEach-Object {"/reference:$_.dll"}
$sources=Get-ChildItem src/guard/*.cs | ForEach-Object FullName
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:Prepare /optimize+ /codepage:65001 "/out:$stage\Prepare.exe" @refs @sources "$root\installer\Prepare.cs"
if($LASTEXITCODE){throw 'Helper build failed'}
New-Item -ItemType File "$stage\empty" | Out-Null
if(!$StageOnly){
    & "$stage\compiler\tools\ISCC.exe" /Qp @defines installer/ClaudeGuard.iss
    if($LASTEXITCODE){throw 'Setup build failed'}
}
