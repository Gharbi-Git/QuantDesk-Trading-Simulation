[CmdletBinding()]
param([switch]$Build)
$ErrorActionPreference='Stop'
Set-Location (Resolve-Path (Join-Path $PSScriptRoot '../../../..')).Path
function Assert-Exit([string]$Gate) {if ($LASTEXITCODE -ne 0) {throw "$Gate failed"}}
py -3 -m unittest discover -s services/strategy-runner/tools/acceptance -p 'test_*.py'; Assert-Exit 'Acceptance tool regression'
py -3 -m unittest discover -s services/strategy-runner/tools/worker -p 'test_cache_maintenance.py'; Assert-Exit 'Cache maintenance regression'
git diff --check; Assert-Exit 'Git whitespace'
if ($Build) {
    dotnet build apps/api/QuantDesk.sln -warnaserror; Assert-Exit '.NET build'
    cargo test --manifest-path services/strategy-runner/Cargo.toml --locked; Assert-Exit 'Rust regression'
    cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked -- -D warnings; Assert-Exit 'Rust clippy'
}
Write-Host 'M05_I7F_OFFLINE_REGRESSION_OK'
