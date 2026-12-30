# Phase D administrative acceptance. Use the dedicated trusted development engine.
# Real numerical acceptance requires an independently approved offline wheelhouse.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('D7A','D7B','D7C','D7D')]
    [string]$Checkpoint,
    [string]$StateDir = (Join-Path $env:LOCALAPPDATA 'QuantDesk\dependency-cache'),
    [string]$Wheelhouse,
    [string]$Catalog,
    [string]$Request,
    [switch]$WorkerAcceptance,
    [switch]$CleanHostServiceAcceptance,
    [switch]$W8Acceptance,
    [switch]$WorkerBenchmark
)
$ErrorActionPreference = 'Stop'
$DockerHost = 'npipe:////./pipe/dockerDesktopLinuxEngine'
$Runner = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Admin = Join-Path $Runner 'tools\dependencies\cache_admin.py'
$Python = Get-Command py.exe -ErrorAction SilentlyContinue
$PythonPrefix = @('-3')
if (-not $Python) {
    $Python = Get-Command python.exe -ErrorAction Stop
    $PythonPrefix = @()
}
& $Python.Source @PythonPrefix --version
if ($LASTEXITCODE -ne 0) { throw 'A trusted host Python 3.10+ installation is required' }
if (($Wheelhouse -or $Catalog -or $Request) -and -not ($Wheelhouse -and $Catalog -and $Request)) {
    throw 'Provide Wheelhouse, Catalog and Request together for real numerical acceptance'
}
$HasNumerical = [bool]($Wheelhouse -and $Catalog -and $Request)
$Fixture = Join-Path ([System.IO.Path]::GetTempPath()) ('quantdesk-d-fixture-' + [guid]::NewGuid().ToString('N'))
& $Python.Source @PythonPrefix (Join-Path $Runner 'tools\dependencies\make_fixture.py') $Fixture
if ($LASTEXITCODE -ne 0) { throw 'Fixture generation failed' }
Write-Host "D_FIXTURE=$Fixture STATE=$StateDir"

function Invoke-Admin {
    param([string[]]$Arguments, [switch]$ExpectFailure)
    $Output = @(& $Python.Source @PythonPrefix $Admin --docker-host $DockerHost --state-dir $StateDir @Arguments)
    $Exit = $LASTEXITCODE
    if ($ExpectFailure) {
        if ($Exit -eq 0) { throw 'Expected the administrative operation to be rejected' }
        return
    }
    if ($Exit -ne 0) { throw "Dependency operation failed; preserve fixture and cache identities: $Fixture" }
    return (($Output -join "`n") | ConvertFrom-Json)
}
function Prepare-Fixture {
    param([string]$RequestFile, [string]$LockFile, [string]$CatalogFile = (Join-Path $Fixture 'catalog.json'), [string]$Wheels = (Join-Path $Fixture 'wheels'))
    $Arguments = @('prepare','--wheelhouse',$Wheels,'--catalog',$CatalogFile,'--request',$RequestFile)
    if ($LockFile) { $Arguments += @('--lock',$LockFile) }
    return (Invoke-Admin -Arguments $Arguments)
}
$FixtureRequest = Join-Path $Fixture 'request.json'
$Prepared = Prepare-Fixture -RequestFile $FixtureRequest
if ($Prepared.status -notin @('PREPARED','HIT')) { throw 'Expected a verified environment' }
$Reused = Prepare-Fixture -RequestFile $FixtureRequest -LockFile $Prepared.lockPath
if ($Reused.status -ne 'HIT' -or $Reused.digest -ne $Prepared.digest -or $Reused.volume -ne $Prepared.volume) { throw 'Immutable cache reuse failed' }
Write-Host 'M05_D_CACHE_REUSE_OK'

