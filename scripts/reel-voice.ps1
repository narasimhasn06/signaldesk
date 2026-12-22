# SignalDesk: voice and lip sync for one hand-made Reel, using the keys in .env.
# Run from the repo root, in two steps (Claude trims the base clips in between):
#   powershell -ExecutionPolicy Bypass -File .\scripts\reel-voice.ps1 -Slug gpt63-astra -Step tts
#   powershell -ExecutionPolicy Bypass -File .\scripts\reel-voice.ps1 -Slug gpt63-astra -Step lipsync
# Reads  .local\reels\<slug>\script.json
# Writes .local\reels\<slug>\<part>.mp3 + <part>.align.json   (tts)
#        .local\reels\<slug>\<part>-lipsync.mp4                (lipsync, for parts with "face": true,
#                                                               from <part>-base.mp4 that Claude prepares)

param(
    [Parameter(Mandatory = $true)][string]$Slug,
    [Parameter(Mandatory = $true)][ValidateSet('tts', 'lipsync')][string]$Step
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$envVars = @{}
foreach ($line in Get-Content '.env') {
    if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') { $envVars[$Matches[1]] = $Matches[2].Trim("'").Trim('"') }
}
$key = $envVars['ELEVENLABS_API_KEY']
if (-not $key) { throw 'ELEVENLABS_API_KEY is not set in .env' }
$h = @{ 'xi-api-key' = $key }
$base = 'https://api.elevenlabs.io'
$dir = Join-Path $root ".local\reels\$Slug"
$spec = Get-Content (Join-Path $dir 'script.json') -Raw | ConvertFrom-Json

function Credits { (Invoke-RestMethod -Uri "$base/v1/user/subscription" -Headers $h -TimeoutSec 60).character_count }
$before = Credits

if ($Step -eq 'tts') {
    foreach ($p in $spec.parts) {
        Write-Host ">>> voice: $($p.name)" -ForegroundColor Cyan
        $body = @{ text = $p.text; model_id = $spec.model } | ConvertTo-Json
        $r = Invoke-RestMethod -Method Post -Uri "$base/v1/text-to-speech/$($spec.voiceId)/with-timestamps?output_format=mp3_44100_128" `
            -Headers $h -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec 180
        [IO.File]::WriteAllBytes((Join-Path $dir "$($p.name).mp3"), [Convert]::FromBase64String($r.audio_base64))
        ($r.alignment | ConvertTo-Json -Depth 5 -Compress) | Set-Content -Encoding UTF8 (Join-Path $dir "$($p.name).align.json")
        $last = @($r.alignment.character_end_times_seconds)[-1]
        Write-Host ("    saved {0}.mp3  ({1:N1} s)" -f $p.name, $last) -ForegroundColor Green
    }
}
else {
    Add-Type -AssemblyName System.Net.Http
    foreach ($p in @($spec.parts | Where-Object { $_.face })) {
        $video = Join-Path $dir "$($p.name)-base.mp4"
        $audio = Join-Path $dir "$($p.name).mp3"
        if (-not (Test-Path $video)) { throw "missing $video - ask Claude to prepare the trimmed base clips first" }
        Write-Host ">>> lip sync: $($p.name)" -ForegroundColor Cyan
        $client = New-Object System.Net.Http.HttpClient
        $client.Timeout = [TimeSpan]::FromMinutes(10)
        $client.DefaultRequestHeaders.Add('xi-api-key', $key)
        $form = New-Object System.Net.Http.MultipartFormDataContent
        $vid = New-Object System.Net.Http.StreamContent([IO.File]::OpenRead($video))
        $vid.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('video/mp4')
        $aud = New-Object System.Net.Http.StreamContent([IO.File]::OpenRead($audio))
        $aud.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('audio/mpeg')
        $form.Add($vid, 'video_file', "$($p.name)-base.mp4")
        $form.Add($aud, 'audio_file', "$($p.name).mp3")
        $form.Add((New-Object System.Net.Http.StringContent('eleven_lipsync_v1')), 'model_id')
        $form.Add((New-Object System.Net.Http.StringContent("SignalDesk reel $Slug $($p.name)")), 'reference')
        $resp = $client.PostAsync("$base/v1/lipsync", $form).GetAwaiter().GetResult()
        $txt = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $vid.Dispose(); $aud.Dispose()
        if (-not $resp.IsSuccessStatusCode) { throw ("lipsync create failed ($([int]$resp.StatusCode)): " + $txt) }
        $job = $txt | ConvertFrom-Json
        $done = $false
        for ($i = 0; $i -lt 60 -and -not $done; $i++) {
            Start-Sleep -Seconds 15
            $j = Invoke-RestMethod -Uri "$base/v1/lipsync/$($job.lipsync_id)" -Headers $h -TimeoutSec 60
            Write-Host ("    status: " + $j.status)
            if ($j.status -eq 'completed') {
                Invoke-WebRequest -UseBasicParsing -Uri $j.outputs.synced_video -OutFile (Join-Path $dir "$($p.name)-lipsync.mp4") -TimeoutSec 300
                Write-Host "    saved $($p.name)-lipsync.mp4" -ForegroundColor Green
                $done = $true
            }
            elseif ($j.status -eq 'failed') { throw ('lip sync failed: ' + ($j.error | ConvertTo-Json -Compress)) }
        }
        if (-not $done) { throw "lip sync still running after 15 minutes; job $($job.lipsync_id)" }
    }
}

$after = Credits
Write-Host ''
Write-Host ("Done ({0}). Credits used by this step: {1}" -f $Step, ($after - $before)) -ForegroundColor Yellow
