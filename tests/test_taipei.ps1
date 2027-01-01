# Synthetic reports only. No changes to the Windows time zone or runtime settings.
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom("$(Split-Path $PSScriptRoot)\bin\ClaudeGuard.exe")
$validate=$a.GetType('ClaudeGuard.TransparentEnvironment').GetMethod('ValidateFingerprint',[Reflection.BindingFlags]'Static,NonPublic')
$config=[ClaudeGuard.GuardConfig]::new()
$report=[ClaudeGuard.FingerprintReport]::new()
$report.available=$true
$signals=@{}
foreach($id in 'timezone','timezoneOffset','language','intlLocale','webrtcLeak'){
    $signal=[ClaudeGuard.FingerprintSignal]::new()
    $signal.id=$id
    $signals[$id]=$signal
    $report.signals.Add($signal)
}
$signals.webrtcLeak.verified=$true
$signals.webrtcLeak.state=[ClaudeGuard.FingerprintChecker]::WebRtcClean
function Assert-Result($name,$expected){
    $passed=$true
    try { $validate.Invoke($null,@($config,$report)) }
    catch {
        if ($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]) { throw }
        $passed=$false
    }
    if ($passed -ne $expected) { throw "Unexpected result for $name" }
    Write-Host "PASS $name"
}
$signals.timezone.raw='America/Los_Angeles'
$signals.timezoneOffset.raw='UTC-8'
Assert-Result Oregon $true
$signals.timezone.raw='Asia/Taipei'
$signals.timezoneOffset.raw='UTC+8'
$signals.timezoneOffset.score=0.7
$signals.timezoneOffset.contribution=2
$report.total=17
Assert-Result WrongZone $false
$config.expectedTimeZoneId='Taipei Standard Time'
Assert-Result WrongCountry $false
$config.allowedCountries.Add('TW')
Assert-Result MixedCountries $false
$config.allowedCountries.RemoveAt(0)
Assert-Result Taipei $true
if($report.total -ne 17 -or $signals.timezoneOffset.contribution -ne 2){throw 'Score changed'}
$config.expectedTimeZoneCheck=$false
Assert-Result DisabledCheck $false
$config.expectedTimeZoneCheck=$true
$signals.timezone.raw='Asia/Shanghai'
Assert-Result OtherZone $false
$signals.timezone.raw='Asia/Taipei'
$signals.language.score=1
Assert-Result Language $false
$signals.language.score=0
$signals.webrtcLeak.verified=$false
Assert-Result WebRTC $false
$signals.webrtcLeak.verified=$true
$report.band='medium'
Assert-Result OverallRisk $false
