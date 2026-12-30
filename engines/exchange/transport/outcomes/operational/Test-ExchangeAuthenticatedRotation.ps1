param([string]$RepoRoot = (Get-Location).Path)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$exe = "$HOME\QuantDeskBuild\exchange-outcomes-transport-build\Debug\qd_exchange_outcomes.exe"
$verifier = "$HOME\QuantDeskBuild\exchange-journal-lifecycle-build\Debug\qd_journal_verify.exe"
foreach ($p in @($exe,$verifier)) { if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { throw "Missing validated native executable: $p" } }
$dir = Join-Path ([IO.Path]::GetTempPath()) ('qd-rotation-mtls-' + [Guid]::NewGuid().ToString('N'))
$previous = $env:QD_TEST_MTLS_DIRECTORY
try {
    New-Item -ItemType Directory -Path $dir | Out-Null
    dotnet run --project "$PSScriptRoot\..\mtls-smoke\QuantDesk.Exchange.MtlsSmoke.csproj" --configuration Debug -- $exe $dir
    if ($LASTEXITCODE -ne 0) { throw 'mTLS fixture validation failed.' }
    $env:QD_TEST_MTLS_DIRECTORY = $dir
    & "$PSScriptRoot\Test-ExchangeMultiEpochIntegration.ps1" -RepoRoot $repo
    Write-Host 'M06 AUTHENTICATED ROTATION SMOKE PASSED' -ForegroundColor Green
} finally {
    if ($null -eq $previous) { Remove-Item Env:\QD_TEST_MTLS_DIRECTORY -ErrorAction SilentlyContinue } else { $env:QD_TEST_MTLS_DIRECTORY = $previous }
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}
