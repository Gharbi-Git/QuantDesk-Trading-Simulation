[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
# Read-only preflight: never kill an unrelated process or stop the database.
$api = @(Get-Process -Name 'QuantDesk.Api' -ErrorAction SilentlyContinue)
$listeners = @(Get-NetTCPConnection -LocalPort 5144,5173 -State Listen -ErrorAction SilentlyContinue)
if ($api.Count -or $listeners.Count) {
    if ($api.Count) { $api | Select-Object Id,ProcessName | Format-Table | Out-Host }
    if ($listeners.Count) { $listeners | Select-Object LocalPort,OwningProcess | Format-Table | Out-Host }
    throw 'QuantDesk validation blocked BEFORE build: close API/Vite/debug/watch terminals (Ctrl+C), stop native Arena writers, then retry. Keep PostgreSQL and Keycloak running.'
}
Write-Host 'Preflight: API process and development listener ports are clear. Native writers must also be stopped.' -ForegroundColor Green
