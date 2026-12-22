# SignalDesk Day 6: avatar studio. Build, migration, stack (now with ffmpeg), tests, web, presenter check,
# then (only with -Render) a real render of a pack's Short script: your cloned voice + lip-synced hook and close.
# Run from the repo root:  powershell -ExecutionPolicy Bypass -File .\scripts\day6-run.ps1
#   -Render          also render (spends ElevenLabs credits: about 1 per character + about 135 per second of face video)
#   -PackId <id>     render this pack instead of the newest one in the workspace
#   -Workspace <s>   narasimha-sn (default), dhruvika or kodu-labs
#   -SkipBuild       skip steps 1-5 (build, migration, Docker, tests, web): use it while npm run dev is running
# Nothing here publishes anything. Nothing here prints a key.

param(
    [switch]$Render,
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
    Write-Host '==================== Day 6 summary ====================' -ForegroundColor Cyan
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
    foreach ($name in 'R2_ACCOUNT_ID', 'R2_ACCESS_KEY_ID', 'R2_SECRET_ACCESS_KEY', 'R2_PUBLIC_BASE_URL') {
        if (-not $script:envVars[$name]) { $notes += "$name empty: renders can't be stored" }
    }
    $clips = @(Get-ChildItem '.local/base-clips' -Filter '*.mp4' -ErrorAction SilentlyContinue)
    if ($clips.Count -eq 0) { $notes += 'no .mp4 in .local\base-clips: Narasimha SN can only render voice' }
    else { Write-Host ("Base clips: " + (($clips | ForEach-Object { $_.Name }) -join ', ')) }
    if ($notes.Count -gt 0) { $results['0. .env and base clips'] = 'WARN ' + ($notes -join '; ') }
    else { $results['0. .env and base clips'] = "OK  keys set, $($clips.Count) base clips" }
    $global:LASTEXITCODE = 0
}

