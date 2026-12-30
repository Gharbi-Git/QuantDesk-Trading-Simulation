param([Parameter(Mandatory=$true)][string]$RepoRoot)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$prefix = "$HOME\QuantDeskBuild\grpc-probe-build\vcpkg_installed"
$build = "$HOME\QuantDeskBuild\exchange-arena-transport-build"
if (-not $env:VCPKG_ROOT) { $env:VCPKG_ROOT = 'C:\Program Files\Microsoft Visual Studio\18\Community\VC\vcpkg' }
$toolchain = Join-Path $env:VCPKG_ROOT 'scripts\buildsystems\vcpkg.cmake'
foreach ($path in @($toolchain, "$prefix\x64-windows\share\grpc", "$prefix\x64-windows\tools\protobuf\protoc.exe")) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing existing dependency: $path. Do not reinstall automatically." }
}
foreach ($command in @('cmake','ctest','dotnet')) { Get-Command $command -ErrorAction Stop | Out-Null }
cmake -S $PSScriptRoot -B $build -A x64 "-DQD_REPO_ROOT=$repo" "-DCMAKE_TOOLCHAIN_FILE=$toolchain" "-DVCPKG_INSTALLED_DIR=$prefix" -DVCPKG_MANIFEST_MODE=ON -DVCPKG_MANIFEST_INSTALL=OFF -DVCPKG_TARGET_TRIPLET=x64-windows -DVCPKG_HOST_TRIPLET=x64-windows
if ($LASTEXITCODE -ne 0) { throw 'Configuration failed.' }
cmake --build $build --config Debug --target qd_exchange_arena qd_exchange_outcomes qd_outcomes_adapter_tests --clean-first
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
ctest --test-dir $build -C Debug -R "^outcomes_adapter$" --output-on-failure
if ($LASTEXITCODE -ne 0) { throw 'Native adapter test failed.' }
$exe = "$build\Debug\qd_exchange_arena.exe"
$dir = Join-Path ([IO.Path]::GetTempPath()) ('qd-arena-mtls-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $dir | Out-Null
    # Run only in the current user's private temporary directory; no certificate-store installation.
    dotnet run --project "$PSScriptRoot\arena-smoke\QuantDesk.Exchange.ArenaSmoke.csproj" --configuration Debug -- $exe $dir
    if ($LASTEXITCODE -ne 0) { throw 'Arena mTLS authentication test failed.' }

} finally {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}
