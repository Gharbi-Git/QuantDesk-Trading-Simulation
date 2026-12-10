# Phase W candidate: run native worker adapter and previous D/E regressions.
# Does not assert completion of production coordination or entire daemon acceptance.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidateSet('W7A','W7D','W8A','W8F')][string]$Checkpoint,
    [string]$Wheelhouse='C:\QuantDesk\phase-d\wheelhouse',
    [string]$Catalog='C:\QuantDesk\phase-d\catalog.json',
    [string]$Request='C:\QuantDesk\phase-d\request.json',
    [switch]$CleanHostServiceAcceptance,
    [switch]$Benchmark
)
$ErrorActionPreference='Stop'
foreach ($Path in @($Wheelhouse,$Catalog,$Request)) { if (-not (Test-Path $Path)) { throw "Missing approved dependency input: $Path" } }
if ($Checkpoint -in @('W8A','W8F')) {
    $Runner=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
    $Python=Get-Command py.exe -ErrorAction SilentlyContinue
    $Prefix=@('-3')
    if (-not $Python) { $Python=Get-Command python.exe -ErrorAction Stop; $Prefix=@() }
    foreach ($Test in @('test_cache_maintenance.py','test_qec_terminal.py')) {
        & $Python.Source @Prefix (Join-Path $Runner "tools\worker\$Test")
        if ($LASTEXITCODE -ne 0) { throw "W8 host contract test failed: $Test (QEC schema validator dependencies required)" }
    }
    Write-Host 'M05_W8_HOST_CONTRACT_CHECKS_PASSED'
}
$DCheckpoint=if ($Checkpoint -in @('W7D','W8F')) {'D7D'} else {'D7A'}
$ArgsForD=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $PSScriptRoot 'd_native_acceptance.ps1'),'-Checkpoint',$DCheckpoint,'-Wheelhouse',$Wheelhouse,'-Catalog',$Catalog,'-Request',$Request,'-WorkerAcceptance')
if ($Checkpoint -in @('W8A','W8F')) { $ArgsForD += '-W8Acceptance' }
if ($Benchmark -or $Checkpoint -eq 'W8F') { $ArgsForD += '-WorkerBenchmark' }
if ($Checkpoint -eq 'W8F' -and -not $CleanHostServiceAcceptance) { throw 'W8F requires explicit clean-host acceptance authorization' }
if ($CleanHostServiceAcceptance) { $ArgsForD += '-CleanHostServiceAcceptance' }
& powershell.exe @ArgsForD
if ($LASTEXITCODE -ne 0) { throw 'Worker adapter or previous regression acceptance failed; preserve resource identities' }
Write-Host "M05_${Checkpoint}_NATIVE_ADAPTER_CHECKS_PASSED"

if ($CleanHostServiceAcceptance) { Write-Host "M05_${Checkpoint}_DAEMON_AND_HARDENING_SELECTED_CHECKS_PASSED" }

if ($Checkpoint -eq 'W8F') { Write-Host "M05_W8F_SELECTED_CHECKS_PASSED" }
