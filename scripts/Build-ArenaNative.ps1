$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Get-Command cmake -ErrorAction SilentlyContinue)) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path -LiteralPath $vswhere) {
        $vs = & $vswhere -latest -products '*' -property installationPath
        if ($vs) {
            $bin = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin'
            if (Test-Path -LiteralPath (Join-Path $bin 'cmake.exe')) { $env:Path = "$bin;$env:Path" }
            if (-not $env:VCPKG_ROOT -and (Test-Path -LiteralPath (Join-Path $vs 'VC\vcpkg'))) { $env:VCPKG_ROOT = Join-Path $vs 'VC\vcpkg' }
        }
    }
}
if (-not (Get-Command cmake -ErrorAction SilentlyContinue)) { throw 'CMake unavailable. Open Developer PowerShell for Visual Studio and retry.' }
& (Join-Path $repo 'engines\exchange\transport\outcomes\Test-ArenaTransport.ps1') -RepoRoot $repo
if (-not (Test-Path -LiteralPath "$HOME\QuantDeskBuild\exchange-arena-transport-build\Debug\qd_exchange_arena.exe")) { throw 'Native executable missing.' }
Write-Host 'Arena native executable ready. Restart QuantDesk normally.' -ForegroundColor Green
