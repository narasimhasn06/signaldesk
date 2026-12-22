# SignalDesk Day 3: news radar. Build, migration, stack, tests, web, n8n import and one live shift, in one go.
# Run from the repo root:  powershell -ExecutionPolicy Bypass -File .\scripts\day3-run.ps1
#   -SkipLive    skip step 7 (the real shift that reads the internet and calls Gemini once)
#   -SkipN8n     skip step 6 (n8n credentials and workflows)
# Stops at the first failure and prints a summary. Nothing here prints a key.

param(
    [switch]$SkipLive,
    [switch]$SkipN8n,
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
    Write-Host '==================== Day 3 summary ====================' -ForegroundColor Cyan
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

# --- .env, and a shift key if there is none yet ---
Step '0. .env and ECHO_SHIFT_KEY' {
    if (-not (Test-Path '.env')) { throw '.env is missing (Day 1 Step 14).' }
    $script:envVars = Read-Env
    foreach ($name in 'POSTGRES_PASSWORD', 'JWT_SIGNING_KEY', 'SEED_OWNER_PASSWORD', 'N8N_ENCRYPTION_KEY') {
        if (-not $script:envVars[$name]) { throw "$name is empty in .env" }
    }
    if (-not $script:envVars['ECHO_SHIFT_KEY']) {
        $bytes = New-Object byte[] 32
        [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
        $key = ($bytes | ForEach-Object { $_.ToString('x2') }) -join ''
        $text = [IO.File]::ReadAllText((Join-Path $root '.env'))
        if ($text -match '(?m)^\s*ECHO_SHIFT_KEY\s*=.*$') { $text = [regex]::Replace($text, '(?m)^\s*ECHO_SHIFT_KEY\s*=.*$', "ECHO_SHIFT_KEY=$key") }
        else { $text = $text.TrimEnd() + "`r`n`r`n# Day 3: n8n sends this to POST /api/shifts/start`r`nECHO_SHIFT_KEY=$key`r`n" }
        Write-Utf8 '.env' $text
        $script:envVars = Read-Env
        $results['0. .env and ECHO_SHIFT_KEY'] = 'OK (new ECHO_SHIFT_KEY written to .env: add it to your password manager)'
    }
    $global:LASTEXITCODE = 0
}

Step '1. Restore and build' {
    dotnet restore SignalDesk.slnx
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
    dotnet build SignalDesk.slnx --no-restore
}

Step '2. Migration Day3Radar' {
    $existing = Get-ChildItem 'src/SignalDesk.Infrastructure/Persistence/Migrations' -Filter '*_Day3Radar.cs' -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host 'Already there, nothing to add.'
        $results['2. Migration Day3Radar'] = 'OK (already existed)'
        $global:LASTEXITCODE = 0
    }
    else {
        dotnet ef migrations add Day3Radar --project src/SignalDesk.Infrastructure --startup-project src/SignalDesk.Api --output-dir Persistence/Migrations
        if ($LASTEXITCODE -ne 0) { throw 'dotnet ef migrations add failed' }
        dotnet build SignalDesk.slnx --no-restore
    }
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

# --- n8n: credentials from .env (through a temp file that is deleted right after), then the two workflows ---
if ($SkipN8n) { $results['6. n8n credentials + workflows'] = 'SKIP (-SkipN8n)' }
else {
    Step '6. n8n credentials + workflows' {
        $creds = @(
            @{ id = 'EchoShiftKeyCred'; name = 'Echo shift key'; type = 'httpHeaderAuth'; data = @{ name = 'X-Echo-Key'; value = $script:envVars['ECHO_SHIFT_KEY'] } },
            @{ id = 'EchoMailpitSmtp'; name = 'Mailpit (local)'; type = 'smtp'; data = @{ user = ''; password = ''; host = 'mailpit'; port = 1025; secure = $false; disableStartTls = $true } }
        )
        $telegramNote = ''
        if ($script:envVars['TELEGRAM_BOT_TOKEN']) {
            $creds += @{ id = 'EchoTelegramBot'; name = 'Echo Telegram bot'; type = 'telegramApi'; data = @{ accessToken = $script:envVars['TELEGRAM_BOT_TOKEN'] } }
        } else { $telegramNote = ' (no TELEGRAM_BOT_TOKEN: Telegram alert off)' }

        $chatId = $script:envVars['TELEGRAM_OWNER_CHAT_ID']
        if (-not $chatId) { $chatId = '0' }
        $handler = (Get-Content 'n8n/echo-error-handler.json' -Raw).Replace('__TELEGRAM_OWNER_CHAT_ID__', $chatId)

        Write-Utf8 '.local/n8n-creds.json' (ConvertTo-Json -InputObject $creds -Depth 6)
        Write-Utf8 '.local/n8n-error-handler.json' $handler
        try {
            docker compose cp .local/n8n-creds.json n8n:/tmp/echo-creds.json
            if ($LASTEXITCODE -ne 0) { throw 'copy to n8n failed (is the n8n container running?)' }
            docker compose cp .local/n8n-error-handler.json n8n:/tmp/echo-error-handler.json
            docker compose cp n8n/echo-morning-shift.json n8n:/tmp/echo-morning-shift.json
            docker compose exec -T n8n n8n import:credentials --input=/tmp/echo-creds.json
            if ($LASTEXITCODE -ne 0) { throw 'n8n import:credentials failed' }
            docker compose exec -T n8n n8n import:workflow --input=/tmp/echo-error-handler.json
            if ($LASTEXITCODE -ne 0) { throw 'n8n import:workflow (error handler) failed' }
            docker compose exec -T n8n n8n import:workflow --input=/tmp/echo-morning-shift.json
            if ($LASTEXITCODE -ne 0) { throw 'n8n import:workflow (morning shift) failed' }
        }
        finally {
            docker compose exec -T n8n rm -f /tmp/echo-creds.json /tmp/echo-error-handler.json /tmp/echo-morning-shift.json 2>$null | Out-Null
            Remove-Item '.local/n8n-creds.json', '.local/n8n-error-handler.json' -ErrorAction SilentlyContinue
        }
        $results['6. n8n credentials + workflows'] = "OK  imported; now Publish 'Echo morning shift' in n8n$telegramNote"
        $global:LASTEXITCODE = 0
    }
}

# --- One real shift for one workspace: reads every source and calls Gemini once ---
if ($SkipLive) { $results['7. Live shift'] = 'SKIP (-SkipLive)' }
else {
    Step '7. Live shift' {
        $login = Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/auth/login' -ContentType 'application/json' `
            -Body (@{ email = 'owner@signaldesk.test'; password = $script:envVars['SEED_OWNER_PASSWORD'] } | ConvertTo-Json) -TimeoutSec 30
        $h = @{ Authorization = "Bearer $($login.accessToken)" }
        Write-Host "Running a shift for '$Workspace' (up to a minute)..."
        $s = Invoke-RestMethod -Method Post -Uri "http://localhost:8092/api/workspaces/$Workspace/shifts" -Headers $h -TimeoutSec 300

        Write-Host ''
        Write-Host ('{0,-40} {1,-8} {2,7} {3,6}  {4}' -f 'Source', 'Status', 'Fetched', 'Kept', 'Error') -ForegroundColor DarkGray
        foreach ($r in $s.sources) {
            $color = 'Gray'
            if ($r.status -eq 'failed') { $color = 'Red' } elseif ($r.status -eq 'skipped') { $color = 'Yellow' }
            Write-Host ('{0,-40} {1,-8} {2,7} {3,6}  {4}' -f $r.name, $r.status, $r.fetched, $r.kept, $r.error) -ForegroundColor $color
        }
        $filteredText = (($s.filtered.PSObject.Properties | ForEach-Object { "$($_.Value) $($_.Name)" }) -join ', ')
        Write-Host ''
        Write-Host "Status $($s.status): $($s.itemsFetched) fetched, $($s.itemsNew) new, $($s.itemsMerged) merged, $($s.itemsFiltered) filtered ($filteredText)"

        $news = Invoke-RestMethod -Uri "http://localhost:8092/api/workspaces/$Workspace/news?take=500" -Headers $h -TimeoutSec 60
        # Same rule as the app: no scheme or www, no fragment, no tracking parameters, other parameters kept and sorted.
        $urls = @($news | ForEach-Object {
            $u = ($_.url.ToLowerInvariant() -replace '#.*$', '') -replace '^https?://(www\.)?', ''
            $parts = $u -split '\?', 2
            $path = $parts[0].TrimEnd('/')
            $q = ''
            if ($parts.Count -gt 1) { $q = (@($parts[1] -split '&' | Where-Object { $_ -and $_ -notmatch '^(utm_[^=]*|fbclid|gclid|ref|ref_src)=' }) | Sort-Object) -join '&' }
            if ($q) { "${path}?${q}" } else { $path }
        })
        $dupes = $urls.Count - @($urls | Sort-Object -Unique).Count
        if ($s.status -eq 'Failed') { throw 'every source failed. Is the internet reachable from Docker?' }
        if ($dupes -gt 0) { throw "$dupes duplicate links in the news list" }
        $verdict = 'OK '
        if ($news.Count -lt 40) { $verdict = 'WARN' }
        $results['7. Live shift'] = "$verdict $($news.Count) stories in the last 48 h, 0 duplicate links, $($s.sourcesFailed) of $($s.sourcesTotal) sources failed"
        $global:LASTEXITCODE = 0
    }
}

Show-Summary
Write-Host ''
Write-Host 'Next: cd web; npm run dev  ->  http://localhost:5176 (Today and News pages)' -ForegroundColor Green
Write-Host '      n8n at http://localhost:5682: open "Echo morning shift", press Publish, then "Execute workflow" once.' -ForegroundColor Green
