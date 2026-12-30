$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not (Test-Path '.venv\Scripts\python.exe')) {
        if (Get-Command py -ErrorAction SilentlyContinue) { & py -3.13 -m venv .venv }
        else { & python -m venv .venv }
        if ($LASTEXITCODE -ne 0) { throw 'Python 3.13 is required. Install it and retry.' }
    }
    $python = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
    & $python -c "import sys; assert sys.version_info[:2] == (3, 13), 'Python 3.13 required'"
    if ($LASTEXITCODE -ne 0) { throw 'Use a Python 3.13 virtual environment.' }
    & $python -m pip install -r requirements-dev.txt
    if ($LASTEXITCODE -ne 0) { throw 'Dependency installation failed.' }
    & $python -m pytest -q
    if ($LASTEXITCODE -ne 0) { throw 'Q01 tests failed.' }
    Write-Host 'Q01 SETUP AND TESTS PASSED' -ForegroundColor Green
} finally { Pop-Location }
