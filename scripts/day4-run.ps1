# SignalDesk Day 4: topic cards. Build, migration, stack, tests, web, then one live shift with topics and Telegram cards.
# Run from the repo root:  powershell -ExecutionPolicy Bypass -File .\scripts\day4-run.ps1
#   -SkipLive       skip step 6 (the real shift, Gemini embeddings + judge + card writer, and the Telegram send)
#   -NoTelegram     run step 6 but don't send the cards to Telegram
# Stops at the first failure and prints a summary. Nothing here prints a key.

param(
    [switch]$SkipLive,
    [switch]$NoTelegram,
    [string]$Workspace = 'narasimha-sn'
)

# 'Continue' so tools that print progress to stderr (docker, npm) don't stop the script; failures are checked by exit code.
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
New-Item -ItemType Directory -Force -Path '.local' | Out-Null
$results = [ordered]@{}
$utf8 = New-Object Text.UTF8Encoding $false

function Show-Summary {
    Write-Host ''
    Write-Host '==================== Day 4 summary ====================' -ForegroundColor Cyan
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
Step '0. .env' {
    if (-not (Test-Path '.env')) { throw '.env is missing (Day 1 Step 14).' }
    $script:envVars = Read-Env
    foreach ($name in 'POSTGRES_PASSWORD', 'JWT_SIGNING_KEY', 'SEED_OWNER_PASSWORD', 'ECHO_SHIFT_KEY') {
        if (-not $script:envVars[$name]) { throw "$name is empty in .env (ECHO_SHIFT_KEY: run day3-run.ps1 once)" }
    }
    $notes = @()
    if (-not $script:envVars['GEMINI_API_KEY']) { $notes += 'no GEMINI_API_KEY: topics grouped by headline words, depth not rated' }
    if (-not $script:envVars['TELEGRAM_BOT_TOKEN'] -or -not $script:envVars['TELEGRAM_OWNER_CHAT_ID']) { $notes += 'Telegram not set: cards stay on the web page' }
    if ($notes.Count -gt 0) { $results['0. .env'] = 'WARN ' + ($notes -join '; ') }
    $global:LASTEXITCODE = 0
}

Step '1. Restore and build' {
    dotnet restore SignalDesk.slnx
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
    dotnet build SignalDesk.slnx --no-restore
}

Step '2. Migration Day4Topics' {
    $added = 0
    foreach ($name in @('Day4Topics', 'Day4AlsoUrls')) {
        $existing = Get-ChildItem 'src/SignalDesk.Infrastructure/Persistence/Migrations' -Filter "*_$name.cs" -ErrorAction SilentlyContinue
        if ($existing) { Write-Host "$name already there." ; continue }
        dotnet ef migrations add $name --project src/SignalDesk.Infrastructure --startup-project src/SignalDesk.Api --output-dir Persistence/Migrations
        if ($LASTEXITCODE -ne 0) { throw "dotnet ef migrations add $name failed" }
        $added++
    }
    if ($added -gt 0) { dotnet build SignalDesk.slnx --no-restore }
    else { $results['2. Migration Day4Topics'] = 'OK (already existed)'; $global:LASTEXITCODE = 0 }
}

Step '3. Docker stack up and API ready' {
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

# --- One real shift for one workspace, its topics, and (unless -NoTelegram) the cards on Telegram ---
if ($SkipLive) { $results['6. Live shift + topics'] = 'SKIP (-SkipLive)' }
else {
    Step '6. Live shift + topics' {
        $login = Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/auth/login' -ContentType 'application/json' `
            -Body (@{ email = 'owner@signaldesk.test'; password = $script:envVars['SEED_OWNER_PASSWORD'] } | ConvertTo-Json) -TimeoutSec 30
        $h = @{ Authorization = "Bearer $($login.accessToken)" }
        Write-Host "Running a shift and building topics for '$Workspace' (1-2 minutes)..."
        $s = Invoke-RestMethod -Method Post -Uri "http://localhost:8092/api/workspaces/$Workspace/shifts" -Headers $h -TimeoutSec 400
        Write-Host "Shift $($s.status): $($s.itemsNew) new, $($s.itemsMerged) already known, $($s.sourcesFailed) of $($s.sourcesTotal) sources failed"
        if ($s.topics) {
            Write-Host "Topics: $($s.topics.topics) built, $($s.topics.cards) cards"
            foreach ($n in $s.topics.notes) { Write-Host "  note: $n" -ForegroundColor Yellow }
        }

        $list = Invoke-RestMethod -Uri "http://localhost:8092/api/workspaces/$Workspace/topics" -Headers $h -TimeoutSec 60
        $cards = @($list.topics | Where-Object { $_.status -eq 'Card' } | Sort-Object rank)
        Write-Host ''
        $short = 0
        $broken = 0
        $i = 0
        foreach ($c in $cards) {
            $i++
            Write-Host ('#{0}  score {1,3}  {2}' -f $i, $c.score, $c.title) -ForegroundColor Cyan
            $reasons = ($c.breakdown | ForEach-Object { "$($_.factor) $($_.points)/$($_.max)" }) -join ' | '
            Write-Host "     $reasons" -ForegroundColor DarkGray
            if (@($c.links).Count -lt 2) { $short++ }
            foreach ($l in $c.links) {
                $code = 'ok'
                try { $r = Invoke-WebRequest -UseBasicParsing -Uri $l -Method Get -TimeoutSec 15 -MaximumRedirection 5; $code = [int]$r.StatusCode }
                catch { if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode } else { $code = 'no answer' } }
                $color = 'Gray'
                if ("$code" -ne '200') { $color = 'Yellow'; if ("$code" -match '^(404|410|no answer)$') { $color = 'Red'; $broken++ } }
                Write-Host "     $code  $l" -ForegroundColor $color
            }
        }
        if ($cards.Count -eq 0) { throw 'no cards were built. Is there news from the last 48 hours? Check the notes above.' }

        $sent = 'not sent (-NoTelegram)'
        if (-not $NoTelegram) {
            if ($list.telegramReady) {
                $r = Invoke-RestMethod -Method Post -Uri "http://localhost:8092/api/workspaces/$Workspace/topics/send" -Headers $h -TimeoutSec 60
                $sent = "$($r.sent) sent to Telegram"
            } else { $sent = 'Telegram not set up' }
        }
        $verdict = 'OK '
        if ($cards.Count -lt 5 -or $short -gt 0 -or $broken -gt 0) { $verdict = 'WARN' }
        $results['6. Live shift + topics'] = "$verdict $($cards.Count) cards, $short with fewer than 2 links, $broken broken links; $sent"
        $global:LASTEXITCODE = 0
    }
}

Show-Summary
Write-Host ''
Write-Host 'Next: tap Pick on one card in Telegram, then open http://localhost:5176/topics (cd web; npm run dev).' -ForegroundColor Green
Write-Host '      The card in Telegram loses its buttons and the web page shows Picked within 15 seconds.' -ForegroundColor Green
