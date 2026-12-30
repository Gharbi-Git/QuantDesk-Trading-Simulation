#requires -Version 5.1
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
& python (Join-Path $root 'scripts/dev/quantdesk.py') infra
if ($LASTEXITCODE -ne 0) { throw 'Docker infrastructure startup failed.' }
