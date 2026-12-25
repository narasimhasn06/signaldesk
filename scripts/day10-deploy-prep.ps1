# SignalDesk Day 10 Part B, step 1: get ready to deploy. Run from the repo root:
#   powershell -ExecutionPolicy Bypass -File .\scripts\day10-deploy-prep.ps1
# 1. Fills the generated values in .env if they are empty (production JWT key, Telegram webhook secret, R2 assets folder).
#    Values are never printed.
# 2. Copies the local database to Neon (once, while Neon is still empty): workspaces, settings, packs, publications and
#    the encrypted channel connections, so the live app starts where the laptop is.
# 3. Restarts the local stack and pushes the base clips your workspaces use, and the music, to that R2 folder.
# 4. Writes .local\render.env: every environment variable the Render service needs, for Render's "Add from .env".
#    The file holds secrets: it stays in .local (git-ignored). Delete it after pasting.

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
New-Item -ItemType Directory -Force -Path '.local' | Out-Null
$results = [ordered]@{}
$utf8 = New-Object Text.UTF8Encoding $false
$apiHost = 'https://api.signaldesk.narasimhasn.com'
$webHost = 'https://signaldesk.narasimhasn.com'

function Show-Summary {
    Write-Host ''
    Write-Host '============ Day 10 deploy prep summary ============' -ForegroundColor Cyan
    foreach ($k in $results.Keys) {
        $v = $results[$k]
        $color = 'Green'
        if ($v -like 'FAIL*') { $color = 'Red' } elseif ($v -like 'SKIP*' -or $v -like 'WARN*') { $color = 'Yellow' }
        Write-Host ('{0,-30} {1}' -f $k, $v) -ForegroundColor $color
    }
    Write-Host '====================================================' -ForegroundColor Cyan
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

function New-Hex([int]$bytes) {
    $b = New-Object byte[] $bytes
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    return (($b | ForEach-Object { $_.ToString('x2') }) -join '')
}

# Sets NAME=value in .env only when it is missing or empty. Returns $true when it wrote something.
function Set-EnvIfEmpty([string]$name, [string]$value) {
    $lines = [Collections.Generic.List[string]](Get-Content '.env')
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match "^\s*$name\s*=\s*(.*)$") {
            if ($Matches[1].Trim().Trim('"').Trim("'")) { return $false }
            $lines[$i] = "$name=$value"
            [IO.File]::WriteAllLines((Join-Path $root '.env'), $lines, $utf8)
            return $true
        }
    }
    $lines.Add("$name=$value")
    [IO.File]::WriteAllLines((Join-Path $root '.env'), $lines, $utf8)
    return $true
}

Step '0. .env and Neon' {
    if (-not (Test-Path '.env')) { throw '.env is missing.' }
    $vars = Read-Env
    if (-not $vars['NEON_DATABASE_URL']) { throw 'NEON_DATABASE_URL is empty in .env: guide Step 1 (Neon) first.' }
    if ($vars['NEON_DATABASE_URL'] -notmatch '^postgres(ql)?://') { throw 'NEON_DATABASE_URL must start with postgresql:// (copy it from Neon > Connect).' }
    if ($vars['NEON_DATABASE_URL'] -match '-pooler\.') { $results['0. .env and Neon'] = 'WARN pooled host: use the direct connection (untick "Connection pooling" in Neon > Connect)' }
    foreach ($name in 'ECHO_SHIFT_KEY', 'R2_ACCOUNT_ID', 'R2_ACCESS_KEY_ID', 'R2_SECRET_ACCESS_KEY', 'R2_PUBLIC_BASE_URL', 'TELEGRAM_BOT_TOKEN') {
        if (-not $vars[$name]) { throw "$name is empty in .env" }
    }
    $global:LASTEXITCODE = 0
}

Step '1. Generated values' {
    $made = @()
    if (Set-EnvIfEmpty 'PROD_JWT_SIGNING_KEY' (New-Hex 32)) { $made += 'PROD_JWT_SIGNING_KEY' }
    if (Set-EnvIfEmpty 'TELEGRAM_WEBHOOK_SECRET' (New-Hex 24)) { $made += 'TELEGRAM_WEBHOOK_SECRET' }
    if (Set-EnvIfEmpty 'MEDIA_ASSETS_PREFIX' ('assets-' + (New-Hex 16))) { $made += 'MEDIA_ASSETS_PREFIX' }
    $script:envVars = Read-Env
    if ($made.Count -gt 0) { $results['1. Generated values'] = "OK  added to .env: $($made -join ', ') (save them in the password manager)" }
    else { $results['1. Generated values'] = 'OK  already in .env' }
    $global:LASTEXITCODE = 0
}

