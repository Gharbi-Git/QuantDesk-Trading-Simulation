# Windows offline tool: creates a verified COPY only. Does not retire the source epoch.
param([Parameter(Mandatory=$true)][string]$Journal,
      [Parameter(Mandatory=$true)][guid]$Epoch,
      [Parameter(Mandatory=$true)][ValidateRange(0,2048)][long]$ExpectedHead,
      [Parameter(Mandatory=$true)][string]$ArchiveRoot,
      [Parameter(Mandatory=$true)][string]$Verifier)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'This snapshot wrapper requires Windows file-sharing semantics.' }
if ($Epoch -eq [guid]::Empty) { throw 'Nonzero epoch required.' }
$source = (Resolve-Path -LiteralPath $Journal).Path
$exe = (Resolve-Path -LiteralPath $Verifier).Path
$root = (Resolve-Path -LiteralPath $ArchiveRoot).Path
if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw 'ArchiveRoot must be an existing trusted local directory.' }
$target = Join-Path $root ($Epoch.ToString('D') + '-' + $ExpectedHead)
if (Test-Path -LiteralPath $target) { throw 'Archive already exists; refusing overwrite.' }
$staging = Join-Path $root ('.staging-' + [guid]::NewGuid().ToString('N'))
$inputFile = $null; $outputFile = $null; $created = $false
try {
    # Reject a running engine. Keep the exclusive handle until publication.
    $inputFile = [IO.File]::Open($source,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None)
    if ($inputFile.Length -gt (64*1024*1024)) { throw 'Journal exceeds native maximum size.' }
    New-Item -ItemType Directory -Path $staging | Out-Null
    $created = $true
    $copy = Join-Path $staging 'journal.v4'
    $outputFile = [IO.File]::Open($copy,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    $inputFile.CopyTo($outputFile)
    $outputFile.Flush($true); $outputFile.Dispose(); $outputFile = $null
    $sha = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash.ToLowerInvariant()
    $check = & $exe $copy ($Epoch.ToString('D')) $ExpectedHead
    if ($LASTEXITCODE -ne 0 -or ($check -join "`n") -ne "VERIFIED V4 DRAINED $ExpectedHead") { throw 'Native journal verification failed.' }
    if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sha) { throw 'Snapshot changed during verification.' }
    $meta = [ordered]@{ classification='engine-drained-copy-only'; journalEpoch=$Epoch.ToString('D'); journalFormat=4; commandHead=$ExpectedHead; openOrders=0; sha256=$sha; byteLength=$inputFile.Length; createdUtc=[DateTime]::UtcNow.ToString('o'); databaseCertified=$false }
    $meta | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $staging 'manifest.json') -Encoding UTF8
    [IO.Directory]::Move($staging,$target)
    $created = $false
    Write-Host "Verified engine snapshot: $target" -ForegroundColor Green
    Write-Host 'Source journal and database unchanged. NOT authorization to rotate.'
} finally {
    if ($null -ne $outputFile) { $outputFile.Dispose() }
    if ($null -ne $inputFile) { $inputFile.Dispose() }
    if ($created) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction Stop }
}
