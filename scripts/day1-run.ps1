# SignalDesk Day 1: build, migration, Docker stack, tests and web checks in one go.
# Run from the repo root:  powershell -ExecutionPolicy Bypass -File .\scripts\day1-run.ps1
# Stops at the first failure and prints a summary.

# 'Continue' so tools that print progress to stderr (docker, npm) don't stop the script; failures are checked by exit code.
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$results = [ordered]@{}

function Show-Summary {
    Write-Host ''
    Write-Host '==================== Day 1 summary ====================' -ForegroundColor Cyan
    foreach ($k in $results.Keys) {
        $v = $results[$k]
        $color = 'Green'
        if ($v -like 'FAIL*') { $color = 'Red' } elseif ($v -like 'SKIP*') { $color = 'Yellow' }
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

# --- .env ---
Step '0. .env present and filled' {
    if (-not (Test-Path '.env')) { throw '.env is missing: Copy-Item .env.example .env, then fill it in (Day 1 Step 14).' }
    $script:envVars = @{}
    foreach ($line in Get-Content '.env') {
        if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') { $script:envVars[$Matches[1]] = $Matches[2].Trim("'").Trim('"') }
    }
    foreach ($name in 'POSTGRES_PASSWORD', 'JWT_SIGNING_KEY', 'SEED_OWNER_PASSWORD', 'N8N_ENCRYPTION_KEY') {
        if (-not $script:envVars[$name]) { throw "$name is empty in .env" }
    }
    if ($script:envVars['JWT_SIGNING_KEY'].Length -lt 32) { throw 'JWT_SIGNING_KEY must be at least 32 characters' }
    $global:LASTEXITCODE = 0
}

Step '1. Restore and build' {
    dotnet restore SignalDesk.slnx
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
    dotnet build SignalDesk.slnx --no-restore
}

Step '2. Migration Day1Workspaces' {
    $existing = Get-ChildItem 'src/SignalDesk.Infrastructure/Persistence/Migrations' -Filter '*_Day1Workspaces.cs' -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host 'Already there, nothing to add.'
        $results['2. Migration Day1Workspaces'] = 'OK (already existed)'
        $global:LASTEXITCODE = 0
    }
    else {
        dotnet ef migrations add Day1Workspaces --project src/SignalDesk.Infrastructure --startup-project src/SignalDesk.Api --output-dir Persistence/Migrations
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

Show-Summary
Write-Host ''
Write-Host 'All green. Next: start the web app in a second window:' -ForegroundColor Green
Write-Host '    cd web; npm run dev     then open http://localhost:5176' -ForegroundColor Green