Step '2. Copy the local database to Neon' {
    docker compose up -d db
    if ($LASTEXITCODE -ne 0) { throw 'docker compose up db failed' }
    Start-Sleep -Seconds 3
    # The URL goes to the container as an environment variable, never on a command line.
    $env:NEON_URL = $script:envVars['NEON_DATABASE_URL']
    try {
        # SQL goes in through stdin: Windows PowerShell 5.1 mangles double quotes inside native-command arguments.
        $tables = "select count(*) from information_schema.tables where table_schema = 'public';" | docker compose exec -T -e NEON_URL db sh -c 'psql $NEON_URL -tA'
        if ($LASTEXITCODE -ne 0) { throw 'could not reach Neon (check NEON_DATABASE_URL)' }
        if ([int]("$tables".Trim()) -gt 0) {
            $results['2. Copy the local database to Neon'] = "SKIP Neon already has $("$tables".Trim()) tables (copied before, or Render started first)"
        }
        else {
            Write-Host 'Copying (pg_dump | pg_restore)...'
            docker compose exec -T -e NEON_URL db sh -c 'pg_dump -U signaldesk -d signaldesk -Fc --no-owner --no-acl | pg_restore --no-owner --no-acl -d $NEON_URL'
            if ($LASTEXITCODE -ne 0) { throw 'pg_restore reported errors (see above)' }
            $after = 'select count(*) from content_packs;' | docker compose exec -T -e NEON_URL db sh -c 'psql $NEON_URL -tA'
            $results['2. Copy the local database to Neon'] = "OK  copied; $("$after".Trim()) content packs on Neon"
        }
    }
    finally { Remove-Item Env:NEON_URL -ErrorAction SilentlyContinue }
    $global:LASTEXITCODE = 0
}

Step '3. Push base clips and music to R2' {
    # --build: the push endpoint is new code, and the API needs MEDIA_ASSETS_PREFIX from .env.
    docker compose up -d --build api
    if ($LASTEXITCODE -ne 0) { throw 'docker compose up failed' }
    $ready = $false
    for ($i = 0; $i -lt 60; $i++) {
        try {
            $r = Invoke-WebRequest -UseBasicParsing -Uri 'http://localhost:8092/health/ready' -TimeoutSec 3
            if ($r.StatusCode -eq 200) { $ready = $true; break }
        } catch { Start-Sleep -Seconds 2 }
    }
    if (-not $ready) { throw 'API not ready after 2 minutes. Run: docker logs signaldesk-api-1 --tail 60' }
    Write-Host 'Uploading (a few hundred MB: a few minutes)...'
    $h = @{ 'X-Echo-Key' = $script:envVars['ECHO_SHIFT_KEY'] }
    $r = Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/media/assets/push' -Headers $h -TimeoutSec 1800
    foreach ($f in $r.uploaded) { Write-Host "  $f" }
    $results['3. Push base clips and music to R2'] = "OK  $(@($r.uploaded).Count) files, $($r.megabytes) MB"
    $global:LASTEXITCODE = 0
}

