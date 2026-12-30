[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-Location (Resolve-Path (Join-Path $PSScriptRoot '../../../..')).Path
$Worker = 'quantdesk-p9b8-worker'
$Normal = 'quantdesk-p9b8-worker-i5-normal'
$state = docker container inspect $Normal --format '{{.State.Status}}'
if ($LASTEXITCODE -ne 0 -or $state -ne 'exited') { throw 'Expected preserved stopped normal worker' }
$active = @'
BEGIN READ ONLY;
SELECT CASE WHEN (SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL)=0 AND (SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT'))=0 THEN 'IDLE' ELSE 'BUSY' END;
COMMIT;
'@ | docker compose -f infra/compose/compose.yaml exec -T postgres psql -X -qAt -v ON_ERROR_STOP=1 -U postgres -d quantdesk_m03_test
if ($LASTEXITCODE -ne 0 -or ($active -join '').Trim() -ne 'IDLE') { throw 'Unresolved authority: preserve fault worker and journal; use authorized I6 recovery' }
py -3 (Join-Path $PSScriptRoot 'i5_host_audit.py') --container $Worker
if ($LASTEXITCODE -ne 0) { throw 'Host audit not green; preserve current deployment' }
docker stop --time 200 $Worker
if ($LASTEXITCODE -ne 0) { throw 'Fault worker stop failed' }
$archive = $Worker + '-i5-fault-' + (Get-Date -Format 'yyyyMMddHHmmss')
docker rename $Worker $archive
if ($LASTEXITCODE -ne 0) { throw 'Could not preserve fault container' }
docker rename $Normal $Worker
if ($LASTEXITCODE -ne 0) { throw 'Could not restore original name' }
docker start $Worker
if ($LASTEXITCODE -ne 0) { throw 'Normal worker did not start' }
Write-Host 'Normal worker restored. Verify Ready state; fault evidence remains on disk.'
