[CmdletBinding()]
param([string]$RepoRoot = (Join-Path $PSScriptRoot '..'))
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$api = Join-Path $repo 'apps/api/src/QuantDesk.Api/QuantDesk.Api.csproj'
if (-not (Test-Path -LiteralPath $api -PathType Leaf)) { throw 'Invalid repository root.' }
function Test-QuantDeskApi {
    try {
        $health = Invoke-RestMethod -Uri 'http://127.0.0.1:5144/health' -TimeoutSec 2 -ErrorAction Stop
        return ($health.application -eq 'QuantDesk.Api' -and $health.status -eq 'healthy')
    } catch { return $false }
}
if (-not (Test-QuantDeskApi)) {
    $shell = (Get-Process -Id $PID).Path
    $escaped = $repo.Replace("'", "''")
    $command = "Set-Location -LiteralPath '$escaped'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project apps/api/src/QuantDesk.Api/QuantDesk.Api.csproj --no-launch-profile --urls http://127.0.0.1:5144; if (`$LASTEXITCODE -ne 0) { Write-Host 'API startup failed. Inspect errors above.' -ForegroundColor Red }"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    Start-Process -FilePath $shell -ArgumentList @('-NoExit','-EncodedCommand',$encoded)
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    while ([DateTime]::UtcNow -lt $deadline -and -not (Test-QuantDeskApi)) { Start-Sleep -Milliseconds 750 }
}
if (-not (Test-QuantDeskApi)) { throw 'QuantDesk API unavailable on 5144. Inspect the API terminal; verify Docker PostgreSQL and Keycloak are running. Vite was not started.' }
Write-Host 'QuantDesk API healthy at http://127.0.0.1:5144. Starting Vite.' -ForegroundColor Green
Push-Location (Join-Path $repo 'apps/web')
try { & npm.cmd run dev; if ($LASTEXITCODE -ne 0) { throw "Vite exited with code $LASTEXITCODE" } } finally { Pop-Location }
