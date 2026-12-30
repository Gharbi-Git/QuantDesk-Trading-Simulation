param([string]$BuildDir = "$HOME\QuantDeskBuild\exchange-journal-lifecycle-build")
$ErrorActionPreference = 'Stop'
function Check-Exit([string]$label) { if ($LASTEXITCODE -ne 0) { throw "$label failed (exit $LASTEXITCODE)." } }
& cmake -S $PSScriptRoot -B $BuildDir
Check-Exit 'Lifecycle configure'
& cmake --build $BuildDir --config Debug --clean-first
Check-Exit 'Lifecycle build'
& ctest --test-dir $BuildDir -C Debug --output-on-failure
Check-Exit 'Lifecycle native tests'
$root = Join-Path ([IO.Path]::GetTempPath()) ('qd-lifecycle-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $fixture = Join-Path $root 'fixture.v4'
    $exe = Join-Path $BuildDir 'Debug\qd_journal_verify.exe'
    $tests = Join-Path $BuildDir 'Debug\qd_journal_verify_tests.exe'
    & $tests $fixture
    Check-Exit 'Generate isolated fixture'
    $archives = Join-Path $root 'archives'; New-Item -ItemType Directory -Path $archives | Out-Null
    $epoch = '12345678-1234-4234-8234-123456789abc'
    $original = (Get-FileHash -LiteralPath $fixture).Hash
    $params = @{ Journal=$fixture; Epoch=$epoch; ExpectedHead=4; ArchiveRoot=$archives; Verifier=$exe }
    & "$PSScriptRoot\Save-DrainedJournalSnapshot.ps1" @params
    $target = Join-Path $archives "${epoch}-4"
    $manifest = Get-Content -LiteralPath (Join-Path $target 'manifest.json') -Raw | ConvertFrom-Json
    if ($manifest.databaseCertified -ne $false -or $manifest.commandHead -ne 4 -or $manifest.sha256 -ne $original.ToLowerInvariant() -or (Get-FileHash -LiteralPath (Join-Path $target 'journal.v4')).Hash -ne $original) { throw 'Snapshot metadata/hash mismatch.' }
    function Must-Refuse([scriptblock]$action) { $refused=$false; try { & $action } catch { $refused=$true }; if (-not $refused) { throw 'Expected snapshot refusal.' } }
    Must-Refuse { & "$PSScriptRoot\Save-DrainedJournalSnapshot.ps1" @params }
    $params.ExpectedHead=3
    Must-Refuse { & "$PSScriptRoot\Save-DrainedJournalSnapshot.ps1" @params }
    $params.ExpectedHead=5
    $locked=[IO.File]::Open($fixture,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try { Must-Refuse { & "$PSScriptRoot\Save-DrainedJournalSnapshot.ps1" @params } } finally { $locked.Dispose() }
    if ((Get-FileHash -LiteralPath $fixture).Hash -ne $original -or @(Get-ChildItem -LiteralPath $archives -Force).Count -ne 1) { throw 'Unexpected modification or leftover staging.' }
    Write-Host 'M06 JOURNAL SNAPSHOT SMOKE PASSED' -ForegroundColor Green
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
