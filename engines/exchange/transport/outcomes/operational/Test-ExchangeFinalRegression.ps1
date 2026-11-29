[CmdletBinding()]
param([string]$RepoRoot = (Get-Location).Path, [switch]$ConfirmStoppedWriters)
if (-not $ConfirmStoppedWriters) { throw "Stop independent API, trading, recovery and portfolio writers before running. Then specify -ConfirmStoppedWriters." }
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$transport = Join-Path $repo 'engines/exchange/transport'
$outcomes = Join-Path $transport 'outcomes'
$tests = Join-Path $repo 'apps/api/tests'
$operational = Join-Path $outcomes 'operational'
$lifecycle = Join-Path $outcomes 'lifecycle'
$build = Join-Path $HOME 'QuantDeskBuild/engines-m06-regression'
$report = Join-Path $HOME ('QuantDeskBuild/reports/m06-final-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$steps = [System.Collections.Generic.List[object]]::new()
$state = 'FAILED'
$oldConnection = $env:QD_TEST_CONNECTION_STRING
$oldTls = $env:QD_TEST_MTLS_DIRECTORY
$oldVcpkg = $env:VCPKG_ROOT
$flagNames = @('ExchangeOperational__Enabled','ExchangeDevelopment__Enabled','QD_TEST_API_COMPOSITION','QD_TEST_PROVISIONING')
$oldFlags = @{}
foreach ($name in $flagNames) { $oldFlags[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }

$commit = 'unknown'
$trackedDirty = $null
$untrackedCount = $null
function Invoke-Stage([string]$Name, [scriptblock]$Action) {
    Write-Host "`n===== $Name =====" -ForegroundColor Cyan
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $result = 'FAILED'
    try {
        & $Action
        $result = 'PASSED'
    } finally {
        $watch.Stop()
        $steps.Add([pscustomobject]@{ name=$Name; result=$result; seconds=[Math]::Round($watch.Elapsed.TotalSeconds,2) })
    }
}
function Assert-Exit([string]$Operation) {
    if ($global:LASTEXITCODE -ne 0) { throw "$Operation failed (exit $global:LASTEXITCODE)." }
}
# Read Git metadata using the actual process exit code, independently of
# PowerShell's shared LASTEXITCODE variable and native pipeline handling.
function Invoke-GitMetadata([string]$Arguments) {
    $git = Get-Command git.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $info = [System.Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $git.Source
    $info.Arguments = $Arguments
    $info.WorkingDirectory = $repo
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.CreateNoWindow = $true
    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $info
    try {
        if (-not $process.Start()) { throw "Could not launch git $Arguments." }
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $code = $process.ExitCode
        $output = $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($code -ne 0) { throw "git $Arguments failed (actual process exit $code): $errorText" }
        if ($errorText.Trim()) { Write-Warning $errorText.Trim() }
        $output -split '\r?\n' | Where-Object { $_.Length -gt 0 }
    } finally { $process.Dispose() }
}
function Invoke-ApiTests([string]$Name) {
    $project = Join-Path $tests "$Name/$Name.csproj"
    $file = Join-Path $report "$Name.trx"
    dotnet test $project --configuration Debug --results-directory $report --logger "trx;LogFileName=$Name.trx"
    Assert-Exit $Name
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "No TRX result for $Name." }
    [xml]$trx = Get-Content -LiteralPath $file -Raw
    $counters = $trx.SelectSingleNode("//*[local-name()='ResultSummary']/*[local-name()='Counters']")
    if ($null -eq $counters -or [int]$counters.GetAttribute('executed') -lt 1 -or [int]$counters.GetAttribute('failed') -ne 0) { throw "No executed tests or failed tests in $Name." }
    Write-Host "$Name : $($counters.GetAttribute('passed')) passed; $($counters.GetAttribute('total')) total."
}
New-Item -ItemType Directory -Path $report -Force | Out-Null
Push-Location $repo
try {
    Invoke-Stage 'Preflight' {
        foreach ($command in @('git','cmake','ctest','dotnet','docker')) { Get-Command $command -ErrorAction Stop | Out-Null }
        foreach ($path in @('Test-ExchangeCrossLanguage.ps1','Test-ExchangeBackendClient.ps1','Test-ExchangeSettlement.ps1','Test-ExchangeDispatch.ps1','outcomes/Test-ExchangeOutcomes.ps1','outcomes/Test-ExchangeFinancialOutcomes.ps1','outcomes/Test-ExchangeMtls.ps1')) {
            if (-not (Test-Path -LiteralPath (Join-Path $transport $path) -PathType Leaf)) { throw "Missing test script: $path" }
        }
        foreach ($path in @('lifecycle/Test-ExchangeJournalLifecycle.ps1','operational/Test-ExchangeOperationalSchema.ps1','operational/Test-ExchangeOperationalPersistence.ps1','operational/Test-ExchangeOperationalFlow.ps1','operational/Test-ExchangeOperationalWorker.ps1','operational/Test-ExchangeOperationalHosting.ps1','operational/Test-ExchangeMultiEpochSchema.ps1','operational/Test-ExchangeMultiEpochIntegration.ps1','operational/Test-ExchangeAuthenticatedRotation.ps1','operational/Test-ExchangeApiComposition.ps1','operational/Test-ExchangeDatabaseProvisioning.ps1')) {
            if (-not (Test-Path -LiteralPath (Join-Path $outcomes $path) -PathType Leaf)) { throw "Missing test script: $path" }
        }
        docker exec quantdesk-postgres-1 pg_isready -U qd_app -d quantdesk_test
        Assert-Exit 'Test database readiness'
        foreach ($name in @('QuantDesk.UnitTests','QuantDesk.ArchitectureTests','QuantDesk.IntegrationTests')) {
            if (-not (Test-Path -LiteralPath (Join-Path $tests "$name/$name.csproj") -PathType Leaf)) { throw "Missing test project: $name" }
        }
        if (-not $env:VCPKG_ROOT) { $env:VCPKG_ROOT = 'C:\Program Files\Microsoft Visual Studio\18\Community\VC\vcpkg' }
        $prefix = "$HOME/QuantDeskBuild/grpc-probe-build/vcpkg_installed"
        foreach ($path in @("$env:VCPKG_ROOT/scripts/buildsystems/vcpkg.cmake","$prefix/x64-windows/share/grpc","$prefix/x64-windows/tools/protobuf/protoc.exe")) {
            if (-not (Test-Path -LiteralPath $path)) { throw "Missing existing dependency: $path. No automatic reinstall." }
        }
        $tcp = [Net.Sockets.TcpClient]::new()
        try { $tcp.Connect('127.0.0.1',5433) } catch { throw 'Local PostgreSQL is unavailable on port 5433. Start Docker Desktop and the database container.' } finally { $tcp.Dispose() }
    }
    Invoke-Stage 'Git metadata' {
        $head = @(Invoke-GitMetadata 'rev-parse HEAD')
        if ($head.Count -ne 1 -or $head[0] -notmatch '^(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})$') { throw 'Git returned an invalid HEAD commit hash.' }
        $script:commit = $head[0]
        $tracked = @(Invoke-GitMetadata 'status --porcelain --untracked-files=no')
        $script:trackedDirty = $tracked.Count -gt 0
        $untracked = @(Invoke-GitMetadata 'ls-files --others --exclude-standard')
        $script:untrackedCount = $untracked.Count
    }
    Write-Host "Commit: $commit; tracked changes: $trackedDirty; untracked files: $untrackedCount"
    if ($trackedDirty -or $untrackedCount -gt 0) { Write-Warning 'Working-tree regression only; uncommitted/untracked sources may affect results. Clean checkout verification remains required.' }
    $env:ExchangeOperational__Enabled = 'false'
    $env:ExchangeDevelopment__Enabled = 'false'
    Remove-Item Env:\QD_TEST_API_COMPOSITION,Env:\QD_TEST_PROVISIONING -ErrorAction SilentlyContinue
    # First check the fixture schema is absent and no active financial holds exist.
    # psql prompts independently; no password is passed on its command line.
    Invoke-Stage 'V2 schema rollback and fixture safety gate' { & "$operational/Test-ExchangeMultiEpochSchema.ps1" }
    Invoke-Stage 'V1 schema rollback' { & "$operational/Test-ExchangeOperationalSchema.ps1" }
    # Force a fresh, local test-only connection, even if a previous environment variable exists.
    $secret = Read-Host 'Password for qd_app in local quantdesk_test (managed suites)' -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    try {
        $builder['Host']='127.0.0.1'; $builder['Port']=5433; $builder['Database']='quantdesk_test'; $builder['Username']='qd_app'
        $builder['Password']=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
        $env:QD_TEST_CONNECTION_STRING=$builder.ConnectionString
    } finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
        $builder.Clear(); $secret.Dispose()
    }
    Remove-Item Env:\QD_TEST_MTLS_DIRECTORY -ErrorAction SilentlyContinue
    Invoke-Stage 'Native C++ regression' {
        cmake -S (Join-Path $repo 'engines') -B $build -A x64 -DBUILD_TESTING=ON
        Assert-Exit 'Native configure'
        cmake --build $build --config Debug
        Assert-Exit 'Native build'
        ctest --test-dir $build -C Debug --no-tests=error --output-on-failure
        Assert-Exit 'Native CTest'
    }
    Invoke-Stage 'Backend unit tests' { Invoke-ApiTests 'QuantDesk.UnitTests' }
    Invoke-Stage 'Backend architecture tests' { Invoke-ApiTests 'QuantDesk.ArchitectureTests' }
    Invoke-Stage 'Backend PostgreSQL integration tests' { Invoke-ApiTests 'QuantDesk.IntegrationTests' }
    Invoke-Stage 'V1 native transport and cross-language smoke' { & "$transport/Test-ExchangeCrossLanguage.ps1" -RepoRoot $repo }
    Invoke-Stage 'V1 reusable client smoke' { & "$transport/Test-ExchangeBackendClient.ps1" -RepoRoot $repo }
    Invoke-Stage 'V1 financial settlement smoke' { & "$transport/Test-ExchangeSettlement.ps1" -RepoRoot $repo }
    Invoke-Stage 'V1 durable submission and cancellation smoke' { & "$transport/Test-ExchangeDispatch.ps1" -RepoRoot $repo }
    Invoke-Stage 'V2 native transport and outcome smoke' { & "$outcomes/Test-ExchangeOutcomes.ps1" -RepoRoot $repo }
    Invoke-Stage 'V4 financial outcomes plaintext test mode' { & "$outcomes/Test-ExchangeFinancialOutcomes.ps1" -RepoRoot $repo }
    Invoke-Stage 'V2 mTLS security and V4 encrypted financial outcomes' { & "$outcomes/Test-ExchangeMtls.ps1" -RepoRoot $repo -Financial }
    Invoke-Stage 'Operational command persistence' { & "$operational/Test-ExchangeOperationalPersistence.ps1" }
    Invoke-Stage 'Operational financial flow' { & "$operational/Test-ExchangeOperationalFlow.ps1" -RepoRoot $repo }
    Invoke-Stage 'Operational recovery worker' { & "$operational/Test-ExchangeOperationalWorker.ps1" -RepoRoot $repo }
    Invoke-Stage 'Schema V1 hosted recovery compatibility' { & "$operational/Test-ExchangeOperationalHosting.ps1" -RepoRoot $repo }
    Invoke-Stage 'Native lifecycle and verified snapshot' { & "$lifecycle/Test-ExchangeJournalLifecycle.ps1" }
    Invoke-Stage 'V2 provisioning, API composition, mTLS rotation and financial lifecycle' { & "$operational/Test-ExchangeDatabaseProvisioning.ps1" -RepoRoot $repo }
    if ($steps.Count -ne 21 -or @($steps | Where-Object { $_.result -ne 'PASSED' }).Count -ne 0) { throw 'Incomplete final regression.' }
    $state = 'PASSED'
} finally {
    $env:QD_TEST_CONNECTION_STRING = $oldConnection
    $env:QD_TEST_MTLS_DIRECTORY = $oldTls
    $env:VCPKG_ROOT = $oldVcpkg
    foreach ($name in $flagNames) { [Environment]::SetEnvironmentVariable($name,$oldFlags[$name],'Process') }
    Pop-Location
    [pscustomobject]@{ result=$state; commit=$commit; trackedDirty=$trackedDirty; untrackedCount=$untrackedCount; utc=[DateTime]::UtcNow.ToString('o'); stages=$steps.ToArray() } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $report 'summary.json') -Encoding UTF8
    Write-Host "`nRegression summary: $report\summary.json"
    $steps | Format-Table -AutoSize | Out-Host
}
if ($state -eq 'PASSED') { Write-Host 'M06 FINAL REGRESSION PASSED (21/21 STAGES, TEST ENVIRONMENT ONLY)' -ForegroundColor Green }
