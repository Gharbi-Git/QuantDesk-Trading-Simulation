# M05 — Final Backend Acceptance

Date: 2026-12-14
Project: QuantDesk Trading Simulation
Milestone: Research Studio Isolated Execution Infrastructure
Status: ACCEPTED — Restricted Single-Worker Scope

## 1. Objective

Deliver and validate an isolated, database-backed Python
execution infrastructure for QuantDesk Research Studio.

The accepted implementation supports SCRIPT execution through
a trusted Rust worker coordinated by the .NET backend.

## 2. Accepted Architecture

- PostgreSQL is the durable authority for project revisions,
  execution state, ownership, results and recovery receipts.
- The .NET backend controls admission, authorization, scheduling,
  fencing, cancellation, deadlines and terminal settlement.
- A permanent trusted Rust worker operates on a Linux execution host.
- Docker creates isolated execution containers.
- Runtime images are immutable and versioned.
- Approved dependency environments are prepared once and reused
  through read-only mounts.
- Source archives are immutable and bound to committed revisions.
- Each execution attempt receives a dedicated sandbox.
- Native execution resources are removed following settlement.
- Durable local journal evidence supports authorized recovery.
- Interactive terminals and arbitrary shell access are excluded.

## 3. Corrective Implementation

### R1 — Structured Bridge Diagnostics

Implemented credential-safe communication diagnostics,
categorized transport failures and renewal timing evidence.

### R2 — Renewal Resilience

Implemented bounded retry of eligible renewal failures using
the same request identity.

Preserved authority deadlines, fencing and replay semantics.

Corrected infrastructure-failure settlement when execution
authority becomes unavailable.

### R3 — Durable Launch Evidence

Implemented durable launch-intent and launch-acknowledgment
markers bound to execution attempt identity.

Journal transitions are validated and persisted durably.

### R4 — Unknown-Launch Settlement

Introduced conservative public result representation:

- process.launched = null
- process.launchStatus = UNKNOWN

No process timestamps, exit information or output availability
are fabricated when the evidence is insufficient.

### R5 — Native Reconciliation

Validated recovery of previously unresolved attempts through
authorized, fenced reconciliation without manual SQL mutation.

### R6 — Deterministic Native Fault Acceptance

Validated:

- Transient renewal response failure.
- Persistent renewal response failure.
- Worker crash after acknowledged process launch.
- Abrupt worker exit after native gate release but before
  durable launch acknowledgment.

The intermediate launch test uses a dedicated acceptance-only
fault image.

The original normal worker is restored for authorized recovery.

Docker Desktop socket alias compatibility is restricted to the
known socket representation and requires daemon identity checks.

### R7 — Operational Acceptance

All six gates passed:

1. Extended execution authority, cancellation and deadlines.
2. Interrupted dependency preparation and reconstruction.
3. API restart and authorized recovery.
4. Private worker authentication rejection.
5. Single-slot concurrent submission serialization.
6. Warm execution performance benchmarking.

## 4. Automated Regression

| Suite | Passed | Failed | Skipped |
|---|---:|---:|---:|
| .NET integration | 593 | 0 | 0 |
| QEC schema fixtures | 175 | 0 | 0 |
| QEC semantics | 92 | 0 | 0 |
| QEC lifecycle | 67 | 0 | 0 |
| QEC wire policy | 39 | 0 | 0 |
| Unknown-launch recovery | 19 | 0 | 0 |
| Four-language compatibility | 280 | 0 | 0 |
| Acceptance tooling | 107 | 0 | 1 |
| Cache maintenance | 6 | 0 | 0 |
| Source archive fixtures | 2 | 0 | 0 |
| Total | 1380 | 0 | 1 |

The total excludes separate Rust, .NET unit and architecture
test counts, migration checks and live acceptance scenarios.

The four-language compatibility suite exercised 70 cases through
each of the Python, TypeScript, Rust and C# adapters.

Numeric ingress rejection probes also passed.

The normal Linux Rust Docker test target passed, including
the cached release compilation, test and strict Clippy layers.

Rust formatting and Git whitespace verification passed.

## 5. Database Isolation

The final .NET integration regression was performed against
a separate PostgreSQL instance.

