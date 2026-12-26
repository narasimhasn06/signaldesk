# SignalDesk backup: copies the live Neon database to this laptop and proves that the copy can be restored.
#   powershell -ExecutionPolicy Bypass -File .\scripts\backup.ps1
# Run it before every push that has a database change, and once a week. Docker Desktop must be running.
# It only reads from Neon. Copies go to .local\backups (git-ignored); the newest 10 are kept.
# They hold customer content and encrypted sign-ins: don't upload or share them.

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$folder = Join-Path $root '.local\backups'
New-Item -ItemType Directory -Force -Path $folder | Out-Null

function Stop-With([string]$message) {
    Remove-Item Env:NEON_URL -ErrorAction SilentlyContinue
    if (docker ps -aq --filter 'name=^signaldesk-backup$') { docker rm -f signaldesk-backup | Out-Null }
    Write-Host "FAIL - $message" -ForegroundColor Red
    exit 1
}

$url = ''
foreach ($line in Get-Content '.env') {
    if ($line -match '^\s*NEON_DATABASE_URL\s*=\s*(.*?)\s*$') { $url = $Matches[1].Trim("'").Trim('"') }
}
if ($url -notmatch '^postgres(ql)?://') { Stop-With 'NEON_DATABASE_URL is missing in .env.' }

# A throw-away Postgres of its own, because pg_dump must be at least as new as the live database.
$version = '18'
$box = 'signaldesk-backup'

Write-Host ">>> 1. Start a temporary Postgres $version (the first run downloads it)" -ForegroundColor Cyan
if (docker ps -aq --filter "name=^$box$") { docker rm -f $box | Out-Null }
docker run -d --name $box -e POSTGRES_HOST_AUTH_METHOD=trust "postgres:$version-alpine" | Out-Null
if ($LASTEXITCODE -ne 0) { Stop-With 'Docker did not start Postgres. Is Docker Desktop running?' }
$ready = $false
for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
    Start-Sleep -Seconds 1
    docker exec $box pg_isready -q -h 127.0.0.1 -U postgres
    $ready = ($LASTEXITCODE -eq 0)
}
if (-not $ready) { Stop-With 'the temporary Postgres did not get ready within a minute.' }

Write-Host '>>> 2. Copy the live database' -ForegroundColor Cyan
$env:NEON_URL = $url
docker exec -e NEON_URL $box sh -c 'pg_dump $NEON_URL -Fc --no-owner --no-acl -f /tmp/signaldesk.dump'
if ($LASTEXITCODE -ne 0) { Stop-With "pg_dump could not read Neon. If it names a newer server version, change the version number in this script." }
Remove-Item Env:NEON_URL -ErrorAction SilentlyContinue

Write-Host '>>> 3. Restore it there, to prove that it works' -ForegroundColor Cyan
docker exec $box createdb -U postgres restore_check
if ($LASTEXITCODE -ne 0) { Stop-With 'could not create the test database.' }
docker exec $box pg_restore -U postgres -d restore_check --no-owner --no-acl --exit-on-error /tmp/signaldesk.dump
if ($LASTEXITCODE -ne 0) { Stop-With 'the copy could not be restored: do not rely on it.' }
$packs = 'select count(*) from content_packs;' | docker exec -i $box psql -U postgres -d restore_check -tA
$posts = 'select count(*) from publications;' | docker exec -i $box psql -U postgres -d restore_check -tA
if (-not $packs -or [int]"$packs".Trim() -lt 1) { Stop-With 'the restored copy has no content packs: do not rely on it.' }

Write-Host '>>> 4. Keep the file' -ForegroundColor Cyan
$name = 'signaldesk-{0}.dump' -f (Get-Date -Format 'yyyy-MM-dd-HHmm')
docker cp "${box}:/tmp/signaldesk.dump" (Join-Path $folder $name)
if ($LASTEXITCODE -ne 0) { Stop-With 'could not copy the file out of the container.' }
docker rm -f $box | Out-Null
Get-ChildItem $folder -Filter 'signaldesk-*.dump' | Sort-Object Name -Descending | Select-Object -Skip 10 | Remove-Item

$size = [math]::Round((Get-Item (Join-Path $folder $name)).Length / 1MB, 1)
Write-Host ''
Write-Host "OK - .local\backups\$name ($size MB), restored and checked: $("$packs".Trim()) packs, $("$posts".Trim()) publications." -ForegroundColor Green
