param([string]$RepoRoot = (Join-Path $PSScriptRoot '../..'), [switch]$ConfirmStoppedWriters)
$ErrorActionPreference = 'Stop'
if (-not $ConfirmStoppedWriters) { throw 'Stop API, trading and Arena writers first; pass -ConfirmStoppedWriters.' }
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$oldPassword = [Environment]::GetEnvironmentVariable('QD_ARENA_TEST_PASSWORD','Process')
try {
    if (-not $env:QD_TEST_CONNECTION_STRING) {
        $secure = Read-Host 'Password for qd_app in local quantdesk_test' -AsSecureString
        $env:QD_ARENA_TEST_PASSWORD = [System.Net.NetworkCredential]::new('', $secure).Password
    }
    $project = Join-Path $repo 'scripts/test/arena-persistence-smoke/QuantDesk.Arena.PersistenceSmoke.csproj'
    $migration = Join-Path $repo 'apps/api/src/QuantDesk.Modules/Arena/Infrastructure/Persistence/0001_arena.sql'
    & dotnet run --project $project -- $migration
    if ($LASTEXITCODE -ne 0) { throw 'M13 Arena persistence smoke failed.' }
} finally {
    [Environment]::SetEnvironmentVariable('QD_ARENA_TEST_PASSWORD',$oldPassword,'Process')
}
