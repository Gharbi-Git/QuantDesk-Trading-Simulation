$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    $python = Join-Path $PSScriptRoot ".venv/Scripts/python.exe"
    if (!(Test-Path $python)) { throw "Create the existing Q01/ML research environment first." }
    & $python -m uvicorn ml.intelligence_api:app --host 127.0.0.1 --port 8072
    if ($LASTEXITCODE -ne 0) { throw "ML09 engine exited with error $LASTEXITCODE" }
} finally { Pop-Location }
