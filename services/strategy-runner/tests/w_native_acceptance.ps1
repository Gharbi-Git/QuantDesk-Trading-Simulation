# Phase W candidate: run native worker adapter and previous D/E regressions.
# Does not assert completion of production coordination or entire daemon acceptance.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidateSet('W7A','W7D')][string]$Checkpoint,
    [string]$Wheelhouse='C:\QuantDesk\phase-d\wheelhouse',
    [string]$Catalog='C:\QuantDesk\phase-d\catalog.json',
    [string]$Request='C:\QuantDesk\phase-d\request.json',
    [switch]$CleanHostServiceAcceptance
)
$ErrorActionPreference='Stop'
foreach ($Path in @($Wheelhouse,$Catalog,$Request)) { if (-not (Test-Path $Path)) { throw "Missing approved dependency input: $Path" } }
$DCheckpoint=if ($Checkpoint -eq 'W7D') {'D7D'} else {'D7A'}
$ArgsForD=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $PSScriptRoot 'd_native_acceptance.ps1'),'-Checkpoint',$DCheckpoint,'-Wheelhouse',$Wheelhouse,'-Catalog',$Catalog,'-Request',$Request,'-WorkerAcceptance')
if ($CleanHostServiceAcceptance) { $ArgsForD += '-CleanHostServiceAcceptance' }
& powershell.exe @ArgsForD
if ($LASTEXITCODE -ne 0) { throw 'Worker adapter or previous regression acceptance failed; preserve resource identities' }
Write-Host "M05_${Checkpoint}_NATIVE_ADAPTER_CHECKS_PASSED"

if ($CleanHostServiceAcceptance) { Write-Host "M05_${Checkpoint}_DAEMON_AND_HARDENING_SELECTED_CHECKS_PASSED" }