The following databases were initialized and validated:

- quantdesk_test
- quantdesk_m03_test

Each database contained 17 applied EF Core migrations.

Latest migration:

20261212213000_ResearchRenewalOwnershipAuthority

The original pilot database was not reset or used for the
final full integration regression.

The isolated regression container was stopped and retained.

## 6. Native Performance

Five sequential warm numerical executions:

| Metric | Value |
|---|---:|
| Successful executions | 5/5 |
| Mean latency | 12.965 s |
| Median latency | 13.031 s |
| Minimum latency | 12.791 s |
| Maximum latency | 13.131 s |
| P95 nearest rank | 13.131 s |
| Completed executions/minute | 4.52 |

No dependency preparation receipts were generated during
the five warm benchmark executions.

Two concurrent submissions completed successfully with
two distinct attempts, two released attempts and zero
overlapping attempt ownership.

These measurements describe single-slot end-to-end pilot
performance, not Python compute latency or a production SLA.

## 7. Final Persistence Verification

Ten previously accepted execution records were revalidated
against the original pilot database.

Expected terminal outcomes:

- SUCCEEDED: 4
- CANCELLED: 1
- TIMED_OUT: 1
- FAILED: 4

FAILED outcomes correspond to intentional infrastructure
fault and recovery scenarios.

All sampled attempts retained their expected settlement
and released ownership.

The intermediate launch crash retained UNKNOWN launch status,
fence generation 2 and acknowledged recovery authorization.

Final offline journal and native host verification passed.

## 8. Resource Integrity

The final acceptance audits confirmed zero outstanding:

- Execution containers.
- Execution volumes.
- Attempt cgroups.
- Pending journal records.
- Delivery uncertainty.
- Claim-in-flight records.
- Unknown resources.
- Unsafe resources.

The original normal worker was restored and subsequently
stopped safely for the final offline audit.

## 9. Final Acceptance Markers

- M05_R6_TRANSIENT_OK
- M05_R6_PERSISTENT_OK
- M05_R6B_DURABLE_CRASH_RECOVERY_OK
- M05_R6B2_INTENT_ONLY_CRASH_RECOVERY_OK
- M05_I5_LIVE_AUTHORITY_OK
- M05_I7F_PREPARATION_INTERRUPTION_OK
- M05_I7F_API_RESTART_OK
- M05_I7F_PRIVATE_AUTH_NEGATIVE_OK
- M05_I7F_SERIAL_CONTENTION_OK
- M05_I7F_BENCHMARK_OK
- M05_I7F_OFFLINE_REGRESSION_OK
- M05_R8_DOTNET_REGRESSION_OK
- M05_R8_DATABASE_HISTORY_OK
- M05_R8_ISOLATED_INTEGRATION_OK
- M05_R8_PERSISTENCE_OK
- M05_R8_FINAL_OFFLINE_HOST_OK
- M05_R8_FINAL_RUST_OK

## 10. Known Limitations

The accepted milestone is restricted to the single-worker,
single-execution-slot pilot configuration.

The following are not certified by this acceptance:

- Distributed multi-worker execution and scalability.
- Independent recovery credential issuance and rotation.
- Production deployment hardening and disaster recovery.
- Complete root-cause resolution of intermittent bridge
  communication and startup failures.
- Arbitrary dependency-helper interruption at every possible
  installation or publication boundary.
- Exhaustive verification of all historical database records.
- Production latency or throughput guarantees.
- Full frontend integration of the Research Studio execution flow.
- Native BACKTEST, MODEL and SIMULATION execution capabilities.

Frontend consumers must support nullable public launch evidence
and must distinguish UNKNOWN from a confirmed non-launch.

Previously persisted legacy results are not retroactively
rewritten by the unknown-launch correction.

## 11. Conclusion

The M05 isolated SCRIPT execution backend has satisfied the
planned restricted native acceptance gates.

The architecture, execution authority, dependency lifecycle,
durable launch evidence, terminal settlement and fenced
recovery mechanisms are ready for integration with the
Research Studio frontend.

Production expansion requires separate implementation
and acceptance milestones.

Technical acceptance: COMPLETE.
Repository closure: Pending commit, review and merge.