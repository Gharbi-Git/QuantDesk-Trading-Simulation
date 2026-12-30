[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$ControlDirectory)
$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../../../..')).Path
Set-Location $RepoRoot
$PilotRoot = 'C:\QuantDesk\p9b8'
$Worker = 'quantdesk-p9b8-worker'
$Normal = 'quantdesk-p9b8-worker-i5-normal'
$EnvironmentPath = Join-Path $env:LOCALAPPDATA 'QuantDesk\dependency-cache\e6ed1cf7e7bc508601ebb347d4e3fb3744ad5a3c9f6b5189466baabb8248f3b5'
$OriginalBridge = (Resolve-Path 'services/strategy-runner/tools/worker/https_bridge.py').Path
$FaultBridge = (Resolve-Path (Join-Path $PSScriptRoot 'i6_delivery_bridge.py')).Path
if (-not [IO.Path]::IsPathRooted($ControlDirectory)) { throw 'Control directory must be absolute and outside the repository' }
$ControlDirectory = [IO.Path]::GetFullPath($ControlDirectory)
if ($ControlDirectory.StartsWith($RepoRoot,[StringComparison]::OrdinalIgnoreCase)) { throw 'Control directory must be outside repository' }
if (Test-Path $ControlDirectory) { throw 'Control directory must be new; preserve old fault evidence' }
foreach ($file in @("$PilotRoot\worker.json","$PilotRoot\coordinator.json","$PilotRoot\api-dev-ca.pem","$EnvironmentPath\lock.json","$EnvironmentPath\receipt.json")) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing existing configuration: $file" }
}
$cfg = Get-Content -LiteralPath "$PilotRoot\worker.json" -Raw | ConvertFrom-Json
if ($cfg.settings.workerId -ne 'quantdesk-worker-01' -or $cfg.settings.budget.slots -ne 1 -or -not $cfg.settings.observedRunAcceptance) { throw 'Not the established exclusive pilot configuration' }
if ($cfg.bridgeExecutable -ne '/usr/bin/python3' -or $cfg.bridgeArguments.Count -ne 2 -or $cfg.bridgeArguments[0] -ne '/bridge.py' -or $cfg.bridgeArguments[1] -ne '/pilot/coordinator.json') { throw 'Bridge configuration differs from the validated deployment; do not improvise mounts' }
$idle = @'
BEGIN READ ONLY;
SELECT CASE WHEN (SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL)=0 AND (SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT'))=0 THEN 'IDLE' ELSE 'BUSY' END;
COMMIT;
'@ | docker compose -f infra/compose/compose.yaml exec -T postgres psql -X -qAt -v ON_ERROR_STOP=1 -U postgres -d quantdesk_m03_test
if ($LASTEXITCODE -ne 0 -or ($idle -join '').Trim() -ne 'IDLE') { throw 'Pilot is not idle; retain worker and journal' }
py -3 (Join-Path $PSScriptRoot 'i5_host_audit.py') --container $Worker
if ($LASTEXITCODE -ne 0) { throw 'Host audit failed; do not switch worker' }
$state = docker container inspect $Worker --format '{{.State.Status}}'
if ($LASTEXITCODE -ne 0 -or $state -ne 'running') { throw 'Expected existing running worker' }
$Image = (docker container inspect $Worker --format '{{.Image}}').Trim()
if ($LASTEXITCODE -ne 0 -or $Image -notmatch '^sha256:[0-9a-f]{64}$') { throw 'Cannot verify worker image' }
$names = @(docker ps -a --format '{{.Names}}')
if ($LASTEXITCODE -ne 0 -or $Normal -in $names) { throw 'Previous I5 worker backup exists; inspect before continuing' }
docker volume inspect quantdesk-p9b8-worker-state --format '{{.Name}}'
if ($LASTEXITCODE -ne 0) { throw 'Existing state volume unavailable' }
New-Item -ItemType Directory -Path $ControlDirectory | Out-Null
# Stop the one idle owner before switching. Do not start another owner concurrently.
docker stop --time 200 $Worker
if ($LASTEXITCODE -ne 0) { throw 'Worker stop failed; preserve state' }
docker rename $Worker $Normal
if ($LASTEXITCODE -ne 0) { throw 'Could not preserve normal worker' }
docker run -d --pull=never --name $Worker --restart=no --stop-timeout 200 --user 0:0 --pid=host --cgroupns=host --cap-drop ALL --cap-add SYS_PTRACE --cap-add DAC_OVERRIDE --security-opt no-new-privileges=true `
    --mount 'type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock' `
    --mount 'type=bind,source=/sys/fs/cgroup,target=/sys/fs/cgroup' `
    --mount 'type=volume,source=quantdesk-p9b8-worker-state,target=/state' `
    --mount "type=bind,source=$PilotRoot,target=/pilot,readonly" `
    --mount "type=bind,source=$EnvironmentPath,target=/environment,readonly" `
    --mount "type=bind,source=$FaultBridge,target=/bridge.py,readonly" `
    --mount "type=bind,source=$OriginalBridge,target=/i5-real-bridge.py,readonly" `
    --mount "type=bind,source=$ControlDirectory,target=/i5-control" `
    --entrypoint /opt/quantdesk/bin/quantdesk-strategy-runner $Image --config /pilot/worker.json
if ($LASTEXITCODE -ne 0) { throw 'Fault worker launch failed; normal container preserved. Inspect, do not delete state.' }
Write-Host 'Fault worker launched (unarmed); wait for its Ready log before running I6 delivery driver.'