Step '4. Write .local\render.env' {
    $v = $script:envVars
    $u = [Uri]$v['NEON_DATABASE_URL']
    $userInfo = $u.UserInfo.Split(':', 2)
    $dbUser = [Uri]::UnescapeDataString($userInfo[0])
    $dbPass = [Uri]::UnescapeDataString($userInfo[1])
    $db = $u.AbsolutePath.TrimStart('/')
    $port = 5432
    if ($u.Port -gt 0) { $port = $u.Port }
    $conn = "Host=$($u.Host);Port=$port;Database=$db;Username=$dbUser;Password=$dbPass;SSL Mode=Require"

    function D([string]$name, [string]$default) { if ($v[$name]) { return $v[$name] } else { return $default } }
    $out = [ordered]@{
        'ASPNETCORE_ENVIRONMENT' = 'Production'
        'ConnectionStrings__Default' = $conn
        'Jwt__SigningKey' = $v['PROD_JWT_SIGNING_KEY']
        'Database__MigrateOnStartup' = 'true'
        'Seed__DemoData' = 'true'
        'Seed__OwnerPassword' = $v['SEED_OWNER_PASSWORD']
        'Seed__EditorPassword' = $v['SEED_EDITOR_PASSWORD']
        'Seed__ViewerPassword' = $v['SEED_VIEWER_PASSWORD']
        'Seed__DemoPassword' = $v['SEED_DEMO_PASSWORD']
        'Web__TrustProxy' = 'true'
        'RateLimits__LoginPerMinute' = '5'
        'RateLimits__RequestsPerMinute' = '120'
        'Ai__Provider' = (D 'AI_PROVIDER' 'gemini')
        'Ai__Gemini__ApiKey' = $v['GEMINI_API_KEY']
        'Ai__Gemini__Model' = (D 'GEMINI_MODEL' 'gemini-3.5-flash-lite')
        'Ai__Gemini__EmbeddingModel' = (D 'GEMINI_EMBEDDING_MODEL' 'gemini-embedding-001')
        'ElevenLabs__ApiKey' = $v['ELEVENLABS_API_KEY']
        'Telegram__BotToken' = $v['TELEGRAM_BOT_TOKEN']
        'Telegram__OwnerChatId' = $v['TELEGRAM_OWNER_CHAT_ID']
        'Telegram__UpdatesMode' = 'webhook'
        'Telegram__WebhookSecret' = $v['TELEGRAM_WEBHOOK_SECRET']
        'LinkedIn__ClientId' = $v['LINKEDIN_CLIENT_ID']
        'LinkedIn__ClientSecret' = $v['LINKEDIN_CLIENT_SECRET']
        'LinkedIn__ApiVersion' = (D 'LINKEDIN_API_VERSION' '202605')
        'LinkedIn__RedirectUri' = "$apiHost/api/channels/linkedin/callback"
        'Content__WebBaseUrl' = $webHost
        'YouTube__ClientId' = $v['GOOGLE_CLIENT_ID']
        'YouTube__ClientSecret' = $v['GOOGLE_CLIENT_SECRET']
        'YouTube__RedirectUri' = "$apiHost/api/channels/youtube/callback"
        'YouTube__Audited' = (D 'YOUTUBE_AUDITED' 'false')
        'YouTube__RefreshTokenDays' = (D 'YOUTUBE_REFRESH_TOKEN_DAYS' '7')
        'YouTube__MaxUploadsPerDay' = (D 'YOUTUBE_MAX_UPLOADS_PER_DAY' '3')
        'Instagram__AccessToken' = $v['INSTAGRAM_ACCESS_TOKEN']
        'Instagram__UserId' = $v['INSTAGRAM_USER_ID']
        'Instagram__GraphVersion' = (D 'INSTAGRAM_GRAPH_VERSION' 'v25.0')
        'Scheduler__Enabled' = 'true'
        'Brevo__ApiKey' = $v['BREVO_API_KEY']
        'Brevo__From' = $v['BREVO_FROM']
        'R2__AccountId' = $v['R2_ACCOUNT_ID']
        'R2__AccessKeyId' = $v['R2_ACCESS_KEY_ID']
        'R2__SecretAccessKey' = $v['R2_SECRET_ACCESS_KEY']
        'R2__Bucket' = (D 'R2_BUCKET' 'signaldesk-media')
        'R2__PublicBaseUrl' = $v['R2_PUBLIC_BASE_URL']
        'Radar__ShiftKey' = $v['ECHO_SHIFT_KEY']
        'Radar__TimerEnabled' = 'true'
        'Radar__DailyAt' = '06:45'   # backup: cloud n8n starts the shift at 06:30; the timer runs only if it didn't
        'Radar__TimeZone' = 'Asia/Kolkata'
        'MediaAssets__Prefix' = $v['MEDIA_ASSETS_PREFIX']
        'Media__BaseClipsPath' = '/tmp/signaldesk/base-clips'
        'Media__MusicPath' = '/tmp/signaldesk/music'
    }
    $lines = @()
    $empty = @()
    foreach ($k in $out.Keys) {
        if ([string]::IsNullOrEmpty($out[$k])) { $empty += $k; continue }
        $lines += "$k=$($out[$k])"
    }
    [IO.File]::WriteAllLines((Join-Path $root '.local/render.env'), $lines, $utf8)
    Write-Host "Wrote .local\render.env with $($lines.Count) variables (values not shown)."
    if ($empty.Count -gt 0) { Write-Host ("Left out (empty in .env): " + ($empty -join ', ')) -ForegroundColor Yellow }
    $results['4. Write .local\render.env'] = "OK  $($lines.Count) variables"
    $global:LASTEXITCODE = 0
}

Show-Summary
Write-Host ''
Write-Host 'Next (guide day-10-deploy.md, Step 3): Render -> your service -> Environment -> Add from .env -> paste .local\render.env' -ForegroundColor Green
Write-Host 'Check that git status shows no .env and nothing under .local before any commit.' -ForegroundColor Green