if ($Checkpoint -in @('D7B','D7D')) {
    $Alternate = Prepare-Fixture -RequestFile (Join-Path $Fixture 'alternate.json')
    $Reordered = Prepare-Fixture -RequestFile (Join-Path $Fixture 'reordered.json')
    if ($Alternate.digest -eq $Prepared.digest -or $Reordered.digest -ne $Alternate.digest -or $Reordered.status -ne 'HIT') {
        throw 'Canonical lock identity or distinct version identity failed'
    }
    Write-Host 'M05_D_LOCK_IDENTITY_OK'
    # A never-started acceptance-only consumer proves daemon volume usage pins.
    # Do not force-remove anything and do not evict a volume with consumers.
    $PinName = 'quantdesk-d-acceptance-pin-' + [guid]::NewGuid().ToString('N')
    $RuntimeImage = (docker --host $DockerHost image inspect quantdesk-python-core:0.1.0 --format '{{.Id}}').Trim()
    if ($LASTEXITCODE -ne 0 -or $RuntimeImage -cnotmatch '^sha256:[0-9a-f]{64}$') { throw 'Runtime unavailable' }
    $Pin = (docker --host $DockerHost create --pull=never --name $PinName --network none --read-only --cap-drop ALL --security-opt no-new-privileges=true --label 'io.quantdesk.purpose=m05-dependency-acceptance-pin' --mount "type=volume,source=$($Prepared.volume),target=/environment,readonly,volume-nocopy" --entrypoint /usr/local/bin/python3 $RuntimeImage --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $Pin -cnotmatch '^[0-9a-f]{64}$') { throw "Uncertain pin creation; preserve $PinName" }
    try {
        Invoke-Admin -Arguments @('evict','--digest',$Prepared.digest,'--admissions-suspended') -ExpectFailure
        $PinDocument = (docker --host $DockerHost container inspect $Pin | ConvertFrom-Json)[0]
        if ($LASTEXITCODE -ne 0 -or $PinDocument.Id -ne $Pin -or $PinDocument.Name -ne "/$PinName" -or $PinDocument.State.Status -ne 'created' -or $PinDocument.Config.Labels.'io.quantdesk.purpose' -ne 'm05-dependency-acceptance-pin') { throw 'Pin identity changed' }
        Write-Host 'M05_D_ACTIVE_EVICTION_DENIED'
    } finally {
        $PinDocument = (docker --host $DockerHost container inspect $Pin | ConvertFrom-Json)[0]
        if ($LASTEXITCODE -ne 0 -or $PinDocument.Id -ne $Pin -or $PinDocument.Name -ne "/$PinName" -or $PinDocument.State.Status -ne 'created' -or $PinDocument.Config.Labels.'io.quantdesk.purpose' -ne 'm05-dependency-acceptance-pin') { throw "Preserve uncertain pin $Pin" }
        $Removed = (docker --host $DockerHost container rm $Pin).Trim()
        if ($LASTEXITCODE -ne 0 -or $Removed -ne $Pin) { throw "Pin removal unverified: $Pin" }
    }
    $Evicted = Invoke-Admin -Arguments @('evict','--digest',$Prepared.digest,'--admissions-suspended')
    if ($Evicted.status -ne 'EVICTED') { throw 'Expected verified eviction' }
    $Rebuilt = Prepare-Fixture -RequestFile $FixtureRequest -LockFile $Prepared.lockPath
    if ($Rebuilt.status -ne 'PREPARED' -or $Rebuilt.digest -ne $Prepared.digest) { throw 'Cache reconstruction changed logical identity' }
    $Prepared = $Rebuilt
    Write-Host 'M05_D_CACHE_RECONSTRUCTION_OK'
    # Explicitly dispose the alternate fixture environment, not the main cache.
    $AltEvicted = Invoke-Admin -Arguments @('evict','--digest',$Alternate.digest,'--admissions-suspended')
    if ($AltEvicted.status -ne 'EVICTED') { throw 'Alternate fixture cleanup failed' }
}
if ($Checkpoint -in @('D7C','D7D')) {
    Invoke-Admin -Arguments @('prepare','--wheelhouse',(Join-Path $Fixture 'wheels'),'--catalog',(Join-Path $Fixture 'catalog.json'),'--request',(Join-Path $Fixture 'denied.json')) -ExpectFailure
    $Tampered = Join-Path $Fixture 'tampered'
    New-Item -ItemType Directory -Path $Tampered | Out-Null
    Copy-Item (Join-Path $Fixture 'wheels\*.whl') $Tampered
    $Target = Get-ChildItem $Tampered -Filter '*.whl' | Select-Object -First 1
    $Stream = [System.IO.File]::Open($Target.FullName, [System.IO.FileMode]::Append)
    try { $Stream.WriteByte(0) } finally { $Stream.Dispose() }
    Invoke-Admin -Arguments @('prepare','--wheelhouse',$Tampered,'--catalog',(Join-Path $Fixture 'catalog.json'),'--request',$FixtureRequest) -ExpectFailure
    Write-Host 'M05_D_UNAPPROVED_AND_TAMPERED_WHEELS_DENIED'
}

