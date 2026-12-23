# SignalDesk Day 10 (Part A): Instagram Reels, the scheduler and the calendar. Build, migration, stack, tests, web,
# then an Instagram check: is the token in .env good, is Instagram connected, the publishing limit, where the newest
# pack's Reel stands, and this week's calendar. Nothing is published by this script.
# Run from the repo root:  powershell -ExecutionPolicy Bypass -File .\scripts\day10-run.ps1
#   -PackId <id>     use this pack instead of the newest one in the workspace
#   -Workspace <s>   narasimha-sn (default), dhruvika or kodu-labs
#   -SkipBuild       skip steps 1-5 (build, migration, Docker, tests, web): use it while npm run dev is running

param(
    [string]$PackId = '',
    [string]$Workspace = 'narasimha-sn',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
New-Item -ItemType Directory -Force -Path '.local' | Out-Null
$results = [ordered]@{}
$utf8 = New-Object Text.UTF8Encoding $false

function Show-Summary {
    Write-Host ''
    Write-Host '==================== Day 10 summary ===================' -ForegroundColor Cyan
    foreach ($k in $results.Keys) {
        $v = $results[$k]
        $color = 'Green'
        if ($v -like 'FAIL*') { $color = 'Red' } elseif ($v -like 'SKIP*' -or $v -like 'WARN*') { $color = 'Yellow' }
        Write-Host ('{0,-34} {1}' -f $k, $v) -ForegroundColor $color
    }
    Write-Host '========================================================' -ForegroundColor Cyan
}

function Step([string]$name, [scriptblock]$action) {
    Write-Host ''
    Write-Host ">>> $name" -ForegroundColor Cyan
    try {
        & $action
        if ($LASTEXITCODE -ne $null -and $LASTEXITCODE -ne 0) { throw "exit code $LASTEXITCODE" }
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

function Write-Utf8([string]$path, [string]$text) { [IO.File]::WriteAllText((Join-Path $root $path), $text, $utf8) }

# --- .env ---
Step '0. .env and base clips' {
    if (-not (Test-Path '.env')) { throw '.env is missing (Day 1 Step 14).' }
    $script:envVars = Read-Env
    foreach ($name in 'POSTGRES_PASSWORD', 'JWT_SIGNING_KEY', 'SEED_OWNER_PASSWORD') {
        if (-not $script:envVars[$name]) { throw "$name is empty in .env" }
    }
    $notes = @()
    if (-not $script:envVars['ELEVENLABS_API_KEY']) { $notes += 'ELEVENLABS_API_KEY empty: rendering stays off' }
    foreach ($name in 'GOOGLE_CLIENT_ID', 'GOOGLE_CLIENT_SECRET') {
        if (-not $script:envVars[$name]) { $notes += "$name empty: YouTube can't be connected" }
    }
    foreach ($name in 'INSTAGRAM_ACCESS_TOKEN', 'INSTAGRAM_USER_ID') {
        if (-not $script:envVars[$name]) { $notes += "$name empty: Instagram can't be connected" }
    }
    if ($script:envVars['SCHEDULER_ENABLED'] -eq 'false') { $notes += 'SCHEDULER_ENABLED=false: scheduled posts and Publish now will wait' }
    foreach ($name in 'R2_ACCOUNT_ID', 'R2_ACCESS_KEY_ID', 'R2_SECRET_ACCESS_KEY', 'R2_PUBLIC_BASE_URL') {
        if (-not $script:envVars[$name]) { $notes += "$name empty: renders can't be stored" }
    }
    New-Item -ItemType Directory -Force -Path '.local/music', '.local/shorts' | Out-Null
    $music = @(Get-ChildItem '.local/music' -Filter '*.mp3' -ErrorAction SilentlyContinue)
    if ($music.Count -eq 0) { $notes += 'no .mp3 in .local\music: Shorts have no music bed' }
    else { Write-Host ("Music: " + (($music | ForEach-Object { $_.Name }) -join ', ')) }
    $clips = @(Get-ChildItem '.local/base-clips' -Filter '*.mp4' -ErrorAction SilentlyContinue)
    if ($clips.Count -eq 0) { $notes += 'no .mp4 in .local\base-clips: Narasimha SN can only render voice' }
    else { Write-Host ("Base clips: " + (($clips | ForEach-Object { $_.Name }) -join ', ')) }
    if ($notes.Count -gt 0) { $results['0. .env and base clips'] = 'WARN ' + ($notes -join '; ') }
    else { $results['0. .env and base clips'] = "OK  keys set, $($clips.Count) base clips, $($music.Count) music tracks" }
    $global:LASTEXITCODE = 0
}

if ($SkipBuild) { $results['1-5. Build, Docker, tests, web'] = 'SKIP (-SkipBuild)' }
else {
Step '1. Restore and build' {
    dotnet restore SignalDesk.slnx
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
    dotnet build SignalDesk.slnx --no-restore
}

Step '2. Migration Day10Schedule' {
    $existing = Get-ChildItem 'src/SignalDesk.Infrastructure/Persistence/Migrations' -Filter '*_Day10Schedule.cs' -ErrorAction SilentlyContinue
    if (-not $existing) { throw 'Day10Schedule migration is missing: copy the Day 10 files again.' }
    $results['2. Migration Day10Schedule'] = 'OK (in the repo; the API applies it on start)'
    $global:LASTEXITCODE = 0
}

Step '3. Docker stack up, API ready, ffmpeg' {
    docker compose up -d --build
    if ($LASTEXITCODE -ne 0) { throw 'docker compose up failed' }
    $ready = $false
    for ($i = 0; $i -lt 60; $i++) {
        try {
            $r = Invoke-WebRequest -UseBasicParsing -Uri 'http://localhost:8092/health/ready' -TimeoutSec 3
            if ($r.StatusCode -eq 200) { $ready = $true; break }
        } catch { Start-Sleep -Seconds 2 }
    }
    if (-not $ready) { throw 'API not ready after 2 minutes. Run: docker logs signaldesk-api-1 --tail 60' }
    # Read all the output first: cutting the pipe early (Select-Object -First) makes docker report a failure.
    $ffOut = @(docker compose exec -T api ffmpeg -hide_banner -version 2>&1)
    $ffCode = $LASTEXITCODE
    $ff = "$($ffOut | Select-Object -First 1)"
    if ($ffCode -ne 0 -or $ff -notmatch 'ffmpeg version') { throw "ffmpeg check failed (exit $ffCode): $ff" }
    $mounted = docker compose exec -T api sh -c 'ls /data/base-clips 2>/dev/null | wc -l'
    $fonts = docker compose exec -T api sh -c 'fc-list | grep -c -i noto'
    Write-Host "ffmpeg: $ff"
    Write-Host "Base clips the API sees: $mounted   Noto fonts: $fonts"
    if ([int]("$fonts".Trim()) -lt 3) { throw 'Noto fonts are missing in the api container (Dockerfile fonts-noto-core)' }
    $results['3. Docker stack up, API ready, ffmpeg'] = "OK  $(("$ff" -split ' ')[0..2] -join ' '); $("$mounted".Trim()) clips; $("$fonts".Trim()) Noto fonts"
    $global:LASTEXITCODE = 0
}

Step '4. Tests' {
    $pw = $script:envVars['POSTGRES_PASSWORD']
    $env:TEST_DB = "Host=localhost;Port=5436;Database=signaldesk_test;Username=signaldesk;Password=$pw;SSL Mode=Disable"
    dotnet test SignalDesk.slnx --no-build | Tee-Object -Variable out
    $exit = $LASTEXITCODE
    $line = $out | Where-Object { "$_" -match '(Passed!|Failed!)' } | Select-Object -Last 1
    if ($exit -ne 0) { throw "tests failed. $line" }
    $results['4. Tests'] = "OK  $line"
}

Step '5. Web: install, lint, build' {
    Push-Location web
    try {
        npm ci
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' }
        npm run lint
        if ($LASTEXITCODE -ne 0) { throw 'lint failed' }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw 'web build failed' }
    }
    finally { Pop-Location }
}

}

Step '6. Instagram check' {
    # The token in .env, straight against Meta (read-only: the account and the publishing limit).
    $t = $script:envVars['INSTAGRAM_ACCESS_TOKEN']
    $ig = $script:envVars['INSTAGRAM_USER_ID']
    $ver = $script:envVars['INSTAGRAM_GRAPH_VERSION']
    if (-not $ver) { $ver = 'v25.0' }
    $tokenNote = 'not checked (token or user id empty)'
    if ($t -and $ig) {
        $hdr = @{ Authorization = "Bearer $t" }
        try {
            $acct = Invoke-RestMethod -Uri "https://graph.facebook.com/$ver/${ig}?fields=id,username,media_count" -Headers $hdr -TimeoutSec 30
            $lim = Invoke-RestMethod -Uri "https://graph.facebook.com/$ver/$ig/content_publishing_limit?fields=quota_usage,config" -Headers $hdr -TimeoutSec 30
            $used = $lim.data[0].quota_usage
            $total = $lim.data[0].config.quota_total
            $tokenNote = "token OK: @$($acct.username), $($acct.media_count) posts, $used of $total API posts in 24 h"
        }
        catch { $tokenNote = "token check FAILED: $($_.Exception.Message)" }
    }
    Write-Host "Meta: $tokenNote"

    $login = Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/auth/login' -ContentType 'application/json' `
        -Body (@{ email = 'owner@signaldesk.test'; password = $script:envVars['SEED_OWNER_PASSWORD'] } | ConvertTo-Json) -TimeoutSec 30
    $h = @{ Authorization = "Bearer $($login.accessToken)" }
    $api = "http://localhost:8092/api/workspaces/$Workspace"
    $ch = Invoke-RestMethod -Uri "$api/channels" -Headers $h -TimeoutSec 30
    $c = @($ch.channels | Where-Object { $_.channel -eq 'instagram' })[0]
    if (-not $c) { throw 'the API did not list an Instagram channel (is the new API running?)' }
    if ($c.connected) { $state = "connected as $($c.accountName)" }
    elseif ($c.canConnect) { $state = 'not connected yet (Settings -> Channels -> Connect Instagram)' }
    else { $state = "can't connect: $($c.reason)" }
    Write-Host "Instagram channel: $state"
    if (-not $PackId) {
        $list = Invoke-RestMethod -Uri "$api/packs" -Headers $h -TimeoutSec 30
        $first = @($list.packs | Sort-Object createdAt -Descending)[0]
        if (-not $first) { throw "no content pack in '$Workspace' yet." }
        $PackId = $first.id
    }
    $script:packId = $PackId
    $p = Invoke-RestMethod -Uri "$api/packs/$PackId" -Headers $h -TimeoutSec 30
    Write-Host "Pack:      $($p.topicTitle)"
    Write-Host "Short:     $($p.video.state) - $($p.video.reason)"
    Write-Host "YouTube:   $($p.youTube.state) - $($p.youTube.reason)"
    Write-Host "Instagram: $($p.instagram.state) - $($p.instagram.reason)"
    if ($p.instagram.url) { Write-Host "Reel:      $($p.instagram.url)" }
    $offset = [int][TimeZoneInfo]::Local.GetUtcOffset([DateTime]::Now).TotalMinutes
    $noon = [DateTime]::Today.AddHours(12).ToUniversalTime().ToString('o')
    $cal = Invoke-RestMethod -Uri "$api/calendar?week=$([uri]::EscapeDataString($noon))&offset=$offset" -Headers $h -TimeoutSec 30
    $waiting = @($cal.items | Where-Object { $_.status -eq 'Scheduled' }).Count
    $done = @($cal.items | Where-Object { $_.status -eq 'Done' }).Count
    Write-Host "Calendar this week: $waiting scheduled, $done published"
    $short = 'not connected'
    if ($c.connected) { $short = 'connected' }
    $results['6. Instagram check'] = "OK  $short; this pack: $($p.instagram.state); week: $waiting scheduled, $done published"
    if ($tokenNote -like '*FAILED*') { $results['6. Instagram check'] = "WARN $tokenNote" }
    $global:LASTEXITCODE = 0
}

Show-Summary
Write-Host ''
Write-Host 'Next (guide day-10.md):' -ForegroundColor Green
Write-Host '  1. cd web; npm run dev  ->  http://localhost:5176/settings  ->  Channels -> Connect Instagram' -ForegroundColor Green
Write-Host "  2. Studio: http://localhost:5176/studio?pack=$($script:packId)  ->  Instagram row -> Publish now (Reels are public)" -ForegroundColor Green
Write-Host '  3. Calendar: http://localhost:5176/calendar' -ForegroundColor Green
