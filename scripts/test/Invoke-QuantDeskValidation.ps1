[CmdletBinding()]
param([string]$RepoRoot = (Join-Path $PSScriptRoot '../..'), [switch]$ConfirmStoppedWriters)
$ErrorActionPreference = 'Stop'
if (-not $ConfirmStoppedWriters) { throw 'Stop the API and all Arena/trading writers first.' }
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
if (-not (Test-Path -LiteralPath (Join-Path $repo 'apps/api/QuantDesk.sln') -PathType Leaf)) { throw 'Invalid repository root.' }
& (Join-Path $PSScriptRoot 'Assert-QuantDeskWritersStopped.ps1')
function Invoke-Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE." }
}
$old = [Environment]::GetEnvironmentVariable('QD_TEST_CONNECTION_STRING','Process')
Push-Location $repo
try {
    $lines = Get-Content -LiteralPath (Join-Path $repo 'infra/compose/.env')
    $passwordLine = $lines | Where-Object { $_ -match '^\s*QD_APP_DB_PASSWORD=' } | Select-Object -First 1
    if (-not $passwordLine) { throw 'QD_APP_DB_PASSWORD missing from local compose .env.' }
    $password = $passwordLine.Substring($passwordLine.IndexOf('=')+1).Trim().Trim('"').Trim("'")
    if ([string]::IsNullOrWhiteSpace($password)) { throw 'Local database password is empty.' }
    $portLine = $lines | Where-Object { $_ -match '^\s*QD_PG_PORT=' } | Select-Object -First 1
    $port = 5433
    if ($portLine) {
        $portValue = $portLine.Substring($portLine.IndexOf('=')+1).Trim().Trim('"').Trim("'")
        if (-not [int]::TryParse($portValue,[ref]$port) -or $port -lt 1 -or $port -gt 65535) { throw 'Invalid QD_PG_PORT.' }
    }
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    $builder['Host'] = '127.0.0.1'
    $builder['Port'] = $port
    $builder['Database'] = 'quantdesk_test'
    $builder['Username'] = 'qd_app'
    $builder['Password'] = $password
    $env:QD_TEST_CONNECTION_STRING = $builder.ConnectionString
    Remove-Variable password, passwordLine, lines, builder
    Write-Host 'Using local quantdesk_test (not quantdesk).'
    Invoke-Checked 'dotnet' @('build','apps/api/src/QuantDesk.Api/QuantDesk.Api.csproj','--no-incremental','-warnaserror')
    Invoke-Checked 'dotnet' @('test','apps/api/tests/QuantDesk.UnitTests/QuantDesk.UnitTests.csproj')
    Invoke-Checked 'dotnet' @('test','apps/api/tests/QuantDesk.IntegrationTests/QuantDesk.IntegrationTests.csproj')
    & (Join-Path $repo 'scripts/test/Test-ArenaPersistence.ps1') -RepoRoot $repo -ConfirmStoppedWriters
    Push-Location (Join-Path $repo 'apps/web')
    try {
        Invoke-Checked 'npm.cmd' @('run','build')
        Invoke-Checked 'npm.cmd' @('test')
    } finally { Pop-Location }
    Write-Host 'QUANTDESK VALIDATION PASSED' -ForegroundColor Green
} finally {
    [Environment]::SetEnvironmentVariable('QD_TEST_CONNECTION_STRING',$old,'Process')
    Pop-Location
}
