# SignalDesk Day 10 Part B, last step: go live checks. Run from the repo root once Render and Vercel are up:
#   powershell -ExecutionPolicy Bypass -File .\scripts\day10-golive.ps1
# Points Telegram at the live API (setWebhook with the secret), switches the laptop to development only (no Telegram
# polling, no scheduler, no n8n start), then checks the live API, the live site, headers and the demo login.

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$results = [ordered]@{}
$utf8 = New-Object Text.UTF8Encoding $false
$apiHost = 'https://api.signaldesk.narasimhasn.com'
$webHost = 'https://signaldesk.narasimhasn.com'

function Show-Summary {
    Write-Host ''
    Write-Host '=============== Day 10 go-live summary ===============' -ForegroundColor Cyan
    foreach ($k in $results.Keys) {
        $v = $results[$k]
        $color = 'Green'
        if ($v -like 'FAIL*') { $color = 'Red' } elseif ($v -like 'SKIP*' -or $v -like 'WARN*') { $color = 'Yellow' }
        Write-Host ('{0,-30} {1}' -f $k, $v) -ForegroundColor $color
    }
    Write-Host '======================================================' -ForegroundColor Cyan
}

function Step([string]$name, [scriptblock]$action) {
    Write-Host ''
    Write-Host ">>> $name" -ForegroundColor Cyan
    try {
        & $action
        if (-not $results.Contains($name)) { $results[$name] = 'OK' }
    }
    catch {
        $results[$name] = "FAIL - $($_.Exception.Message)"
        Show-Summary
        Write-Host ''
        Write-Host 'Stopped. Paste the red error above (and this summary) into the chat.' -ForegroundColor Red
        exit 1
    }
}

function Read-Env {
    $vars = @{}
    foreach ($line in Get-Content '.env') {
        if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') { $vars[$Matches[1]] = $Matches[2].Trim("'").Trim('"') }
    }
    return $vars
}

# Replaces NAME=... in .env (adds it if missing).
function Set-Env([string]$name, [string]$value) {
    $lines = [Collections.Generic.List[string]](Get-Content '.env')
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match "^\s*$name\s*=") { $lines[$i] = "$name=$value"; [IO.File]::WriteAllLines((Join-Path $root '.env'), $lines, $utf8); return }
    }
    $lines.Add("$name=$value")
    [IO.File]::WriteAllLines((Join-Path $root '.env'), $lines, $utf8)
}

$envVars = Read-Env

Step '1. Live API' {
    $ok = $false
    for ($i = 0; $i -lt 40; $i++) {
        try { $r = Invoke-WebRequest -UseBasicParsing -Uri "$apiHost/health/ready" -TimeoutSec 20; if ($r.StatusCode -eq 200) { $ok = $true; break } }
        catch { Write-Host '  waiting (a sleeping or deploying server can take a minute)...'; Start-Sleep -Seconds 5 }
    }
    if (-not $ok) { throw "$apiHost/health/ready did not answer 200. Render -> Logs." }
    $results['1. Live API'] = "OK  $apiHost/health/ready 200"
}

Step '2. Telegram webhook' {
    $t = $envVars['TELEGRAM_BOT_TOKEN']
    $s = $envVars['TELEGRAM_WEBHOOK_SECRET']
    if (-not $t -or -not $s) { throw 'TELEGRAM_BOT_TOKEN or TELEGRAM_WEBHOOK_SECRET empty in .env (run day10-deploy-prep.ps1)' }
    $body = @{ url = "$apiHost/api/channels/hooks/telegram"; secret_token = $s; allowed_updates = @('message', 'callback_query'); drop_pending_updates = $false } | ConvertTo-Json
    $r = Invoke-RestMethod -Method Post -Uri "https://api.telegram.org/bot$t/setWebhook" -ContentType 'application/json' -Body $body -TimeoutSec 30
    if (-not $r.ok) { throw "setWebhook refused: $($r.description)" }
    $info = Invoke-RestMethod -Uri "https://api.telegram.org/bot$t/getWebhookInfo" -TimeoutSec 30
    Write-Host "Webhook: $($info.result.url) (pending updates: $($info.result.pending_update_count))"
    if ($info.result.last_error_message) { Write-Host "Last error: $($info.result.last_error_message)" -ForegroundColor Yellow }
    $results['2. Telegram webhook'] = 'OK  Telegram now calls the live API'
}

Step '3. Laptop: development only' {
    # One bot can't both poll and use a webhook, and two schedulers would publish twice.
    Set-Env 'TELEGRAM_UPDATES_MODE' 'webhook'
    Set-Env 'SCHEDULER_ENABLED' 'false'
    docker compose up -d api | Out-Null
    $results['3. Laptop: development only'] = 'OK  local polling and scheduler off. Also deactivate the n8n "Echo morning shift" workflow (localhost:5682)'
}

Step '4. Live site and headers' {
    $r = Invoke-WebRequest -UseBasicParsing -Uri "$webHost/" -TimeoutSec 30
    if ($r.StatusCode -ne 200 -or $r.Content -notmatch 'SignalDesk') { throw "$webHost did not serve the app" }
    $missing = @()
    foreach ($h in 'Content-Security-Policy', 'Strict-Transport-Security', 'X-Content-Type-Options', 'X-Frame-Options', 'Referrer-Policy', 'Permissions-Policy') {
        if (-not $r.Headers[$h]) { $missing += $h }
    }
    $deep = Invoke-WebRequest -UseBasicParsing -Uri "$webHost/calendar" -TimeoutSec 30
    if ($deep.StatusCode -ne 200) { throw '/calendar did not load (SPA rewrite in web/vercel.json)' }
    $pp = Invoke-WebRequest -UseBasicParsing -Uri "$webHost/privacy" -TimeoutSec 30
    if ($missing.Count -gt 0) { $results['4. Live site and headers'] = "WARN missing headers: $($missing -join ', ')" }
    else { $results['4. Live site and headers'] = 'OK  site, /calendar, /privacy; 6 security headers present' }
}

Step '5. Demo login through the site' {
    $pw = $envVars['SEED_DEMO_PASSWORD']
    if (-not $pw) { $results['5. Demo login through the site'] = 'SKIP SEED_DEMO_PASSWORD empty'; return }
    $login = Invoke-RestMethod -Method Post -Uri "$webHost/api/auth/login" -ContentType 'application/json' `
        -Body (@{ email = 'demo@signaldesk.test'; password = $pw } | ConvertTo-Json) -TimeoutSec 60
    $me = Invoke-RestMethod -Uri "$webHost/api/me" -Headers @{ Authorization = "Bearer $($login.accessToken)" } -TimeoutSec 30
    $results['5. Demo login through the site'] = "OK  demo viewer sees $(@($me.workspaces).Count) workspaces"
}

Show-Summary
Write-Host ''
Write-Host 'Next (guide day-10-deploy.md): sign in at https://signaldesk.narasimhasn.com, reconnect LinkedIn, YouTube and Instagram there,' -ForegroundColor Green
Write-Host 'then the 10-minute scheduling test, securityheaders.com, and cron-job.org.' -ForegroundColor Green
