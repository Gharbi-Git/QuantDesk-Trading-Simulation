param([string]$RepoRoot = (Get-Location).Path)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$api = Join-Path $repo 'apps/api/src/QuantDesk.Api/QuantDesk.Api.csproj'
$tests = Join-Path $repo 'apps/api/tests/QuantDesk.IntegrationTests/QuantDesk.IntegrationTests.csproj'
$old = $env:QD_TEST_API_COMPOSITION
$oldEnabled = $env:ExchangeOperational__Enabled
$oldLegacy = $env:ExchangeDevelopment__Enabled
try {
    $env:ExchangeOperational__Enabled = 'false'
    $env:ExchangeDevelopment__Enabled = 'false'
    dotnet build $api --configuration Debug
    if ($LASTEXITCODE -ne 0) { throw 'Main API build failed.' }
    dotnet test $tests --configuration Debug --filter 'FullyQualifiedName~AuthorizationHttpTests|FullyQualifiedName~OperationalApiDisabledTests'
    if ($LASTEXITCODE -ne 0) { throw 'Main API authorization regression failed.' }
    $env:QD_TEST_API_COMPOSITION = '1'
    & "$PSScriptRoot\Test-ExchangeAuthenticatedRotation.ps1" -RepoRoot $repo
    Write-Host 'M06 API COMPOSITION SMOKE PASSED' -ForegroundColor Green
} finally {
    $env:QD_TEST_API_COMPOSITION = $old
    $env:ExchangeOperational__Enabled = $oldEnabled
    $env:ExchangeDevelopment__Enabled = $oldLegacy
}