if ($SkipBuild) { $results['1-5. Build, Docker, tests, web'] = 'SKIP (-SkipBuild)' }
else {
Step '1. Restore and build' {
    dotnet restore SignalDesk.slnx
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
    dotnet build SignalDesk.slnx --no-restore
}

Step '2. Migration Day6Media' {
    $existing = Get-ChildItem 'src/SignalDesk.Infrastructure/Persistence/Migrations' -Filter '*_Day6Media.cs' -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host 'Day6Media already there.'
        $results['2. Migration Day6Media'] = 'OK (already existed)'
        $global:LASTEXITCODE = 0
    }
    else {
        dotnet ef migrations add Day6Media --project src/SignalDesk.Infrastructure --startup-project src/SignalDesk.Api --output-dir Persistence/Migrations
        if ($LASTEXITCODE -ne 0) { throw 'dotnet ef migrations add Day6Media failed' }
        dotnet build SignalDesk.slnx --no-restore
    }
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
    Write-Host "ffmpeg: $ff"
    Write-Host "Base clips the API sees: $mounted"
    $results['3. Docker stack up, API ready, ffmpeg'] = "OK  $(("$ff" -split ' ')[0..2] -join ' '); $("$mounted".Trim()) clips mounted"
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

Step '6. Presenter and pack' {
    $login = Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/auth/login' -ContentType 'application/json' `
        -Body (@{ email = 'owner@signaldesk.test'; password = $script:envVars['SEED_OWNER_PASSWORD'] } | ConvertTo-Json) -TimeoutSec 30
    $script:h = @{ Authorization = "Bearer $($login.accessToken)" }
    $script:api = "http://localhost:8092/api/workspaces/$Workspace"
    $p = Invoke-RestMethod -Uri "$script:api/presenter" -Headers $script:h -TimeoutSec 30
    Write-Host "Presenter: voice $($p.voiceId) | $($p.avatarEngine) | clips $($p.baseClips -join ', ') | found $($p.availableClips -join ', ')"
    if ($p.problem) { Write-Host "Problem: $($p.problem)" -ForegroundColor Yellow }

    if (-not $PackId) {
        $list = Invoke-RestMethod -Uri "$script:api/packs" -Headers $script:h -TimeoutSec 30
        $first = @($list.packs | Sort-Object createdAt -Descending)[0]
        if (-not $first) { throw "no content pack in '$Workspace' yet (Day 5)." }
        $PackId = $first.id
    }
    $script:packId = $PackId
    $pack = Invoke-RestMethod -Uri "$script:api/packs/$PackId" -Headers $script:h -TimeoutSec 30
    $s = @($pack.drafts | Where-Object { $_.channel -eq 'script' })[0]
    Write-Host "Pack: $($pack.topicTitle) ($($pack.status))"
    Write-Host ("Short script v{0}: {1} words, {2} characters" -f $s.version, $s.words, $s.characters)
    Write-Host $s.body -ForegroundColor Gray
    $script:estimate = [int]$s.characters
    if ($p.avatarEngine -eq 'Lipsync') { $script:estimate += 1350 }   # about 10 s of face video (hook + close)
    $verdict = 'OK  '
    if ($p.problem) { $verdict = 'WARN' }
    if ($s.words -lt 110) { $verdict = 'WARN'; Write-Host 'The script is short (aim for 120-150 words). Lengthen it on the Studio page first.' -ForegroundColor Yellow }
    $results['6. Presenter and pack'] = "$verdict $($p.avatarEngine), script $($s.words) words, render would cost about $($script:estimate) credits"
    $global:LASTEXITCODE = 0
}

if (-not $Render) { $results['7. Render'] = 'SKIP (add -Render to spend the credits)' }
else {
    Step '7. Render' {
        try { $r = Invoke-RestMethod -Method Post -Uri "$script:api/packs/$script:packId/render" -Headers $script:h -TimeoutSec 60 }
        catch { throw "render refused: $($_.ErrorDetails.Message)" }
        Write-Host $r.message
        $deadline = (Get-Date).AddMinutes(25)
        $last = ''
        do {
            Start-Sleep -Seconds 10
            $list = Invoke-RestMethod -Uri "$script:api/packs/$script:packId/renders" -Headers $script:h -TimeoutSec 30
            $x = $list.renders[0]
            $now = "$($x.status): $($x.step)"
            if ($now -ne $last) { Write-Host ("{0:HH:mm:ss}  {1}" -f (Get-Date), $now); $last = $now }
        } while (($x.status -eq 'Queued' -or $x.status -eq 'Rendering') -and (Get-Date) -lt $deadline)

        if ($x.status -ne 'Ready') { throw "render $($x.status): $($x.error)" }
        foreach ($a in $x.assets) { if ($a.kind -ne 'timing') { Write-Host ("  {0,-6} {1,-6} {2,5:N1} s  {3}" -f $a.part, $a.kind, $a.durationSeconds, $a.url) } }
        foreach ($c in $x.costs) { Write-Host ("  {0,-16} {1,8} credits  USD {2:N3}" -f $c.item, $c.credits, $c.estimatedUsd) -ForegroundColor Gray }
        $check = @($x.assets | Where-Object { $_.kind -eq 'face' })[0]
        if (-not $check) { $check = @($x.assets | Where-Object { $_.kind -eq 'voice' })[0] }
        $public = 'not checked'
        try {
            $head = Invoke-WebRequest -UseBasicParsing -Method Head -Uri $check.url -TimeoutSec 30
            $public = "public URL answers $($head.StatusCode)"
        } catch { $public = "public URL failed: $($_.Exception.Message)" }
        $measured = 'n/a'
        if ($null -ne $x.measuredCredits) { $measured = $x.measuredCredits }
        $results['7. Render'] = "OK  $(@($x.assets).Count) files, estimated $($x.estimatedCredits) credits (measured $measured); $public"
        $global:LASTEXITCODE = 0
    }
}

Show-Summary
Write-Host ''
Write-Host 'Next (guide day-06.md):' -ForegroundColor Green
Write-Host "  1. cd web; npm run dev  ->  http://localhost:5176/studio?pack=$($script:packId)  ->  Video card: play the hook and close." -ForegroundColor Green
Write-Host '  2. Settings -> Presenter: check the voice, clips and pronunciations for each workspace.' -ForegroundColor Green
Write-Host '  3. Dhruvika: render a pack (voice only), then the forced-failure test from the guide.' -ForegroundColor Green
