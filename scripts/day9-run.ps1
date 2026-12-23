# SignalDesk Day 9: YouTube Shorts publishing. Build, migration, stack, tests, web, then a YouTube check:
# is the channel connected, and where does the newest pack's Short stand. Nothing is uploaded by this script.
# Run from the repo root:  powershell -ExecutionPolicy Bypass -File .\scripts\day9-run.ps1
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
    Write-Host '==================== Day 9 summary ====================' -ForegroundColor Cyan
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

Step '2. Migration Day9YouTube' {
    $added = @()
    foreach ($name in @('Day9YouTube')) {
        $existing = Get-ChildItem 'src/SignalDesk.Infrastructure/Persistence/Migrations' -Filter "*_$name.cs" -ErrorAction SilentlyContinue
        if ($existing) { Write-Host "$name already there."; continue }
        dotnet ef migrations add $name --project src/SignalDesk.Infrastructure --startup-project src/SignalDesk.Api --output-dir Persistence/Migrations
        if ($LASTEXITCODE -ne 0) { throw "dotnet ef migrations add $name failed" }
        $added += $name
    }
    if ($added.Count -gt 0) {
        dotnet build SignalDesk.slnx --no-restore
        if ($LASTEXITCODE -ne 0) { throw 'build after the migration failed' }
        $results['2. Migration Day9YouTube'] = "OK  added $($added -join ', ')"
    }
    else { $results['2. Migration Day9YouTube'] = 'OK (already existed)' }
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

Step '6. YouTube check' {
    $login = Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/auth/login' -ContentType 'application/json' `
        -Body (@{ email = 'owner@signaldesk.test'; password = $script:envVars['SEED_OWNER_PASSWORD'] } | ConvertTo-Json) -TimeoutSec 30
    $h = @{ Authorization = "Bearer $($login.accessToken)" }
    $api = "http://localhost:8092/api/workspaces/$Workspace"
    $ch = Invoke-RestMethod -Uri "$api/channels" -Headers $h -TimeoutSec 30
    $yt = @($ch.channels | Where-Object { $_.channel -eq 'youtube' })[0]
    if (-not $yt) { throw 'the API did not list a YouTube channel (is the new API running?)' }
    if ($yt.connected) {
        $state = "connected as $($yt.accountName), valid until $($yt.expiresAt)"
        if ($yt.expired) { $state = "EXPIRED (reconnect in Settings)" }
    }
    elseif ($yt.canConnect) { $state = 'not connected yet (Settings -> Channels -> Connect YouTube)' }
    else { $state = "can't connect: $($yt.reason)" }
    Write-Host "YouTube channel: $state"
    Write-Host ("Audited: {0}; uploads per 24 h: {1}; Google sign-in lasts {2} days" -f $ch.youTube.audited, $ch.youTube.maxUploadsPerDay, $ch.youTube.refreshTokenDays)
    if (-not $PackId) {
        $list = Invoke-RestMethod -Uri "$api/packs" -Headers $h -TimeoutSec 30
        $first = @($list.packs | Sort-Object createdAt -Descending)[0]
        if (-not $first) { throw "no content pack in '$Workspace' yet." }
        $PackId = $first.id
    }
    $script:packId = $PackId
    $p = Invoke-RestMethod -Uri "$api/packs/$PackId" -Headers $h -TimeoutSec 30
    Write-Host "Pack: $($p.topicTitle)"
    Write-Host "Short:   $($p.video.state) - $($p.video.reason)"
    Write-Host "YouTube: $($p.youTube.state) - $($p.youTube.reason) ($($p.youTube.remaining) of $($p.youTube.maxPerDay) uploads left)"
    if ($p.youTube.url) { Write-Host "Video:   $($p.youTube.url) ($($p.youTube.privacy))" }
    $short = 'not connected'
    if ($yt.connected) { $short = 'connected' }
    $results['6. YouTube check'] = "OK  channel $short; this pack: $($p.youTube.state)"
    $global:LASTEXITCODE = 0
}

Show-Summary
Write-Host ''
Write-Host 'Next (guide day-09.md):' -ForegroundColor Green
Write-Host '  1. cd web; npm run dev  ->  http://localhost:5176/settings  ->  Channels -> Connect YouTube' -ForegroundColor Green
Write-Host "  2. Studio: http://localhost:5176/studio?pack=$($script:packId)  ->  Approve the Short -> Upload to YouTube" -ForegroundColor Green
Write-Host '  3. YouTube Studio: check title, tags, thumbnail and AI label, then Visibility -> Public and Check status in SignalDesk.' -ForegroundColor Green
