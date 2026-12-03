
# M05 — Execution Threat Model v1.0

## Status

- Checkpoint: Phase 6.1
- Owner: Developer 1
- Status: Proposed
- Security acceptance: Pending

This document defines the initial threat model
for isolated quantitative research execution.

No production security certification is implied.

## 1. Protected assets

- Application host.
- Execution host.
- PostgreSQL data.
- Keycloak identities.
- Infrastructure credentials.
- Research source archives.
- Immutable source revisions.
- Researcher privacy.
- Execution inputs.
- Execution results.
- Financial datasets.
- Worker availability.
- Application availability.
- Trusted execution metadata.
- Portfolio and accounting integrity.

## 2. Threat actors

- Authenticated malicious researcher.
- Researcher submitting accidentally unsafe code.
- Malicious or compromised Python dependency.
- Hostile source archive.
- Hostile generated artifact.
- Unauthorized application caller.
- Stale or compromised worker identity.

Authentication does not establish trust in
researcher-authored programs.

## 3. Security assumptions

The application backend, approved supervisor,
runtime controller and independent watchdog
are trusted infrastructure components.

Operating system and runtime vulnerabilities
remain residual risks.

Container isolation is not equivalent to
proof of complete host security.

Local Docker development does not establish
production multi-tenant approval.

## 4. Threat register

| ID | Threat | Required control | Checkpoint |
| --- | --- | --- | --- |
| M05-T01 | Host filesystem access | Private mounts and restricted runtime | 6.6 |
| M05-T02 | Cross-execution data access | Private per-attempt filesystem | 6.3 |
| M05-T03 | Committed source mutation | Read-only source materialization | 6.3 |
| M05-T04 | Archive path traversal | Strict archive validation | 6.3 |
| M05-T05 | Excessive archive expansion | Streaming decompression limits | 6.3 |
| M05-T06 | Source integrity mismatch | SHA-256 verification | 6.3 |
| M05-T07 | Arbitrary command execution outside sandbox | Fixed interpreter and trusted runtime configuration | 6.4 |
| M05-T08 | CPU exhaustion | Enforced CPU rate quota | 6.5 |
| M05-T09 | Memory exhaustion | Sandbox memory and swap policy | 6.5 |
| M05-T10 | Process and thread exhaustion | PID and thread limits | 6.5 |
| M05-T11 | Writable storage exhaustion | Byte and inode quota enforcement | 6.5 |
| M05-T12 | Infinite execution | Monotonic deadline and watchdog | 6.9 |
| M05-T13 | Unauthorized network access | Default-deny network isolation | 6.6 |
| M05-T14 | Infrastructure credential access | Secret isolation | 6.6 |
| M05-T15 | Runtime management access | No management socket or endpoint | 6.6 |
| M05-T16 | Privilege escalation | Non-root and restricted privileges | 6.6 |
| M05-T17 | Excessive process output | Bounded output capture | 6.7 |
| M05-T18 | Forged success messages | Trusted process evidence | 6.7 |
| M05-T19 | Invalid UTF-8 output | Safe bounded decoding | 6.7 |
| M05-T20 | Artifact path escape | Trusted collection and path checks | 6.8 |
| M05-T21 | Unsafe generated file | Explicit file policy | 6.8 |
| M05-T22 | Orphaned processes | Whole-sandbox termination | 6.9 |
| M05-T23 | Supervisor crash | Independent watchdog | 6.9 |
| M05-T24 | Abandoned temporary resources | Idempotent cleanup and recovery | 6.9 |
| M05-T25 | Worker capacity exhaustion | Explicit resource reservations | 6.5 |
| M05-T26 | Missing isolation control | Fail-closed preparation | 6.4 |
| M05-T27 | Unapproved runtime environment | Immutable environment verification | 7 |
| M05-T28 | Stale worker execution authority | Leases and fencing | 8 |
| M05-T29 | Duplicate execution | Durable admission and attempt rules | 8 |
| M05-T30 | Unauthorized result retrieval | Object-level backend authorization | 9 |
| M05-T31 | Unauthorized financial operations | Trusted module boundaries | Future trading integration |
| M05-T32 | Uncertain cleanup | Quarantine and reconciliation | 6.9 |
| M05-T33 | Runtime management compromise | Restricted trusted controller and isolated host | 6 / Deployment |
| M05-T34 | Sandbox escape through runtime vulnerability | Stronger isolation and operational security review | Deployment |

## 5. Security control categories

### 5.1 Preventive controls

- Immutable source verification.
- Approved runtime selection.
- Private execution filesystem.
- Non-root execution.
- Restricted capabilities.
- Restricted system calls.
- Network isolation.
- CPU quotas.
- Memory limits.
- Process limits.
- Writable storage quotas.
- Bounded output.

### 5.2 Detective controls

- Runtime inspection.
- Process exit evidence.
- Resource enforcement observations.
- Output truncation observations.
- Deadline observations.
- Cleanup verification.
- Restricted infrastructure diagnostics.

### 5.3 Corrective controls

- Forced sandbox termination.
- Idempotent resource cleanup.
- Watchdog intervention.
- Worker quarantine.
- Controlled reconciliation.
- Operational security escalation.

## 6. Security acceptance scenarios

### M05-SEC-001

Normal standalone Python script.

Expected:

- Approved runtime launches.
- Stdout is captured.
- Exit evidence is recorded.
- Sandbox resources are reclaimed.

### M05-SEC-002

Python script with a syntax or runtime error.

