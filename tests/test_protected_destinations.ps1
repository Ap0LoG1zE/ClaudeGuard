$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'bin\ClaudeGuard.exe'))
$cfgType = $asm.GetType('ClaudeGuard.TransparentConfig')
$parse = $cfgType.GetMethod('Parse',[Reflection.BindingFlags]'NonPublic,Static')
$raw = Get-Content (Join-Path $root 'docs\transparent.example.json') -Raw | ConvertFrom-Json
$raw.expectedExitIP = '1.1.1.1'
$raw.node.server = '8.8.8.8'
$domains = 'claude.ai anthropic.com claude.com claudeusercontent.com claude.app claudemcpcontent.com clau.de intercom.io intercomcdn.com intercomassets.com intercom-messenger.com us5.datadoghq.com browser-intake-us5-datadoghq.com r.stripe.com us.sentry.io siftscience.com fcmtoken.googleapis.com claudemcpclient.com servd-anthropic-website.b-cdn.net anthropic.auth0.com anthropic-com.ghost.io anthropic.com.cdn.cloudflare.net claude.dev claude.site claudeacademy.com claude.new ant.dev anthropic.team antspace.dev chatbotclaude.com claudepages.dev claudestudio.com hcaptcha.com challenges.cloudflare.com withpersona.com yoti.com statsigapi.net usefathom.com chatgpt.com openai.com oaistatic.com oaiusercontent.com oaistatsig.com ct.sendgrid.net'.Split(' ')
$hosts = 'cdn.openaimerge.com cdn.workos.com forwarder.workos.com frontend-apps-multi-region.workos.com humb.apple.com images.workoscdn.com js.stripe.com o207216.ingest.sentry.io o33249.ingest.sentry.io rum.browser-intake-datadoghq.com setup.workos.com workos.imgix.net'.Split(' ')
$ranges = '34.8.0.0/16 160.79.104.0/21 153.61.208.0/20 153.61.224.0/22'.Split(' ')
$expected = @('IP-CIDR6,::/0,REJECT,no-resolve')
$expected += @($domains | ForEach-Object { "DOMAIN-SUFFIX,$_,PINNED" })
$expected += @($hosts | ForEach-Object { "DOMAIN,$_,PINNED" })
$expected += @($ranges | ForEach-Object { "IP-CIDR,$_,PINNED,no-resolve" })
$expected += 'MATCH,PINNED'
foreach ($optIn in $false,$true) {
    if ($optIn) {
        $raw | Add-Member -NotePropertyName protectCodex -NotePropertyValue $true
        $raw | Add-Member -NotePropertyName protectClaudeCode -NotePropertyValue $true
    }
    $cfg = $parse.Invoke($null,@([string]($raw | ConvertTo-Json -Depth 8)))
    $json = $cfgType.GetProperty('MihomoJson',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($cfg,$null)
    $core = $json | ConvertFrom-Json
    if (($core.rules -join '|') -cne ($expected -join '|')) { throw 'Wrong destination rules or fallback' }
    if ($core.proxies.Count -ne 1 -or $core.proxies[0].name -cne 'PINNED') { throw 'Invalid proxy target' }
    if ($core.ipv6 -ne $false -or $core.dns.ipv6 -ne $false) { throw 'IPv6 must be explicitly disabled' }
    if ($core.tun.enable -or $core.'allow-lan' -or $core.'bind-address' -ne '127.0.0.1') { throw 'Scope expanded' }
}
Write-Host "Both proxy modes: $($domains.Count) suffixes, $($hosts.Count) exact hosts, $($ranges.Count) ranges and mandatory catch-all passed"
