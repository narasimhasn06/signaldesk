# SignalDesk Day 2: one test call per outside service, using the keys in .env.
# Run from the repo root, after filling the keys you have so far:
#   powershell -ExecutionPolicy Bypass -File .\scripts\day2-check.ps1                    # everything
#   powershell -ExecutionPolicy Bypass -File .\scripts\day2-check.ps1 -Only telegram     # one service
#   ... -Only gemini -ListModels                                 # models this key can call
#   ... -Only elevenlabs -ListVoices                              # plan, credits and your own voices (find your clone's id)
#   ... -Only elevenlabs -VoiceId <id> -BaseClip <path.mp4>       # cloned voice + lip sync on a base clip, 10 seconds
# Services: gemini, elevenlabs, telegram, instagram, r2, keys. Nothing here prints a key; files go to .local\ (git-ignored).

param(
    [string[]]$Only = @('gemini', 'elevenlabs', 'telegram', 'instagram', 'r2', 'keys'),
    [switch]$ListVoices,
    [switch]$ListModels,
    [string]$VoiceId,
    [string]$BaseClip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
New-Item -ItemType Directory -Force -Path '.local' | Out-Null
$results = [ordered]@{}

if (-not (Test-Path '.env')) { Write-Host '.env is missing (Day 1 Step 14).' -ForegroundColor Red; exit 1 }
$envVars = @{}
foreach ($line in Get-Content '.env') {
    if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') { $envVars[$Matches[1]] = $Matches[2].Trim("'").Trim('"') }
}
function Env([string]$name, [string]$default = '') { if ($envVars[$name]) { return $envVars[$name] } return $default }
function Need([string[]]$names) {
    $missing = @($names | Where-Object { -not $envVars[$_] })
    if ($missing.Count -gt 0) { throw ('not set in .env: ' + ($missing -join ', ')) }
}
function Mask([string]$v) { if (-not $v) { return '(empty)' } if ($v.Length -le 8) { return '****' } return $v.Substring(0, 4) + '...' + $v.Substring($v.Length - 2) }
function Short($obj, [int]$max = 3000) {
    $s = $obj | ConvertTo-Json -Depth 8
    if ($s.Length -gt $max) { return $s.Substring(0, $max) + "`n... (cut)" } return $s
}
function ErrorBody($err) {
    try {
        $resp = $err.Exception.Response
        if ($resp) { $reader = New-Object IO.StreamReader($resp.GetResponseStream()); return $reader.ReadToEnd() }
    } catch { }
    return $err.Exception.Message
}

function Run([string]$key, [string]$title, [scriptblock]$action) {
    if ($Only -notcontains $key) { return }
    Write-Host ''
    Write-Host ">>> $title" -ForegroundColor Cyan
    try {
        $r = & $action
        if (-not $results.Contains($title)) { if ($r) { $results[$title] = "OK  $r" } else { $results[$title] = 'OK' } }
    }
    catch {
        $results[$title] = 'FAIL - ' + $_.Exception.Message
        Write-Host (ErrorBody $_) -ForegroundColor Red
    }
}

# --- 1. Gemini: one grounded search that must come back with source links ---
Run 'gemini' '1. Gemini grounded search' {
    Need @('GEMINI_API_KEY')
    if ((Env 'AI_PROVIDER' 'gemini') -ne 'gemini') { throw 'AI_PROVIDER must be gemini' }
    if ($ListModels) {
        $m = Invoke-RestMethod -Uri 'https://generativelanguage.googleapis.com/v1beta/models?pageSize=200' -Headers @{ 'x-goog-api-key' = (Env 'GEMINI_API_KEY') } -TimeoutSec 60
        $names = @($m.models | Where-Object { $_.supportedGenerationMethods -contains 'generateContent' } | ForEach-Object { $_.name -replace '^models/', '' } | Sort-Object)
        $names | ForEach-Object { Write-Host ('  ' + $_) }
        return "$($names.Count) models your key can call"
    }
    $model = Env 'GEMINI_MODEL' 'gemini-3.5-flash-lite'
    $body = @{
        contents = @(@{ parts = @(@{ text = 'In 3 short bullet points: the most important AI model or tool releases of the last 7 days. Name the company each time.' }) })
        tools    = @(@{ google_search = @{} })
    } | ConvertTo-Json -Depth 8
    $r = Invoke-RestMethod -Method Post -Uri "https://generativelanguage.googleapis.com/v1beta/models/${model}:generateContent" `
        -Headers @{ 'x-goog-api-key' = (Env 'GEMINI_API_KEY') } -ContentType 'application/json' -Body $body -TimeoutSec 90
    $cand = $r.candidates[0]
    $text = ($cand.content.parts | ForEach-Object { $_.text }) -join ''
    Write-Host $text
    $chunks = @($cand.groundingMetadata.groundingChunks | Where-Object { $_.web })
    foreach ($c in $chunks) { Write-Host ('  source: ' + $c.web.title + '  ' + $c.web.uri) -ForegroundColor DarkGray }
    if ($chunks.Count -eq 0) { throw "answer came back without sources (model $model). Is billing on for this key's project? See the guide, Step 1." }
    "$model, $($chunks.Count) sources"
}

# --- 2. ElevenLabs: key check, list your voices, or a real voice + lip-sync test on a base clip ---
Run 'elevenlabs' '2. ElevenLabs' {
    Need @('ELEVENLABS_API_KEY')
    $key = Env 'ELEVENLABS_API_KEY'
    $h = @{ 'xi-api-key' = $key }
    $base = 'https://api.elevenlabs.io'
    $sub = Invoke-RestMethod -Uri "$base/v1/user/subscription" -Headers $h -TimeoutSec 60
    Write-Host ("  plan: {0}, credits used {1} of {2}" -f $sub.tier, $sub.character_count, $sub.character_limit)
    if ($ListVoices) {
        $v = Invoke-RestMethod -Uri "$base/v2/voices?page_size=100&voice_type=non-default" -Headers $h -TimeoutSec 60
        foreach ($x in $v.voices) { Write-Host ('  {0,-28} {1}  ({2})' -f $x.name, $x.voice_id, $x.category) }
        return "$(@($v.voices).Count) voices listed (your clones + library voices you added)"
    }
    if (-not $VoiceId -or -not $BaseClip) {
        $results['2. ElevenLabs'] = "SKIP - key OK ($($sub.tier)); run with -ListVoices, then -VoiceId <id> -BaseClip <path to mp4>"
        return
    }
    if (-not (Test-Path $BaseClip)) { throw "base clip not found: $BaseClip" }
    $before = $sub.character_count

    # a) The cloned voice reads a 10-second line
    $mp3 = Join-Path $root '.local\day2-voice-test.mp3'
    $tts = @{ text = 'Hello, I am Echo from SignalDesk. This is a ten second test of my cloned voice, lip synced onto a recorded base clip.'; model_id = (Env 'ELEVENLABS_TTS_MODEL' 'eleven_multilingual_v2') } | ConvertTo-Json
    Invoke-RestMethod -Method Post -Uri "$base/v1/text-to-speech/${VoiceId}?output_format=mp3_44100_128" -Headers $h -ContentType 'application/json' -Body $tts -OutFile $mp3 -TimeoutSec 120
    Write-Host "  voice saved: $mp3 - play it and check it sounds like you" -ForegroundColor Green

    # b) Eleven Lipsync: re-mouth the base clip to that audio (multipart upload)
    Add-Type -AssemblyName System.Net.Http
    $client = New-Object System.Net.Http.HttpClient
    $client.Timeout = [TimeSpan]::FromMinutes(10)
    $client.DefaultRequestHeaders.Add('xi-api-key', $key)
    $form = New-Object System.Net.Http.MultipartFormDataContent
    $vid = New-Object System.Net.Http.StreamContent([IO.File]::OpenRead((Resolve-Path $BaseClip)))
    $vid.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('video/mp4')
    $aud = New-Object System.Net.Http.StreamContent([IO.File]::OpenRead($mp3))
    $aud.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('audio/mpeg')
    $form.Add($vid, 'video_file', 'base-clip.mp4')
    $form.Add($aud, 'audio_file', 'voice.mp3')
    $form.Add((New-Object System.Net.Http.StringContent('eleven_lipsync_v1')), 'model_id')
    $form.Add((New-Object System.Net.Http.StringContent('SignalDesk Day 2 test')), 'reference')
    $resp = $client.PostAsync("$base/v1/lipsync", $form).GetAwaiter().GetResult()
    $txt = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    $vid.Dispose(); $aud.Dispose()
    if (-not $resp.IsSuccessStatusCode) { throw ("lipsync create failed ($([int]$resp.StatusCode)): " + $txt) }
    $job = $txt | ConvertFrom-Json
    Write-Host "  lip-sync job $($job.lipsync_id) started"
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 15
        $j = Invoke-RestMethod -Uri "$base/v1/lipsync/$($job.lipsync_id)" -Headers $h -TimeoutSec 60
        Write-Host ("  status: " + $j.status)
        if ($j.status -eq 'completed') {
            $out = Join-Path $root '.local\day2-lipsync-test.mp4'
            Invoke-WebRequest -UseBasicParsing -Uri $j.outputs.synced_video -OutFile $out -TimeoutSec 300
            $after = (Invoke-RestMethod -Uri "$base/v1/user/subscription" -Headers $h -TimeoutSec 60).character_count
            Write-Host "  saved $out - check the lips match the words" -ForegroundColor Green
            Write-Host ("  credits used by this test (voice + lip sync): {0}" -f ($after - $before)) -ForegroundColor Yellow
            return "voice + lip sync OK, $($after - $before) credits"
        }
        if ($j.status -eq 'failed') { throw ('lip sync failed: ' + (Short $j.error 800)) }
    }
    throw "lip sync still running after 15 minutes; job $($job.lipsync_id)"
}

# --- 3. Telegram: find your chat id, then send the hello ---
Run 'telegram' '3. Telegram hello' {
    Need @('TELEGRAM_BOT_TOKEN')
    $api = 'https://api.telegram.org/bot' + (Env 'TELEGRAM_BOT_TOKEN')
    $me = Invoke-RestMethod -Uri "$api/getMe" -TimeoutSec 30
    Write-Host ('Bot: @' + $me.result.username)
    $chat = Env 'TELEGRAM_OWNER_CHAT_ID'
    if (-not $chat) {
        $u = Invoke-RestMethod -Uri "$api/getUpdates" -TimeoutSec 30
        $chats = @($u.result | ForEach-Object { $_.message.chat } | Where-Object { $_ } | Sort-Object id -Unique)
        if ($chats.Count -eq 0) { throw ('no messages yet: open t.me/' + $me.result.username + ', press Start, send "hi", then run this again') }
        foreach ($c in $chats) { Write-Host ("  chat id {0}  ({1} {2} @{3})" -f $c.id, $c.first_name, $c.last_name, $c.username) -ForegroundColor Yellow }
        throw 'copy your chat id into TELEGRAM_OWNER_CHAT_ID in .env, then run this again'
    }
    $body = @{ chat_id = $chat; text = 'Hello from Echo - SignalDesk Day 2 test. If you can read this, Telegram is wired up.' } | ConvertTo-Json
    $r = Invoke-RestMethod -Method Post -Uri "$api/sendMessage" -ContentType 'application/json' -Body $body -TimeoutSec 30
    if (-not $r.ok) { throw 'sendMessage failed' }
    "@$($me.result.username) -> chat $chat"
}

# --- 4. Instagram: read your IG user id with a token from the App Dashboard (not saved anywhere) ---
Run 'instagram' '4. Instagram user id' {
    $token = Env 'INSTAGRAM_ACCESS_TOKEN'
    if ($token) { Write-Host '  using INSTAGRAM_ACCESS_TOKEN from .env' }
    else {
        Write-Host 'Paste the access token from the Meta App Dashboard (Instagram API > API setup with Unified login > Generate access tokens), or press Enter to skip:'
        $sec = Read-Host -AsSecureString
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
        try { $token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    if (-not $token) { $results['4. Instagram user id'] = 'SKIP - no token pasted'; return }
    $t = [Uri]::EscapeDataString($token)
    try {
        # Instagram-style token (IGAA...): graph.instagram.com
        $r = Invoke-RestMethod -Uri ("https://graph.instagram.com/me?fields=user_id,username,account_type&access_token=$t") -TimeoutSec 30
        Write-Host ("Instagram token. IG user id {0}  @{1}  ({2})" -f $r.user_id, $r.username, $r.account_type) -ForegroundColor Green
        return "@$($r.username) user id $($r.user_id) (graph.instagram.com) - note it in docs/setup-accounts.md"
    }
    catch { Write-Host '  not an Instagram-style token, trying graph.facebook.com (Unified login / system-user token)...' -ForegroundColor DarkGray }
    $me = Invoke-RestMethod -Uri ("https://graph.facebook.com/me?fields=id,name&access_token=$t") -TimeoutSec 30
    Write-Host ("Facebook-graph token for: {0} (id {1})" -f $me.name, $me.id)
    $found = @()
    $igId = Env 'INSTAGRAM_USER_ID'
    if ($igId) {
        # System-user tokens (Unified login) see the IG account as a business asset: read it directly by id
        $ig = Invoke-RestMethod -Uri ("https://graph.facebook.com/${igId}?fields=id,username,name,media_count&access_token=$t") -TimeoutSec 30
        Write-Host ("IG user id {0}  @{1}  ({2} posts)" -f $ig.id, $ig.username, $ig.media_count) -ForegroundColor Green
        try {
            $lim = Invoke-RestMethod -Uri ("https://graph.facebook.com/${igId}/content_publishing_limit?fields=quota_usage,config&access_token=$t") -TimeoutSec 30
            $d = @($lim.data)[0]
            Write-Host ("  publishing allowed: {0} of {1} posts used in the last 24 h" -f $d.quota_usage, $d.config.quota_total) -ForegroundColor Green
        } catch { Write-Host ('  could not read the publishing limit: ' + (ErrorBody $_)) -ForegroundColor Yellow }
        return "@$($ig.username) user id $($ig.id) via system-user token"
    }
    try {
        $pages = Invoke-RestMethod -Uri ("https://graph.facebook.com/me/accounts?fields=name,instagram_business_account{id,username}&access_token=$t") -TimeoutSec 30
        $found += @($pages.data | Where-Object { $_.instagram_business_account } | ForEach-Object { $_.instagram_business_account })
    } catch { }
    if ($found.Count -eq 0) {
        try {
            $ig = Invoke-RestMethod -Uri ("https://graph.facebook.com/me?fields=id,username,account_type&access_token=$t") -TimeoutSec 30
            if ($ig.username) { $found += $ig }
        } catch { }
    }
    if ($found.Count -eq 0) { throw 'token works on graph.facebook.com but no Instagram account was found with it - paste this output to Claude' }
    foreach ($a in $found) { Write-Host ("IG user id {0}  @{1}" -f $a.id, $a.username) -ForegroundColor Green }
    "@$($found[0].username) user id $($found[0].id) (graph.facebook.com) - note it in docs/setup-accounts.md"
}

# --- 5. Cloudflare R2: upload a small file with the aws-cli container, read it back from the public URL ---
Run 'r2' '5. R2 upload + public read' {
    Need @('R2_ACCOUNT_ID', 'R2_ACCESS_KEY_ID', 'R2_SECRET_ACCESS_KEY', 'R2_PUBLIC_BASE_URL')
    $ErrorActionPreference = 'Continue'
    docker info *> $null
    $dockerOk = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = 'Stop'
    if (-not $dockerOk) { throw 'Docker Desktop is not running - start it, wait for "Engine running", then run this again' }
    $bucket = Env 'R2_BUCKET' 'signaldesk-media'
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $content = "SignalDesk R2 test $stamp"
    [IO.File]::WriteAllText((Join-Path $root '.local\r2-test.txt'), $content)
    $env:AWS_ACCESS_KEY_ID = Env 'R2_ACCESS_KEY_ID'
    $env:AWS_SECRET_ACCESS_KEY = Env 'R2_SECRET_ACCESS_KEY'
    try {
        $ErrorActionPreference = 'Continue'
        docker run --rm -v "${root}\.local:/data" -e AWS_ACCESS_KEY_ID -e AWS_SECRET_ACCESS_KEY -e AWS_DEFAULT_REGION=auto `
            -e AWS_REQUEST_CHECKSUM_CALCULATION=when_required -e AWS_RESPONSE_CHECKSUM_VALIDATION=when_required `
            amazon/aws-cli s3 cp /data/r2-test.txt "s3://$bucket/test/day2-check.txt" --content-type 'text/plain' `
            --endpoint-url ("https://" + (Env 'R2_ACCOUNT_ID') + ".r2.cloudflarestorage.com") | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "upload failed (exit $LASTEXITCODE) - check the token's bucket and permissions" }
        $ErrorActionPreference = 'Stop'
    }
    finally { Remove-Item Env:AWS_ACCESS_KEY_ID, Env:AWS_SECRET_ACCESS_KEY -ErrorAction SilentlyContinue }
    $url = (Env 'R2_PUBLIC_BASE_URL').TrimEnd('/') + '/test/day2-check.txt'
    $got = (Invoke-WebRequest -UseBasicParsing -Uri $url -TimeoutSec 30 -Headers @{ 'Cache-Control' = 'no-cache' }).Content
    if ($got -is [byte[]]) { $got = [Text.Encoding]::UTF8.GetString($got) }
    if ($got.Trim() -ne $content) { throw "public URL answered, but with different content: $url" }
    "readable at $url"
}

