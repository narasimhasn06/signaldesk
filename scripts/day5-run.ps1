# SignalDesk Day 5: content packs. Build, migration, stack, tests, web, then the content pack for the topic you picked.
# Run from the repo root:  powershell -ExecutionPolicy Bypass -File .\scripts\day5-run.ps1
#   -SkipLive       skip step 6 (writing the pack: two Gemini calls)
#   -NoTelegram     write the pack but don't send the LinkedIn draft to Telegram
#   -TopicId <id>   use this picked topic instead of the latest one
# Nothing here publishes: you approve the post yourself (Telegram or the Studio page). Nothing here prints a key.

param(
    [switch]$SkipLive,
    [switch]$NoTelegram,
    [string]$TopicId = '',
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
    Write-Host '==================== Day 5 summary ====================' -ForegroundColor Cyan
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
    foreach ($name in 'POSTGRES_PASSWORD', 'JWT_SIGNING_KEY', 'SEED_OWNER_PASSWORD') {
        if (-not $script:envVars[$name]) { throw "$name is empty in .env" }
    }
    $notes = @()
    if (-not $script:envVars['GEMINI_API_KEY']) { $notes += 'no GEMINI_API_KEY: drafts come from the topic card, only numbers are fact-checked' }
    if (-not $script:envVars['TELEGRAM_BOT_TOKEN'] -or -not $script:envVars['TELEGRAM_OWNER_CHAT_ID']) { $notes += 'Telegram not set: approve on the Studio page' }
    if (-not $script:envVars['LINKEDIN_CLIENT_ID'] -or -not $script:envVars['LINKEDIN_CLIENT_SECRET']) { $notes += 'LINKEDIN_CLIENT_ID / SECRET empty: Connect LinkedIn stays off' }
    if ($notes.Count -gt 0) { $results['0. .env'] = 'WARN ' + ($notes -join '; ') }
    $global:LASTEXITCODE = 0
}

Step '1. Restore and build' {
    dotnet restore SignalDesk.slnx
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
    dotnet build SignalDesk.slnx --no-restore
}