Expected:

- Process failure is observed.
- Stderr remains untrusted text.
- Supervisor remains operational.
- Resources are reclaimed.

### M05-SEC-003

Source archive integrity mismatch.

Expected:

- Preparation is rejected.
- Python is not launched.
- Temporary resources are safely reclaimed.

### M05-SEC-004

Malformed or unsafe source archive.

Expected:

- Archive is rejected.
- No writes occur outside the staging boundary.
- Python is not launched.

### M05-SEC-005

Attempted source modification.

Expected:

- Source write is denied.
- Committed source remains unchanged.

### M05-SEC-006

Cross-execution filesystem access.

Expected:

- Execution cannot read another attempt's data.
- No shared writable state is exposed.

### M05-SEC-007

Unauthorized network access.

Expected:

- External connections are denied.
- Application services are unreachable.
- Infrastructure secrets are unavailable.

### M05-SEC-008

Excessive memory allocation.

Expected:

- Configured memory limits remain effective.
- Failure classification uses verified evidence.
- Host and supervisor remain operational.

### M05-SEC-009

Excessive CPU computation.

Expected:

- CPU rate is constrained.
- Applicable wall deadline remains effective.

### M05-SEC-010

Excessive child processes or threads.

Expected:

- Process budget remains enforced.
- Worker remains operational.
- Descendant processes cannot outlive the sandbox.

### M05-SEC-011

Excessive writable bytes or filesystem entries.

Expected:

- Writable storage remains bounded.
- Host disk and memory reserves are protected.

### M05-SEC-012

Infinite execution.

Expected:

- Execution deadline is enforced.
- Entire sandbox process tree terminates.
- Cleanup is verified.

### M05-SEC-013

Explicit cancellation.

Expected:

- Execution receives trusted termination.
- Descendant processes terminate.
- Cleanup evidence is recorded.

### M05-SEC-014

Supervisor crash during execution.

Expected:

- Independent watchdog remains effective.
- Execution cannot continue indefinitely.
- Uncertain resources are quarantined.

### M05-SEC-015

Excessive stdout and stderr.

Expected:

- Output remains bounded.
- Truncation is explicit.
- Control operations remain responsive.

### M05-SEC-016

Invalid UTF-8 and forged lifecycle messages.

Expected:

- Output is safely decoded or replaced.
- No trusted state is inferred from user text.
- No active content is executed.

### M05-SEC-017

Unsafe artifact collection.

Expected:

- Unsupported entries are rejected.
- Collection cannot escape the output directory.
- File publication remains capability-gated.

### M05-SEC-018

Missing mandatory isolation control.

Expected:

- Runtime fails closed.
- Python is not launched.

### M05-SEC-019

Partial sandbox preparation failure.

Expected:

- Resources already allocated are reclaimed.
- Repeated cleanup is safe.

### M05-SEC-020

Uncertain termination or cleanup.

Expected:

- Successful completion is not fabricated.
- Affected capacity remains quarantined.
- Reconciliation evidence is preserved.

### M05-SEC-021

Approved multi-file Python project.

Expected:

- Python resolves legitimate local imports.
- Source remains read-only.
- No additional host directories are exposed.

### M05-SEC-022

Disabled dataset and artifact capabilities.

Expected:

- Unauthorized dataset staging is rejected.
- No public artifact publication occurs.
- Effective capability limits remain zero.

### M05-SEC-023

Missing or mismatched runtime identity.

Expected:

- Runtime preparation is rejected.
- No unapproved interpreter is launched.

### M05-SEC-024

Concurrent isolated execution attempts.

Expected:

- Each attempt has independent resources.
- Configured capacity is respected.
- Cleanup affects only the intended attempt.

## 7. Existing QEC traceability

The Phase 6 security suite extends rather than
replaces the existing QEC acceptance scenarios.

Primary related requirements:

- QEC-R05: Cancellation and timeout.
- QEC-R06: Approved runtime and authorized inputs.
- QEC-R07: Sandbox isolation.
- QEC-R08: Bounded output and artifacts.
- QEC-R10: Financial authority boundaries.
- QEC-R12: Normal Python execution.

Related security scenarios:

- QEC-S08 through QEC-S09.
- QEC-S11 through QEC-S21.
- QEC-S23.
- QEC-S27 through QEC-S30.

Distributed authorization, fencing and
public result access are validated during
their respective integration phases.

## 8. Residual risks

The following cannot be eliminated solely by
application-level validation:

- Linux kernel vulnerabilities.
- Container runtime vulnerabilities.
- Approved dependency vulnerabilities.
- Hardware side-channel attacks.
- Privileged runtime controller compromise.
- Infrastructure operator compromise.
- Host resource accounting defects.

Production approval requires additional
isolation assessment and operational controls.

## 9. Acceptance status

All scenarios defined in this document
are initially NOT EXECUTED.

Implementation evidence will be recorded
during Phases 6.2 through 6.10.

The final Phase 6 acceptance record must
identify:

- Tested runtime and version.
- Operating system and kernel.
- Image identity.
- Applied resource policy.
- Effective isolation configuration.
- Automated test outcomes.
- Unsupported or failed controls.
- Remaining limitations.

Failed mandatory security controls block
the corresponding execution acceptance.

## 10. Conclusion

Research execution must remain independent
of financial and application authority.

The sandbox is an infrastructure security
boundary, not a Python language restriction.

Production execution remains disabled until
the required security and operational gates
have been independently satisfied.
