[CmdletBinding()]
param([ValidateSet('All','Api','Worker')][string]$Mode='All')
$ErrorActionPreference='Stop'
Set-Location (Resolve-Path (Join-Path $PSScriptRoot '../../../..')).Path
function Assert-Exit([string]$What) { if ($LASTEXITCODE -ne 0) { throw "$What failed; preserve evidence" } }
$worker='quantdesk-p9b8-worker'
$digest='sha256:e6ed1cf7e7bc508601ebb347d4e3fb3744ad5a3c9f6b5189466baabb8248f3b5'
$image='sha256:4156bae3ab9f4eac7fa200890b367dcbb1c43416b98aaa9aefcaf4bcd59fec89'
$pilot='C:\QuantDesk\p9b8'
$state=Join-Path $env:LOCALAPPDATA 'QuantDesk\dependency-cache'
if ((docker info --format '{{.CgroupDriver}} {{.CgroupVersion}}') -ne 'cgroupfs 2') { throw 'Start Docker Desktop Linux engine (cgroupfs v2) first' }
foreach ($name in @('quantdesk-postgres-1','quantdesk-keycloak-1')) {
    docker start $name | Out-Null; Assert-Exit "Start $name"
    if ($name -eq 'quantdesk-postgres-1') {
        $ready=$false
        for ($i=0;$i -lt 45;$i++) { docker exec $name pg_isready -U postgres -d quantdesk_m03_test 2>$null | Out-Null; if ($LASTEXITCODE -eq 0) {$ready=$true;break}; Start-Sleep 1 }
        if (-not $ready) { throw 'PostgreSQL unavailable' }
    }
}
if ($Mode -ne 'Worker') {
    $env:ASPNETCORE_ENVIRONMENT='Development'
    $env:ResearchExecution__EnableAdmissionAcceptance='true'
    $env:ResearchExecution__AssignmentAcceptance__Enabled='true'
    $env:ResearchExecution__AssignmentAcceptance__EnableObservedRuns='true'
    $env:ResearchExecution__AssignmentAcceptance__EnableRecovery='true'
    $env:ResearchExecution__AssignmentAcceptance__EnableEnvironmentCoordination='true'
    $env:ResearchExecution__AssignmentAcceptance__WorkerId='quantdesk-worker-01'
    $env:ResearchExecution__AssignmentAcceptance__ProjectId='9366b902-5cd0-469a-890f-5cd18bf30fe9'
    $env:ResearchExecution__AssignmentAcceptance__EnvironmentDigest=$digest
    $env:ResearchExecution__AssignmentAcceptance__RuntimeImageId=$image
    $env:ResearchExecution__ApprovedEnvironments__0__ProfileId='python-default'
    $env:ResearchExecution__ApprovedEnvironments__0__EnvironmentId='python-core'
    $env:ResearchExecution__ApprovedEnvironments__0__Version='0.1.0'
    $env:ResearchExecution__ApprovedEnvironments__0__Digest=$digest
    $env:ResearchExecution__ApprovedEnvironments__0__PythonVersion='3.12.16'
    $password=[string](docker exec quantdesk-postgres-1 printenv QD_APP_DB_PASSWORD)
    Assert-Exit 'Read existing DB credential'
    if ([string]::IsNullOrWhiteSpace($password)) { throw 'Existing database credential unavailable' }
    $cs=New-Object System.Data.Common.DbConnectionStringBuilder
    $cs['Host']='localhost';$cs['Port']='5433';$cs['Database']='quantdesk_m03_test';$cs['Username']='qd_app';$cs['Password']=[string]$password
    $env:ConnectionStrings__QuantDesk=$cs.ConnectionString
    Remove-Variable password,cs
    # Dedicated API terminal. Keep original launch profile and persisted user secrets.
    if ($Mode -eq 'All') {
        if (Get-NetTCPConnection -State Listen -LocalPort 5144,7257 -ErrorAction SilentlyContinue) { throw 'API already listening; use -Mode Worker with verified pilot API' }
        $script=Join-Path $PSScriptRoot 'Start-I7FPilot.ps1'
        Start-Process powershell.exe -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-NoExit','-File',('"'+$script+'"'),'-Mode','Api') | Out-Null
    } else {
        if (Get-NetTCPConnection -State Listen -LocalPort 5144,7257 -ErrorAction SilentlyContinue) { throw 'API port already listening; do not start duplicate' }
        dotnet run --project .\apps\api\src\QuantDesk.Api --no-build --launch-profile https
        Assert-Exit 'API'; return
    }
}
$healthy=$false
for ($i=0;$i -lt 90;$i++) { try { $r=Invoke-RestMethod 'https://localhost:7257/health' -TimeoutSec 2; if ($r.status -eq 'healthy' -and $r.application -eq 'QuantDesk.Api') {$healthy=$true;break} } catch {}; Start-Sleep 1 }
if (-not $healthy) {throw 'API not healthy; inspect API terminal (no TLS bypass)'}
$info=@(docker inspect $worker | ConvertFrom-Json)[0]; Assert-Exit 'Worker inspection'
if (-not $info -or $info.State.Status -notin @('running','exited','created')) {throw 'Unexpected worker status'}
$owners=@(docker ps --filter volume=quantdesk-p9b8-worker-state --format '{{.Names}}'); Assert-Exit 'Journal owners'
if (@($owners | Where-Object {$_ -ne $worker}).Count -ne 0) {throw 'Another journal owner exists'}
$journal=@($info.Mounts | Where-Object {$_.Destination -eq '/state' -and $_.Name -eq 'quantdesk-p9b8-worker-state' -and $_.RW})
$bridge=@($info.Mounts | Where-Object {$_.Destination -eq '/bridge.py' -and $_.Source -like '*/https_bridge.py' -and -not $_.RW})
if ($journal.Count -ne 1 -or $bridge.Count -ne 1) {throw 'Unexpected journal or fault bridge; preserve worker'}
$cfg=Get-Content -Raw -LiteralPath (Join-Path $pilot 'worker.json') | ConvertFrom-Json
if ($cfg.settings.workerId -ne 'quantdesk-worker-01' -or $cfg.settings.environmentCoordinationDigest -ne $digest -or $cfg.settings.budget.slots -ne 1) {throw 'Original pilot configuration changed'}
if (-not (Test-Path (Join-Path $state ($digest.Substring(7)+'\lock.json')))) {throw 'Approved lock missing'}
if ($info.State.Running) { Write-Host 'Worker already running; inspect fresh logs before submitting'; return }
# Never remove or reset existing cgroups. Recreate only empty parent hierarchy.
$bootstrap='set -eu; root=/sys/fs/cgroup; for c in cpu memory pids; do grep -qw $c $root/cgroup.subtree_control; done; mkdir -p $root/quantdesk; grep -qx populated.0 $root/quantdesk/cgroup.events; echo +cpu +memory +pids > $root/quantdesk/cgroup.subtree_control; mkdir -p $root/quantdesk/m05; grep -qx populated.0 $root/quantdesk/m05/cgroup.events; echo +cpu +memory +pids > $root/quantdesk/m05/cgroup.subtree_control; echo M05_NATIVE_CGROUP_ROOT_READY'
docker run --rm --pull=never --network none --user 0:0 --pid=host --cgroupns=host --cap-drop ALL --cap-add DAC_OVERRIDE --security-opt no-new-privileges=true --read-only --mount 'type=bind,source=/sys/fs/cgroup,target=/sys/fs/cgroup' --entrypoint /bin/sh $info.Image -c $bootstrap
Assert-Exit 'Native cgroup provisioning'
# Do not start a worker with unreleased work here; use I6 authorized recovery instead.
$idle='SELECT json_build_object(''active'',(SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL),''pending'',(SELECT count(*) FROM research_executions WHERE state NOT IN (''SUCCEEDED'',''FAILED'',''CANCELLED'',''TIMED_OUT'')));' | docker compose -f infra/compose/compose.yaml exec -T postgres psql -X -qAt -v ON_ERROR_STOP=1 -U postgres -d quantdesk_m03_test
Assert-Exit 'DB audit'; $a=$idle | ConvertFrom-Json
if ($a.active -ne 0 -or $a.pending -ne 0) {throw 'Unsettled work: use I6 recovery, not routine startup'}
$started=(Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
docker start $worker; Assert-Exit 'Worker start'
for ($i=0;$i -lt 90;$i++) {
    $previousPreference = $ErrorActionPreference

    try {
        $ErrorActionPreference = 'Continue'

        $lines = docker logs --since $started $worker 2>&1 |
            ForEach-Object { [string]$_ }

        $logsExitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }

    if ($logsExitCode -ne 0) {
        throw 'Worker logs unavailable'
    }
    if (($lines -join "`n") -match 'worker state=Ready capacity=1' -and (docker inspect $worker --format '{{.State.Running}}') -eq 'true') {Write-Host 'M05_I7F_PILOT_READY';return}
    if ((docker inspect $worker --format '{{.State.Running}}') -ne 'true') {throw 'Worker exited; inspect logs and retain journal'}
    Start-Sleep 1
}
throw 'Worker readiness not established'
