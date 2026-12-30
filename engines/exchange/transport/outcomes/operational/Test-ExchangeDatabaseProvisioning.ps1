param([string]$RepoRoot = (Get-Location).Path)
$ErrorActionPreference = 'Stop'
$old = $env:QD_TEST_PROVISIONING
try {
    dotnet build "$PSScriptRoot\provisioning\QuantDesk.Exchange.Provisioning.csproj" --configuration Debug
    if ($LASTEXITCODE -ne 0) { throw 'Provisioning CLI build failed.' }
    $env:QD_TEST_PROVISIONING = '1'
    & "$PSScriptRoot\Test-ExchangeApiComposition.ps1" -RepoRoot $RepoRoot
    Write-Host 'M06 DATABASE PROVISIONING SMOKE PASSED' -ForegroundColor Green
} finally { $env:QD_TEST_PROVISIONING = $old }