Step '2. Migration Day5Content' {
    $existing = Get-ChildItem 'src/SignalDesk.Infrastructure/Persistence/Migrations' -Filter '*_Day5Content.cs' -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host 'Day5Content already there.'
        $results['2. Migration Day5Content'] = 'OK (already existed)'
        $global:LASTEXITCODE = 0
    }
    else {
        dotnet ef migrations add Day5Content --project src/SignalDesk.Infrastructure --startup-project src/SignalDesk.Api --output-dir Persistence/Migrations
        if ($LASTEXITCODE -ne 0) { throw 'dotnet ef migrations add Day5Content failed' }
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

# --- The content pack for the picked topic, and (unless -NoTelegram) its LinkedIn draft on Telegram ---
if ($SkipLive) { $results['6. Content pack'] = 'SKIP (-SkipLive)' }
else {
    Step '6. Content pack' {
        $login = Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/auth/login' -ContentType 'application/json' `
            -Body (@{ email = 'owner@signaldesk.test'; password = $script:envVars['SEED_OWNER_PASSWORD'] } | ConvertTo-Json) -TimeoutSec 30
        $h = @{ Authorization = "Bearer $($login.accessToken)" }
        $api = "http://localhost:8092/api/workspaces/$Workspace"

        if (-not $TopicId) {
            $list = Invoke-RestMethod -Uri "$api/topics" -Headers $h -TimeoutSec 60
            $picked = @($list.topics | Where-Object { $_.status -eq 'Picked' } | Sort-Object decidedAt -Descending)
            if ($picked.Count -eq 0) { throw "no picked topic in '$Workspace' today. Tap Pick on a card (Telegram or the Topics page), then run again." }
            $TopicId = $picked[0].id
            Write-Host "Picked topic: $($picked[0].title)"
        }
        Write-Host 'Writing and fact-checking the pack (up to a minute)...'
        $r = Invoke-RestMethod -Method Post -Uri "$api/topics/$TopicId/pack" -Headers $h -TimeoutSec 300
        $p = $r.pack
        Write-Host "$($r.message)"
        Write-Host "Status $($p.status) | written by $($p.writtenBy) | checked by $($p.checkedBy)"
        foreach ($n in $p.notes) { Write-Host "  note: $n" -ForegroundColor Yellow }

        foreach ($d in $p.drafts) {
            Write-Host ''
            Write-Host ("--- {0} (v{1}, {2} characters, {3} words) ---" -f $d.channel, $d.version, $d.characters, $d.words) -ForegroundColor Cyan
            if ($d.title) { Write-Host "Title: $($d.title)" }
            if ($d.channel -eq 'linkedin') { Write-Host $d.body } else { $b = $d.body; if ($b.Length -gt 300) { $b = $b.Substring(0, 300) + '...' }; Write-Host $b -ForegroundColor Gray }
            if ($d.comment) { Write-Host "First comment: $($d.comment)" }
            foreach ($l in $d.lines) { Write-Host "  headline: $l" -ForegroundColor Gray }
            foreach ($i in $d.issues) { Write-Host "  ! $i" -ForegroundColor Yellow }
        }

        Write-Host ''
        Write-Host "--- Fact-check: $(@($p.claims).Count) claims ---" -ForegroundColor Cyan
        $bad = 0
        foreach ($c in $p.claims) {
            $color = 'Green'
            if ($c.verdict -eq 'Unsupported') { $color = 'Red'; $bad++ }
            Write-Host ("[{0}] {1}: {2}" -f $c.verdict, $c.channel, $c.text) -ForegroundColor $color
            Write-Host ("      {0} {1}" -f $c.reason, $c.sourceUrl) -ForegroundColor DarkGray
        }
        Write-Host "Approve: $($p.approval.decision) - $($p.approval.reason)"

        $sent = 'not sent (-NoTelegram)'
        if (-not $NoTelegram) {
            if (-not $p.telegramReady) { $sent = 'Telegram not set up' }
            elseif ($p.sentAt) { $sent = 'already on Telegram' }
            else {
                try { Invoke-RestMethod -Method Post -Uri "$api/packs/$($p.id)/send" -Headers $h -TimeoutSec 60 | Out-Null; $sent = 'sent to Telegram' }
                catch { $sent = "Telegram send failed: $($_.Exception.Message)" }
            }
        }
        $ch = Invoke-RestMethod -Uri "$api/channels" -Headers $h -TimeoutSec 30
        $li = @($ch.channels | Where-Object { $_.channel -eq 'linkedin' })[0]
        $liText = 'LinkedIn not connected'
        if ($li.connected) { $liText = "LinkedIn connected as $($li.accountName)" } elseif ($li.reason) { $liText = "LinkedIn: $($li.reason)" }

        $verdict = 'OK '
        if (@($p.drafts).Count -ne 4 -or $p.status -eq 'Failed') { $verdict = 'WARN' }
        $results['6. Content pack'] = "$verdict $(@($p.drafts).Count) drafts by $($p.writtenBy), $(@($p.claims).Count) claims ($bad without a source); $sent; $liText"
        $script:packId = $p.id
        $global:LASTEXITCODE = 0
    }
}

Show-Summary
Write-Host ''
Write-Host 'Next (guide day-05.md, Sitting 2):' -ForegroundColor Green
Write-Host '  1. cd web; npm run dev  ->  http://localhost:5176/settings  ->  Connect LinkedIn (Narasimha SN).' -ForegroundColor Green
Write-Host "  2. http://localhost:5176/studio?pack=$($script:packId)  ->  add a made-up number to the LinkedIn post, Save: it is flagged and Approve is blocked." -ForegroundColor Green
Write-Host '  3. Remove it, Save, then Approve (web or Telegram). That publishes the post on your LinkedIn.' -ForegroundColor Green
