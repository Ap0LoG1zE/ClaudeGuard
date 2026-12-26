# One-off local hardening script. It changes the system timezone to Pacific
# Standard Time, disables IPv6 bindings, and other machine-specific settings.
# Do not run it on another computer unless you explicitly want those changes.
$ErrorActionPreference = 'Continue'
$log = Join-Path $env:TEMP 'claude-guard-harden.log'
$lines = New-Object System.Collections.Generic.List[string]
function Log([string]$s) { $lines.Add($s) }
try {
  Set-TimeZone -Id 'Pacific Standard Time' -ErrorAction Stop
  Log "TIMEZONE_SET=OK"
} catch { Log "TIMEZONE_SET=ERR $($_.Exception.Message)" }
try {
  Set-Service -Name tzautoupdate -StartupType Disabled -ErrorAction Stop
  Log "TZAUTOUPDATE_DISABLE=OK"
} catch { Log "TZAUTOUPDATE_DISABLE=ERR $($_.Exception.Message)" }
try {
  New-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\tzautoupdate' -Name Start -Value 4 -PropertyType DWord -Force | Out-Null
  Stop-Service -Name tzautoupdate -Force -ErrorAction SilentlyContinue
  Log "TZAUTOUPDATE_START=4"
} catch { Log "TZAUTOUPDATE_START_ERR $($_.Exception.Message)" }
try {
  New-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\TimeZoneInformation' -Name DynamicDaylightTimeDisabled -Value 0 -PropertyType DWord -Force | Out-Null
  Log "DST_AUTO=ON"
} catch { Log "DST_AUTO_ERR $($_.Exception.Message)" }
try {
  $p = 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters'
  if (-not (Test-Path $p)) { New-Item -Path $p -Force | Out-Null }
  New-ItemProperty -Path $p -Name DisabledComponents -Value ([int]-1) -PropertyType DWord -Force | Out-Null
  Log "IPV6_DISABLED_COMPONENTS=0xFFFFFFFF"
} catch { Log "IPV6_REG_ERR $($_.Exception.Message)" }
try {
  & netsh.exe interface teredo set state disabled | Out-Null
  Log "TEREDO_DISABLE_EXIT=$LASTEXITCODE"
} catch { Log "TEREDO_DISABLE_ERR $($_.Exception.Message)" }
$adapters = Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue | Where-Object { $_.Name -notmatch 'Loopback' -and $_.InterfaceDescription -notmatch 'Loopback' }
foreach ($a in $adapters) {
  try {
    $b = Get-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue
    if ($b -and $b.Enabled) {
      Disable-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6 -Confirm:$false -ErrorAction Stop
      Log "IPV6_BINDING_DISABLED=$($a.Name)"
    }
  } catch { Log "IPV6_BINDING_ERR=$($a.Name) :: $($_.Exception.Message)" }
}
Start-Sleep -Seconds 1
$tz = Get-TimeZone
Log "TIMEZONE_NOW=$($tz.Id)"
Log "TZAUTOUPDATE_NOW=$((Get-Service tzautoupdate).StartType)"
Log "UTC_NOW=$((Get-Date).ToString('o'))"
$v6global = Get-NetIPAddress -AddressFamily IPv6 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -notmatch '^(fe80:|::1$)' }
Log "IPV6_GLOBAL_COUNT=$(@($v6global).Count)"
$v6route = Get-NetRoute -AddressFamily IPv6 -DestinationPrefix '::/0' -ErrorAction SilentlyContinue
Log "IPV6_DEFAULT_ROUTE_COUNT=$(@($v6route).Count)"
[IO.File]::WriteAllLines($log, $lines, (New-Object Text.UTF8Encoding($false)))
