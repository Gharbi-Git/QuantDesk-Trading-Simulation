# E7 native acceptance (E75C includes the E6 regression). Run from the trusted development repository only.
# Build the test and administrative acceptance images before using this script.
# No global pruning, force removal, or automatic commit is performed.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('E75A','E75B','E75C')]
    [string]$Checkpoint
)
$ErrorActionPreference = 'Stop'
$DockerHost = 'npipe:////./pipe/dockerDesktopLinuxEngine'
$TestImage = 'quantdesk-strategy-runner:m05-test'
$AcceptanceImage = 'quantdesk-strategy-runner:m05-acceptance'
$EngineId = (docker --host $DockerHost info --format '{{.ID}}').Trim()
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($EngineId)) { throw 'Docker engine unavailable' }
$ProvisionerImageId = (docker --host $DockerHost image inspect quantdesk-source-provisioner:0.1.0 --format '{{.Id}}').Trim()
if ($LASTEXITCODE -ne 0 -or $ProvisionerImageId -cnotmatch '^sha256:[0-9a-f]{64}$') { throw 'Invalid provisioner image' }
$RuntimeDocument = docker --host $DockerHost image inspect quantdesk-python-core:0.1.0
if ($LASTEXITCODE -ne 0) { throw 'Runtime image unavailable' }
$Runtime = ($RuntimeDocument | ConvertFrom-Json)[0]
$RuntimeImageId = $Runtime.Id
$BaseReference = $Runtime.Config.Labels.'io.quantdesk.base.reference'
$PythonVersion = (($Runtime.Config.Env | Where-Object { $_ -like 'PYTHON_VERSION=*' }) -split '=', 2)[1]
if ($RuntimeImageId -cnotmatch '^sha256:[0-9a-f]{64}$' -or [string]::IsNullOrWhiteSpace($BaseReference) -or [string]::IsNullOrWhiteSpace($PythonVersion)) { throw 'Invalid runtime identity' }
$Artifacts = @(docker --host $DockerHost run --rm --pull=never --network none $AcceptanceImage cargo test --locked --offline --lib --no-run --message-format=json)
if ($LASTEXITCODE -ne 0) { throw 'Cannot discover test executable' }
$Candidates = @($Artifacts | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object { $_.reason -eq 'compiler-artifact' -and $_.target.name -eq 'quantdesk_strategy_runner' -and $_.profile.test -eq $true -and -not [string]::IsNullOrWhiteSpace($_.executable) })
if ($Candidates.Count -ne 1) { throw 'Expected exactly one test executable' }
$TestBinary = $Candidates[0].executable
$Prefix = 'runtime::docker_transport::termination_acceptance::'
$Remaining = $Prefix + 'e6_remaining::'
$OutputTests = $Remaining + 'e7_output_acceptance::'
$Cases = @(
    @{ Group='E63C1'; Test=$Prefix + 'terminates_real_isolated_python_workloads'; Marker='M05_E63C1_NATIVE_TERMINATION_ACCEPTANCE_OK' },
    @{ Group='E63C2'; Test=$Remaining + 'termination_failures_require_reconciliation'; Marker='M05_E63C2_FAILURE_ACCEPTANCE_OK' },
    @{ Group='E64D'; Test=$Remaining + 'recovers_abandoned_preparation_and_parent'; Marker='M05_E64_NATIVE_RECOVERY_OK' },
    @{ Group='E64D'; Test=$Remaining + 'recovers_after_real_worker_exit'; Marker='M05_E64_REAL_WORKER_EXIT_RECOVERY_OK' },
    @{ Group='E65A'; Test=$Remaining + 'enforces_cpu_and_memory_limits'; Marker='M05_E65A_CPU_MEMORY_OK' },
    @{ Group='E65B'; Test=$Remaining + 'enforces_tasks_and_declared_writable_mounts'; Marker='M05_E65B_DECLARED_MOUNTS_OK' },
    @{ Group='E65B'; Test=$Remaining + 'audits_aggregate_writable_storage_policy'; Marker='M05_E65B_AGGREGATE_STORAGE_OK' },
    @{ Group='E65C'; Test=$Remaining + 'concurrent_sandboxes_remain_isolated'; Marker='M05_E65C_CONCURRENT_ISOLATION_OK' },
    @{ Group='E65D'; Test='runtime::docker_transport::source_input_acceptance::completes_immutable_source_to_native_execution'; Marker='M05_E54_SOURCE_TO_EXECUTION_ACCEPTANCE_OK' },
    @{ Group='E65D'; Test='runtime::cgroup_observer::native::provisioning_tests::terminates_owned_native_process_tree'; Marker='M05_E63A_NATIVE_TREE_TERMINATION_OK' },
    @{ Group='E75A'; Test=$OutputTests + 'captures_functional_output'; Marker='M05_E75A_FUNCTIONAL_OUTPUT_OK' },
    @{ Group='E75A'; Test=$OutputTests + 'observes_pinned_python_launch_and_initial_exit'; Marker='M05_P9B_PINNED_PROCESS_OBSERVATION_OK' },
    @{ Group='E75B'; Test=$OutputTests + 'enforces_combined_output_budget'; Marker='M05_E75B_OUTPUT_BUDGET_OK' },
    @{ Group='E75B'; Test=$OutputTests + 'preserves_output_on_stops_and_collection_failure'; Marker='M05_E75B_STOP_OUTPUT_OK' },
    @{ Group='E75B'; Test=$OutputTests + 'concurrent_output_is_attempt_scoped'; Marker='M05_E75B_CONCURRENT_OUTPUT_OK' }
)
if ($Checkpoint -eq 'E75C') {
    docker --host $DockerHost run --rm --pull=never --network none $TestImage cargo test --locked --offline
    if ($LASTEXITCODE -ne 0) { throw 'Linux regression failed' }
    docker --host $DockerHost run --rm --pull=never --network none $TestImage cargo clippy --all-targets --locked --offline -- -D warnings
    if ($LASTEXITCODE -ne 0) { throw 'Linux Clippy failed' }
    $Selected = $Cases
} else {
    $Selected = @($Cases | Where-Object { $_.Group -eq $Checkpoint -or ($Checkpoint -eq 'E75A' -and $_.Test -eq 'runtime::docker_transport::source_input_acceptance::completes_immutable_source_to_native_execution') })
}
foreach ($Case in $Selected) {
    $RunId = [guid]::NewGuid().ToString('N')
    $Digest = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    Write-Host "CHECKPOINT=$($Case.Group) RUN_ID=$RunId TEST=$($Case.Test)"
    $Results = @(docker --host $DockerHost run --rm --pull=never --network none --user 0:0 --pid=host --cgroupns=host --cap-drop ALL --cap-add SYS_PTRACE --cap-add DAC_OVERRIDE --security-opt no-new-privileges=true `
        --mount 'type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock' `
        --mount 'type=bind,source=/sys/fs/cgroup,target=/sys/fs/cgroup' `
        --env "QUANTDESK_E54_RUN_ID=$RunId" --env "QUANTDESK_E54_ENGINE_ID=$EngineId" `
        --env "QUANTDESK_E54_PROVISIONER_IMAGE_ID=$ProvisionerImageId" --env "QUANTDESK_E54_RUNTIME_IMAGE_ID=$RuntimeImageId" `
        --env "QUANTDESK_E54_BASE_REFERENCE=$BaseReference" --env "QUANTDESK_E54_PYTHON_VERSION=$PythonVersion" `
        --env "QUANTDESK_TEST_PARENT_DIGEST=$Digest" --env 'QUANTDESK_TEST_OWNER_UID=0' `
        --entrypoint $TestBinary $AcceptanceImage --ignored --exact $Case.Test --nocapture)
    $ExitCode = $LASTEXITCODE
    $Results | Write-Host
    if ($ExitCode -ne 0 -or (($Results -join "`n") -notmatch 'test result: ok\. 1 passed; 0 failed') -or -not $Results.Contains($Case.Marker)) {
        throw "Acceptance failed. Preserve RUN_ID=$RunId PARENT_DIGEST=$Digest TEST=$($Case.Test) and all reported resource identities."
    }
}
Write-Host "M05_${Checkpoint}_ALL_CHECKS_PASSED"

if ($Checkpoint -eq 'E75C') { Write-Host 'M05_PHASE_E7_COMPLETE' }