# --- 6. Keys present for the OAuth apps, and what the running API thinks ---
Run 'keys' '6. OAuth app keys + API status' {
    foreach ($n in 'LINKEDIN_CLIENT_ID', 'LINKEDIN_CLIENT_SECRET', 'GOOGLE_CLIENT_ID', 'GOOGLE_CLIENT_SECRET', 'INSTAGRAM_ACCESS_TOKEN', 'INSTAGRAM_USER_ID') {
        $color = 'Green'; if (-not $envVars[$n]) { $color = 'Yellow' }
        Write-Host ('  {0,-24} {1}' -f $n, (Mask $envVars[$n])) -ForegroundColor $color
    }
    try {
        $login = @{ email = 'owner@signaldesk.test'; password = (Env 'SEED_OWNER_PASSWORD') } | ConvertTo-Json
        $t = (Invoke-RestMethod -Method Post -Uri 'http://localhost:8092/api/auth/login' -ContentType 'application/json' -Body $login -TimeoutSec 10).accessToken
        $states = Invoke-RestMethod -Uri 'http://localhost:8092/api/integrations/status' -Headers @{ Authorization = "Bearer $t" } -TimeoutSec 10
    }
    catch { $results['6. OAuth app keys + API status'] = 'SKIP - API not running or not rebuilt yet (docker compose up -d --build api)'; return }
    Write-Host '  API sees:'
    $notSet = 0
    foreach ($s in $states) {
        $color = 'Green'; $txt = 'configured'
        if (-not $s.configured) { $color = 'Yellow'; $txt = 'missing ' + ($s.missing -join ', '); $notSet++ }
        Write-Host ('    {0,-14} {1}' -f $s.name, $txt) -ForegroundColor $color
    }
    "$($states.Count - $notSet) of $($states.Count) services configured in the API"
}

Write-Host ''
Write-Host '==================== Day 2 check ====================' -ForegroundColor Cyan
foreach ($k in $results.Keys) {
    $v = $results[$k]; $color = 'Green'
    if ($v -like 'FAIL*') { $color = 'Red' } elseif ($v -like 'SKIP*') { $color = 'Yellow' }
    Write-Host ('{0,-32} {1}' -f $k, $v) -ForegroundColor $color
}
Write-Host '=====================================================' -ForegroundColor Cyan
