[CmdletBinding()]
param([string]$RepoRoot=(Join-Path $PSScriptRoot '..'))
$ErrorActionPreference='Stop'
$repo=(Resolve-Path -LiteralPath $RepoRoot).Path
if (-not (Get-Command cmake -ErrorAction SilentlyContinue) -or -not (Get-Command ctest -ErrorAction SilentlyContinue)) {
    $vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($vs) {
            $bin=Join-Path $vs 'Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin'
            if (Test-Path -LiteralPath (Join-Path $bin 'cmake.exe') -PathType Leaf) { $env:Path="$bin;$env:Path" }
        }
    }
}
if (-not (Get-Command cmake -ErrorAction SilentlyContinue) -or -not (Get-Command ctest -ErrorAction SilentlyContinue)) { throw 'CMake/CTest unavailable. Open Developer PowerShell for Visual Studio 2026 and retry.' }
$source=Join-Path $repo 'engines/simulation-bridge'
$build=Join-Path $repo 'engines/out/build/simulation-bridge'
& cmake -S $source -B $build -G 'Visual Studio 18 2026' -A x64
if($LASTEXITCODE -ne 0){throw 'Simulation bridge configure failed.'}
& cmake --build $build --config Debug --target qd_simulation_match
if($LASTEXITCODE -ne 0){throw 'Simulation bridge build failed.'}
& ctest --test-dir $build -C Debug --output-on-failure
if($LASTEXITCODE -ne 0){throw 'Simulation bridge tests failed.'}
$exe=Join-Path $build 'Debug/qd_simulation_match.exe'
if(-not (Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Native bridge executable missing.'}
$env:QD_SIM_TEST_NATIVE=(Resolve-Path -LiteralPath $exe).Path
$env:Simulation__NativeExecutable=$env:QD_SIM_TEST_NATIVE
Write-Host 'SIMULATION NATIVE BUILD AND CONTRACT TESTS PASSED'
Write-Host "Native executable: $exe"
Write-Host 'Current PowerShell session configured for simulation integration tests and application startup.'