$AcceptanceImage = 'quantdesk-strategy-runner:m05-acceptance'
$EngineId = (docker --host $DockerHost info --format '{{.ID}}').Trim()
$Provisioner = (docker --host $DockerHost image inspect quantdesk-source-provisioner:0.1.0 --format '{{.Id}}').Trim()
$RuntimeDocument = docker --host $DockerHost image inspect quantdesk-python-core:0.1.0
if ($LASTEXITCODE -ne 0) { throw 'Runtime image unavailable' }
$Runtime = ($RuntimeDocument | ConvertFrom-Json)[0]
$RuntimeImageId = $Runtime.Id
$BaseReference = $Runtime.Config.Labels.'io.quantdesk.base.reference'
$PythonVersion = (($Runtime.Config.Env | Where-Object { $_ -like 'PYTHON_VERSION=*' }) -split '=', 2)[1]
if ([string]::IsNullOrWhiteSpace($EngineId) -or $Provisioner -cnotmatch '^sha256:[0-9a-f]{64}$' -or $RuntimeImageId -cnotmatch '^sha256:[0-9a-f]{64}$' -or [string]::IsNullOrWhiteSpace($BaseReference) -or [string]::IsNullOrWhiteSpace($PythonVersion)) { throw 'Invalid trusted runtime identities' }
$Artifacts = @(docker --host $DockerHost run --rm --pull=never --network none $AcceptanceImage cargo test --locked --offline --lib --no-run --message-format=json)
if ($LASTEXITCODE -ne 0) { throw 'Cannot discover test executable' }
$Candidates = @($Artifacts | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object { $_.reason -eq 'compiler-artifact' -and $_.target.name -eq 'quantdesk_strategy_runner' -and $_.profile.test -eq $true -and -not [string]::IsNullOrWhiteSpace($_.executable) })
if ($Candidates.Count -ne 1) { throw 'Expected exactly one test executable' }
$Binary = $Candidates[0].executable
$Prefix = 'runtime::docker_transport::termination_acceptance::e6_remaining::d_dependency_acceptance::'
function Invoke-Native {
    param($Environment, [string]$Test, [string]$Marker)
    $RunId = [guid]::NewGuid().ToString('N')
    $LockPath = (Resolve-Path $Environment.lockPath).Path
    $ReceiptPath = (Resolve-Path $Environment.receiptPath).Path
    Write-Host "CHECKPOINT=$Checkpoint RUN_ID=$RunId ENVIRONMENT=$($Environment.digest) TEST=$Test"
    $Results = @(docker --host $DockerHost run --rm --pull=never --network none --user 0:0 --pid=host --cgroupns=host --cap-drop ALL --cap-add SYS_PTRACE --cap-add DAC_OVERRIDE --security-opt no-new-privileges=true `
        --mount 'type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock' `
        --mount 'type=bind,source=/sys/fs/cgroup,target=/sys/fs/cgroup' `
        --mount "type=bind,source=$LockPath,target=/qd-d-lock.json,readonly" `
        --mount "type=bind,source=$ReceiptPath,target=/qd-d-receipt.json,readonly" `
        --env "QUANTDESK_E54_RUN_ID=$RunId" --env "QUANTDESK_E54_ENGINE_ID=$EngineId" `
        --env "QUANTDESK_E54_PROVISIONER_IMAGE_ID=$Provisioner" --env "QUANTDESK_E54_RUNTIME_IMAGE_ID=$RuntimeImageId" `
        --env "QUANTDESK_E54_BASE_REFERENCE=$BaseReference" --env "QUANTDESK_E54_PYTHON_VERSION=$PythonVersion" `
        --entrypoint $Binary $AcceptanceImage --ignored --exact ($Prefix + $Test) --nocapture)
    $Exit = $LASTEXITCODE
    $Results | Write-Host
    if ($Exit -ne 0 -or (($Results -join "`n") -notmatch 'test result: ok\. 1 passed; 0 failed') -or -not $Results.Contains($Marker)) {
        throw "Native dependency acceptance failed; preserve RUN_ID=$RunId ENVIRONMENT=$($Environment.digest)"
    }
}
Invoke-Native -Environment $Prepared -Test 'executes_shared_fixture_environment' -Marker 'M05_D7_FIXTURE_EXECUTION_OK'
if ($WorkerAcceptance) {
    Invoke-Native -Environment $Prepared -Test 'worker_acceptance::runs_native_worker_attempts_and_recovery' -Marker 'M05_W_NATIVE_ADAPTER_OK'
}
if ($W8Acceptance) {
    Invoke-Native -Environment $Prepared -Test 'worker_acceptance::runs_lazy_environment_receipt_acceptance' -Marker 'M05_W8_LAZY_RECEIPT_OK'
}
if ($WorkerBenchmark) {
    Invoke-Native -Environment $Prepared -Test 'worker_acceptance::benchmarks_worker_native_fixture' -Marker 'M05_W8_NATIVE_BENCHMARK_OK'
}
if ($CleanHostServiceAcceptance) {
    Invoke-Native -Environment $Prepared -Test 'worker_acceptance::runs_permanent_service_on_clean_host' -Marker 'M05_W_PERMANENT_SERVICE_OK'
    Invoke-Native -Environment $Prepared -Test 'worker_acceptance::restarts_actual_worker_after_live_process_loss' -Marker 'M05_W_ACTUAL_DAEMON_RESTART_OK'
}
if ($Checkpoint -in @('D7C','D7D')) {
    Invoke-Native -Environment $Prepared -Test 'denies_mismatched_dependency_manifest_before_release' -Marker 'M05_D7_MANIFEST_REJECTION_OK'
}
if ($HasNumerical) {
    $Numerical = Invoke-Admin -Arguments @('prepare','--wheelhouse',(Resolve-Path $Wheelhouse).Path,'--catalog',(Resolve-Path $Catalog).Path,'--request',(Resolve-Path $Request).Path)
    Invoke-Native -Environment $Numerical -Test 'executes_real_numerical_environment' -Marker 'M05_D7_REAL_NUMERICAL_OK'
    if ($WorkerAcceptance) {
        Invoke-Native -Environment $Numerical -Test 'worker_acceptance::runs_native_worker_numerical_attempt' -Marker 'M05_W_NATIVE_NUMERICAL_OK'
    }
}
if ($Checkpoint -eq 'D7D') {
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'e7_native_acceptance.ps1') -Checkpoint E75C
    if ($LASTEXITCODE -ne 0) { throw 'Previous E6/E7 regression failed' }
    Write-Host 'M05_D7D_FIXTURE_AND_REGRESSION_OK'
    if ($HasNumerical) { Write-Host 'M05_D7D_NUMERICAL_ACCEPTANCE_OK' }
    else { Write-Host 'M05_D7D_REAL_NUMERICAL_PENDING' }
}
Write-Host "M05_${Checkpoint}_SELECTED_CHECKS_PASSED"
