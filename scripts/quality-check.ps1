# SignalDesk quality check: the real Gemini models on mistakes that really happened, and on good drafts that must pass.
#   powershell -ExecutionPolicy Bypass -File .\scripts\quality-check.ps1
# It writes nothing to SignalDesk and publishes nothing. It uses GEMINI_API_KEY from .env (never shown) and costs a few cents.
# Run it after every change to a prompt or a model. The report goes to .local\quality-report.txt.
#   -Writer <model>  -Editor <model>   try other models than the ones SignalDesk uses

param([string]$Writer = '', [string]$Editor = '')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$report = Join-Path $root (Join-Path '.local' 'quality-report.txt')
$names = 'QUALITY_GEMINI_KEY', 'QUALITY_MODEL', 'QUALITY_WRITER_MODEL', 'QUALITY_EDITOR_MODEL', 'QUALITY_REPORT'
$code = 1
try {
    if (-not (Test-Path '.env')) { throw '.env is missing in the project folder.' }
    $vars = @{}
    foreach ($line in Get-Content '.env') {
        if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') { $vars[$Matches[1]] = $Matches[2].Trim("'").Trim('"') }
    }
    if (-not $vars['GEMINI_API_KEY']) { throw 'GEMINI_API_KEY is empty in .env.' }
    New-Item -ItemType Directory -Force -Path '.local' | Out-Null
    if (Test-Path $report) { [IO.File]::WriteAllText($report, '') }
    $env:QUALITY_GEMINI_KEY = $vars['GEMINI_API_KEY']
    $env:QUALITY_MODEL = "$($vars['GEMINI_MODEL'])"
    $env:QUALITY_WRITER_MODEL = $(if ($Writer) { $Writer } else { "$($vars['GEMINI_WRITER_MODEL'])" })
    $env:QUALITY_EDITOR_MODEL = $(if ($Editor) { $Editor } else { "$($vars['GEMINI_EDITOR_MODEL'])" })
    $env:QUALITY_REPORT = $report
    Write-Host 'Asking the real models. This takes about 3 to 6 minutes...' -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    dotnet test tests\SignalDesk.Tests -c Release --filter 'Category=Live' --nologo -v quiet
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $text = if (Test-Path $report) { [IO.File]::ReadAllText($report) } else { '' }
    if (-not $text) { throw 'No report was written: see the message above.' }
    try { [Console]::OutputEncoding = New-Object Text.UTF8Encoding $false } catch { }
    Write-Host ''
    Write-Host $text
    Write-Host "Saved in $report" -ForegroundColor Cyan
} catch {
    Write-Host "FAILED: $($_.Exception.Message)" -ForegroundColor Red
    $code = 1
} finally {
    foreach ($n in $names) { Remove-Item "Env:$n" -ErrorAction SilentlyContinue }
}
exit $code
