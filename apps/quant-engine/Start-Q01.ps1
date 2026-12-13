$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $python = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
    if (-not (Test-Path -LiteralPath $python)) { throw 'Run Setup-Q01.ps1 first.' }
    Write-Host 'Open http://127.0.0.1:8071 in your browser. Ctrl+C to stop.'
    & $python -m uvicorn app.main:app --host 127.0.0.1 --port 8071
    if ($LASTEXITCODE -ne 0) { throw 'Q01 server exited with an error.' }
} finally { Pop-Location }
