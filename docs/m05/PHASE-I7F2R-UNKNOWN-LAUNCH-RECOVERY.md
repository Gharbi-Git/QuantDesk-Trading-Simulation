# I7F.2R — R4 unknown-launch recovery (precedes R2/R3)

R1 Linux and Windows regression is reported green by the pilot operator. This overlay intentionally addresses R4 first, so the existing quarantined attempt can be settled before reproducing the renewal failure. It does not fix renewal latency or implement new durable gate intent (R2/R3), and it does not rebuild or deploy the R1 worker image.

## Result contract decision

After an authenticated, unexpired recovery grant and validated RECOVERY_INVENTORY_ABSENT evidence, preserve the existing authoritative stop reason and publish a terminal failure/cancellation/timeout. If a start observation was acknowledged, `process.launched` stays `true`; without any RUN_ALLOWED receipt it stays `false`. Otherwise publish exactly `{"launched":null,"launchStatus":"UNKNOWN"}`. Never infer Python launch or exit from Docker container exit, lease receipt, or missing start acknowledgement. No fabricated timing, exit code, usage, or output. Unknown launch results have unavailable output, empty usage and disabled structured results/artifacts. They cannot be successful or automatically retryable. The private common process schema remains boolean. This is a narrowly scoped public QEC 1.0 result schema extension, **not forward-compatible with older clients that require a boolean**. Update such clients before exposing recovered results to them. Normal results are unchanged. No new migration or worker wire field.

Existing fence generation 2, quarantine history, original assignment binding, credential, grant window, exclusive ownership, lease expiry, native absence proof and exact replay checks remain mandatory. Capacity release, result publication and acknowledged recovery receipt commit together. Old unacknowledged legacy recovery deliveries are not rewritten or promoted; if any exist, stop and inspect instead of replaying blindly.

## Run order

1. Keep both workers stopped. Apply checksum-protected overlay using -CheckOnly first. Do not use -Force to bypass a mismatch.
2. Stop only the existing .NET API. Leave PostgreSQL, Keycloak and Docker Desktop running. Run Python QEC fixture validation, QEC unittest discovery, and Test-I7FOffline.ps1. Build the .NET solution with warnings as errors. The supplied API test is rebased onto I5's original file, with its added regression tests retained.
3. Run the targeted `ObservedRunTransportCommitsOnlyBoundEvidence` integration test group, using your established `QD_M03_TEST_CONNECTION_STRING` and local M03 test database. Do not reset the database or run arbitrary full database tests while the quarantined pilot evidence remains. The targeted scenarios use fresh test workers/users/projects and scoped teardown; they do not remove the pilot attempt. Check the current pilot remains fenced and unreleased afterward. If the test database configuration is unavailable, stop and inspect instead of guessing a connection string.
4. Restart only the updated pilot API using Start-I7FPilot.ps1 -Mode Api in its dedicated terminal, verify HTTPS health, and keep the workers stopped. Do not run the All or Worker startup mode, which rightly rejects outstanding work.
5. Run the recovery driver from the repo root against the original execution and attempt, with an absolute new report outside the repository. Manually paste a fresh local PLAYER session cookie at the hidden prompt (no clipboard access, no echo). Explicit --start-existing-worker authorizes precisely one existing worker start after read-only preflight; no recreation or manual cleanup. The existing native worker already supports authenticated recovery and verified absence evidence. If it exits, do not retry or remove resources. Verify-only without that flag is available after successful settlement if the worker is still running.

```
py -3 services/strategy-runner/tools/acceptance/i7f_recover_unknown.py --execution c30311d0-1a2b-4a3e-a511-53fdb205da5c --attempt 4171a067-7165-4a3b-a28e-2035c712e702 --project 9366b902-5cd0-469a-890f-5cd18bf30fe9 --worker quantdesk-worker-01 --confirm-disposable-test-project --start-existing-worker --report <new absolute report path>
```

Expected: M05_I7F_UNKNOWN_LAUNCH_RECOVERY_OK, FAILED/INFRASTRUCTURE_FAILURE, launchStatus UNKNOWN, fence 2, released, zero native host audit counters. The driver also verifies one acknowledged recovery proof tied to its grant, no duplicated terminal events and consistent public result/status. This is R5 live acceptance, not a guaranteed outcome. Preserve report and logs on any failure. Never share the cookie. Do not start new experiments yet.

## Remaining work

R2: reproduce renewal issue using the instrumented R1 worker after safe recovery, determine exact failure category; change scheduling only with evidence. R3: persist durable release intent/acknowledgement for future launch decisions; not included. R6: complete loss-boundary fault tests. R7: fresh cold/warm acceptance. R8: clean-host audit and broader regression. Independent credentials and multi-worker parallelism remain production gaps. This package does not claim to close I7F.

## Offline validation in preparation environment

- 23 QEC schemas, 60 valid + 115 invalid original fixtures passed.
- 125 QEC Python unit tests (includes 19 new unknown-launch schema tests) passed.
- 89 acceptance-tool unit tests (includes 15 new verifier tests) passed; 6 cache maintenance tests passed.
- 70 schema-valid cross-language input cases prepared. Actual C#/Rust/TypeScript round-trips not run here.
- .NET compilation/integration, PowerShell execution and native Docker recovery must be validated locally. No access to your running pilot or database from this preparation environment.
