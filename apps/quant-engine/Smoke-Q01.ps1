$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $python = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
    if (-not (Test-Path -LiteralPath $python)) { throw 'Run Setup-Q01.ps1 first.' }
    & $python -m pytest -q
    if ($LASTEXITCODE -ne 0) { throw 'Q01 smoke failed.' }
    $health = Invoke-RestMethod -Uri 'http://127.0.0.1:8071/api/quant/health' -TimeoutSec 10
    if ($health.status -ne 'ok' -or $health.version -ne 'q01.1') { throw 'Unexpected service health.' }
    & $python -m tests.live_smoke
    if ($LASTEXITCODE -ne 0) { throw 'Live service smoke failed.' }
    Write-Host 'Q01 LIVE SMOKE PASSED' -ForegroundColor Green
} finally { Pop-Location }
