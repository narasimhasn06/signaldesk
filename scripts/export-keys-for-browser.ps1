# SignalDesk: turn the secrets in .env into a CSV that Chrome / Edge Password Manager can import.
# Run from the repo root:
#   powershell -ExecutionPolicy Bypass -File .\scripts\export-keys-for-browser.ps1
# Then import .local\signaldesk-keys-for-browser.csv in the browser and DELETE the CSV straight away
# (it holds the secrets in plain text). The CSV is written to .local\, which git ignores.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
if (-not (Test-Path '.env')) { Write-Host '.env not found' -ForegroundColor Red; exit 1 }

$envVars = @{}
foreach ($line in Get-Content '.env') {
    if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') { $envVars[$Matches[1]] = $Matches[2].Trim("'").Trim('"') }
}

# name shown in the browser | site the entry belongs to | username field | .env key holding the secret | note
$entries = @(
    @('SignalDesk - Postgres (local)',            'http://localhost:5436',               'signaldesk',             'POSTGRES_PASSWORD',     'Local Docker database password'),
    @('SignalDesk - JWT signing key (local)',     'http://localhost:8092',               'jwt-signing-key',        'JWT_SIGNING_KEY',       'API token signing key'),
    @('SignalDesk - owner sign-in (local)',       'http://localhost:5176',               'owner@signaldesk.test',  'SEED_OWNER_PASSWORD',   'Seeded owner account'),
    @('SignalDesk - editor sign-in (local)',      'http://localhost:5176',               'editor@signaldesk.test', 'SEED_EDITOR_PASSWORD',  'Seeded editor account'),
    @('SignalDesk - viewer sign-in (local)',      'http://localhost:5176',               'viewer@kodulabs.test'  , 'SEED_VIEWER_PASSWORD',  'Seeded viewer account'),
    @('SignalDesk - demo sign-in (local)',        'http://localhost:5176',               'demo@signaldesk.test',   'SEED_DEMO_PASSWORD',    'Seeded demo viewer account'),
    @('SignalDesk - n8n encryption key',          'http://localhost:5682',               'N8N_ENCRYPTION_KEY',     'N8N_ENCRYPTION_KEY',    'Losing this makes saved n8n credentials unreadable'),
    @('SignalDesk - Gemini API key',              'https://aistudio.google.com',         'signaldesk',             'GEMINI_API_KEY',        'Project SignalDesk AI (gen-lang-client-0492617618), prepay billing'),
    @('SignalDesk - ElevenLabs API key',          'https://elevenlabs.io',               'signaldesk',             'ELEVENLABS_API_KEY',    'Restricted key: TTS, Voices read, Lipsync write, User, STT, Forced alignment, Models'),
    @('SignalDesk - Telegram bot token',          'https://t.me/signaldesk_echo_bot',    'signaldesk_echo_bot',    'TELEGRAM_BOT_TOKEN',    'Echo (SignalDesk) bot, from BotFather'),
    @('SignalDesk - LinkedIn client secret',      'https://www.linkedin.com/developers', '869hwf5wo8pvon',         'LINKEDIN_CLIENT_SECRET','LinkedIn app SignalDesk (264669903); username = client id'),
    @('SignalDesk - Google OAuth client secret',  'https://console.cloud.google.com',    'GOOGLE_CLIENT_ID',       'GOOGLE_CLIENT_SECRET',  'Project signaldesk-518411, client SignalDesk local (YouTube)'),
    @('SignalDesk - Instagram system-user token', 'https://developers.facebook.com',     '17841410735826409',      'INSTAGRAM_ACCESS_TOKEN','Meta app 1872281273894545, Unified login, never expires; username = IG user id'),
    @('SignalDesk - Meta app secret',             'https://developers.facebook.com',     '1872281273894545',       'INSTAGRAM_APP_SECRET',  'Optional; only if filled in .env'),
    @('SignalDesk - R2 access key',               'https://dash.cloudflare.com',         'R2_ACCESS_KEY_ID',       'R2_SECRET_ACCESS_KEY',  'Token signaldesk-media-rw, bucket signaldesk-media')
)

function Csv([string]$v) { '"' + ($v -replace '"', '""') + '"' }

$rows = @('name,url,username,password,note')
$saved = 0; $skipped = @()
foreach ($e in $entries) {
    $secret = $envVars[$e[3]]
    if (-not $secret) { $skipped += $e[3]; continue }
    $user = $e[2]
    if ($envVars.ContainsKey($user)) { $user = $envVars[$user] }      # e.g. GOOGLE_CLIENT_ID, R2_ACCESS_KEY_ID -> their values
    if ($user -eq 'N8N_ENCRYPTION_KEY') { $user = 'n8n' }
    $note = $e[4]
    if ($e[3] -eq 'R2_SECRET_ACCESS_KEY' -and $envVars['R2_ACCOUNT_ID']) { $note += '; account id ' + $envVars['R2_ACCOUNT_ID'] }
    $rows += (@((Csv $e[0]), (Csv $e[1]), (Csv $user), (Csv $secret), (Csv $note)) -join ',')
    $saved++
}

New-Item -ItemType Directory -Force -Path '.local' | Out-Null
$out = Join-Path $root '.local\signaldesk-keys-for-browser.csv'
[IO.File]::WriteAllLines($out, $rows, (New-Object Text.UTF8Encoding($false)))

Write-Host "Wrote $saved entries to $out" -ForegroundColor Green
if ($skipped.Count) { Write-Host ('Skipped (empty in .env): ' + ($skipped -join ', ')) -ForegroundColor Yellow }
Write-Host ''
Write-Host 'Next: import it in the browser, then delete it:' -ForegroundColor Cyan
Write-Host '  Chrome: chrome://password-manager/settings  -> Import passwords -> Select file'
Write-Host '  Edge:   edge://wallet/passwords             -> ... (More) -> Import passwords'
Write-Host "  Then:   Remove-Item '$out'"
