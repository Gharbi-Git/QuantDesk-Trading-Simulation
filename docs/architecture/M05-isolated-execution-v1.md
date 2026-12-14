
# M05 — Isolated Research Execution Architecture v1.0

## Document status

- Module: M05 Strategy Runner
- Owner: Developer 1
- Checkpoint: Phase 6.1
- Status: Proposed architecture for implementation review
- Execution contract: QEC v1.0
- Initial resource policy: mvp-001

This specification defines the isolated execution
infrastructure for QuantDesk Research Studio.

It does not constitute production security approval.

## 1. Purpose

QuantDesk must execute researcher-authored Python
programs inside bounded, temporary and isolated
Linux execution environments.

The infrastructure must support reproducible
research execution without granting researchers
direct access to the application host, databases,
credentials or other researchers' resources.

Every researcher-authored program is untrusted.

Authentication does not establish code trust.

## 2. Initial execution scope

The initial runtime supports:

- SCRIPT execution mode.
- python-entrypoint capability.
- process-output capability.
- cancellation capability.

The following remain independently capability-gated:

- Structured execution parameters.
- Dataset materialization.
- Structured research results.
- File artifact publication.
- Quantitative engine access.
- Market data gateway access.
- Paper trading.
- Specialized execution modes.

The runtime must reject unsupported capabilities.

It must not silently substitute execution modes,
environments or resource profiles.

## 3. Architectural principles

1. The application backend owns authorization.
2. PostgreSQL owns durable application state.
3. Rust owns execution supervision.
4. Linux provides the execution environment.
5. Every execution attempt receives a private sandbox.
6. User Python has no infrastructure authority.
7. Runtime environments are approved and immutable.
8. Source revisions are immutable.
9. Required isolation controls fail closed.
10. Capacity is released only after verified cleanup.

No researcher receives a persistent container,
interactive shell or unrestricted package manager.

## 4. Logical architecture

Research Studio
    |
    v
ASP.NET Core Execution Coordinator
    |
    +---- PostgreSQL
    |
    v
Authenticated Worker Interface
    |
    v
Rust Strategy Runner
    |
    +---- Independent Host Watchdog
    |
    v
Sandbox Runtime Abstraction
    |
    v
Isolated Linux Execution Sandbox
    |
    v
Approved Python Interpreter

The complete coordinator and worker transport
are implemented during Phase 8.

Phase 6 implements the local execution substrate
and its independently testable safety controls.

## 5. Responsibility boundaries

### 5.1 Application backend

The trusted application backend is responsible for:

- User authentication.
- Project ownership validation.
- Execution admission.
- QEC request validation.
- Source revision resolution.
- Approved environment resolution.
- Resource policy resolution.
- Dataset authorization.
- Persistent execution state.
- Worker authorization.
- Fencing and lease authority.
- Public execution result projection.

The application backend must not execute
researcher-authored Python directly.

### 5.2 Rust Strategy Runner

The trusted Rust supervisor is responsible for:

- Validating authorized execution specifications.
- Preparing private execution resources.
- Verifying source and environment integrity.
- Applying approved sandbox policies.
- Starting Python processes.
- Observing process lifecycle events.
- Capturing bounded process output.
- Enforcing local execution deadlines.
- Requesting and verifying termination.
- Collecting permitted execution outputs.
- Reporting trusted execution evidence.
- Releasing resources after verified cleanup.

The runner does not independently authorize
researchers or financial operations.

The runner has no direct PostgreSQL access.

### 5.3 Independent host watchdog

The watchdog is responsible for enforcing
execution termination when the main supervisor
crashes or loses control of an active sandbox.

The watchdog must not depend exclusively on
the supervisor's process or async task lifecycle.

It must maintain bounded execution authority
using conservative monotonic deadlines.

Phase 6 validates local deadline enforcement
and supervisor crash behavior.

Phase 8 integrates authenticated leases,
fencing and distributed reconciliation.

If termination cannot be verified, affected
resources remain quarantined.

### 5.4 Sandbox runtime

The sandbox runtime provides:

- Process isolation.
- Filesystem isolation.
- Network isolation.
- Resource enforcement.
- Privilege restrictions.
- Runtime lifecycle operations.

The sandbox runtime does not own public
execution state or financial business logic.

### 5.5 Researcher Python process

Researcher-authored Python may:

- Read its approved workspace.
- Import approved Python libraries.
- Perform mathematical computations.
- Use bounded temporary storage.
- Write bounded permitted output.
- Produce stdout and stderr.

Researcher-authored Python must not:

- Access PostgreSQL.
- Access Keycloak.
- Access the Docker management interface.
- Access worker credentials.
- Access another execution.
- Modify committed source.
- Request arbitrary runtime images.
- Install unrestricted dependencies.
- Submit trusted lifecycle events.
- Modify portfolio or accounting state.
- Bypass financial authorization.

## 6. Isolation technology

### 6.1 Development runtime

The initial development runtime uses hardened
OCI containers on Docker Desktop.

The development workflow remains native Windows.

Research execution occurs inside Linux.

Docker-based execution is initially restricted
to controlled local development and testing.

It must not be exposed as a public multi-tenant
execution service.

### 6.2 Production runtime

Production isolation technology remains subject
to separate architecture approval.

Candidates include:

- Hardened OCI runtimes.
- Sandboxed container runtimes such as gVisor.
- Lightweight virtual machine isolation.
- MicroVM-based execution.

The selection must consider:

- Host isolation.
- Tenant isolation.
- Kernel attack surface.
- Resource enforcement.
- Scientific Python compatibility.
- Operational complexity.
- Startup latency.
- Worker recovery.
- Capacity and observability.

Passing local Docker tests is not proof of
production-grade isolation.

### 6.3 Runtime abstraction

The Rust supervisor depends on an internal
sandbox runtime abstraction.

Conceptual operations:

- Prepare.
- Start.
- Observe.
- Terminate.
- Collect.
- Destroy.
- Verify cleanup.

Runtime operations must use trusted handles.

Raw user strings must never become arbitrary
container configuration or shell commands.

The abstraction must not depend on a particular
container engine's public request structures.

Concrete Rust interfaces are finalized during
the relevant implementation checkpoints.

## 7. Trust boundaries

Trusted components:

- Application backend.
- Authorized source storage service.
- Authenticated Rust supervisor.
- Trusted runtime controller.
- Independent host watchdog.

Untrusted components and content:

- Researcher-authored Python.
- Source archives before verification.
- User-provided parameters.
- Dataset contents.
- User-generated files.
- Python stdout and stderr.
- User-generated metrics.
- User-generated result documents.

The browser is not an execution authority.

A container runtime management interface is
a privileged infrastructure capability.

It must not be exposed to the browser,
public API or sandboxed Python processes.

Production execution workers must be separated
from application and database infrastructure.

Only explicitly approved execution resources
may be visible inside a sandbox.

## 8. Execution identity

Execution identity follows QEC v1.0.

An execution is associated with:

- Execution ID.
- Owner ID.
- Project ID.
- Committed source revision.
- Resolved execution specification.

An execution attempt additionally identifies:

- Attempt ID.
- Worker ID.
- Fence generation.
- Applicable execution deadlines.

Each sandbox belongs to exactly one attempt.

Sandbox identity is generated by trusted
infrastructure.

A project identifier, filename or user-provided
string is not a sandbox authorization token.

Phase 6 may use local trusted fixture identities.

It must not introduce a competing public
execution identity contract.

## 9. Private execution filesystem

The runtime uses the QEC filesystem layout:

/workspace
/inputs
/datasets
/outputs
/scratch

Access policies:

| Directory | Policy |
| --- | --- |
| /workspace | Read-only verified source |
| /inputs | Read-only authorized inputs |
| /datasets | Read-only authorized datasets |
| /outputs | Bounded writable output |
| /scratch | Bounded writable temporary storage |

The root runtime filesystem is read-only.

The Python process runs with /workspace as
its working directory.

Python cache and temporary file locations
must be disabled or redirected to bounded
writable storage.

The initial runtime has no enabled dataset
materialization or file artifact publication.

Writable storage may exist without granting
permission to publish its contents.

No writable project directory is shared between
execution attempts.

No application directory, developer home
directory or credential directory is mounted.

Only trusted per-attempt staging resources
may be exposed to the sandbox.

Execution filesystems are temporary and are
not authoritative application persistence.

## 10. Source archive materialization

M03 source archive format v1.0 is authoritative.

The existing ZIP representation contains:

- manifest.json
- source/ entries

The manifest defines workspace node identities,
parent relationships, names and node kinds.

The runner must reconstruct the validated
source tree under /workspace.

The archive manifest is infrastructure metadata
and is not materialized as user source.

Required preparation checks:

- Verify the archive reference authorization.
- Verify the expected compressed byte count.
- Verify the SHA-256 digest.
- Verify the archive format version.
- Validate the complete workspace hierarchy.
- Verify manifest-to-entry correspondence.
- Validate the selected entry-point identity.
- Verify the resolved entry-point path.
- Reject unsafe archive entry types.
- Reject invalid or conflicting paths.
- Enforce decompression limits while streaming.

The runtime must preserve the M03 portable
path rules and Unicode collision policy.

Existing M03 and cross-language archive
fixtures are reused as acceptance inputs.

The following limits remain applicable:

| Resource | Limit |
| --- | ---: |
| Workspace nodes | 511 |
| Archive entries | 512 |
| Manifest size | 1 MiB |
| Individual source file | 2 MiB |
| Compressed archive | 8 MiB |
| Expanded archive | 32 MiB |
| Compression ratio | 100:1 |
| Hierarchy depth | 16 |
| Path size | 512 UTF-8 bytes |
| Path component | 128 UTF-8 bytes |

Symlinks, hardlink escapes, special files,
absolute paths and traversal are prohibited.

Archive validation must occur before execution.

Extraction must use safe filesystem operations
and must independently enforce resource limits.

The runtime must never modify the original
committed PostgreSQL source archive.

## 11. Approved execution command

The runtime launches a fixed approved Python
interpreter using a structured argument vector.

The validated entry point is resolved beneath
the immutable workspace.

No shell command is constructed from user input.

The runtime does not accept arbitrary:

- Executable paths.
- Interpreter flags.
- Environment variables.
- Container images.
- Mount specifications.
- Device specifications.
- Network configuration.
- Security options.

The trusted environment definition determines
the interpreter and supported dependencies.

A stored requirements.txt file is source content.

It is not authorization to install packages.

## 12. Resource policy

The existing QEC mvp-001 policy is retained.

Phase 6 initially validates the standard profile.

Other profile definitions remain unavailable
until explicitly enabled and tested.

Standard effective limits for SCRIPT:

| Property | Value |
| --- | ---: |
| cpuMillicores | 1000 |
| memoryBytes | 1073741824 |
| wallTimeMs | 60000 |
| maxProcesses | 32 |
| writableBytes | 268435456 |
| maxWritableFiles | 1024 |
| maxOutputBytes | 1048576 |
| maxDatasetBytes | 0 |
| maxDatasetCount | 0 |
| maxArtifactBytes | 0 |
| maxArtifactFileBytes | 0 |
| maxArtifactCount | 0 |

These are initial development policy values.

They are not production capacity guarantees.

The sandbox must enforce:

- CPU rate limits.
- Total sandbox memory limits.
- Explicit swap restrictions.
- Process and thread limits.
- Writable byte limits.
- Writable inode limits.
- Monotonic execution deadlines.
- Bounded output capture.

Writable storage limits cover outputs, scratch,
temporary files and runtime caches together.

Multiple writable mounts must not accidentally
multiply the effective execution budget.

Temporary memory-backed storage must be included
in the memory and capacity model.

A directory size check after execution is not
sufficient storage quota enforcement.

CPU shares alone are not a hard CPU rate limit.

Unsupported required resource controls must
prevent execution.

GPU execution is disabled.

## 13. Privilege restrictions

The development sandbox must enforce:

- Non-root execution identity.
- No privileged execution.
- No privilege escalation.
- No unnecessary Linux capabilities.
- Approved system call restrictions.
- Private process namespace.
- Private IPC namespace.
- Private mount namespace.
- No host network namespace.
- Read-only runtime filesystem.
- No host devices exposed beyond required
  standard container pseudo-devices.
- No Docker socket.
- No infrastructure credentials.
- No uncontrolled host mounts.

User-provided source must not influence
these infrastructure policies.

A required missing or ineffective security
control must prevent launch.

## 14. Network isolation

The initial Python sandbox has no authorized
external network access.

The runtime denies:

- External internet connections.
- External DNS resolution.
- Host service access.
- Database access.
- Identity provider access.
- Other execution sandbox access.
- Cloud metadata service access.
- Direct market data provider access.

No ports are published for a user sandbox.

Trusted supervisor communication occurs outside
the untrusted execution environment.

Future market data access requires an explicitly
authorized and separately validated capability.

The sandbox must never receive unrestricted
network access merely to retrieve financial data.

## 15. Local sandbox lifecycle

The internal local lifecycle consists of:

1. Validate.
2. Reserve resources.
3. Prepare source and runtime.
4. Create sandbox.
5. Verify applied isolation controls.
6. Launch Python.
7. Observe execution.
8. Stop or observe process exit.
9. Verify termination.
10. Collect permitted outputs.
11. Destroy sandbox resources.
12. Verify cleanup.
13. Return trusted execution evidence.

This internal lifecycle does not replace
the public QEC execution state machine.

Only the future coordinator commits durable
public execution state.

Local implementation must preserve sufficient
evidence to support QEC reconciliation.

## 16. Deadline enforcement

Applicable initial QEC timing policy:

- Preparation timeout: 60 seconds.
- Running wall time: resolved resource limit.
- Standard running wall time: 60 seconds.
- Finalization timeout: 30 seconds.
- Graceful termination grace: at most 2 seconds.

Execution deadlines use a monotonic clock.

A graceful shutdown must never extend an
authorized execution deadline.

If graceful termination cannot complete within
the remaining budget, forced termination is used.

The entire sandbox process tree must terminate.

Stopping the initial Python PID alone is
not sufficient.

The independent watchdog must remain effective
if the Rust supervisor crashes.

Authenticated lease authority, lease renewal,
fence validation and reconciliation are
integrated during Phase 8.

No automatic re-execution occurs after an
attempt has been launched.

## 17. Process output

Stdout and stderr are separate untrusted streams.

The supervisor captures bounded output.

The initial policy follows QEC:

- Maximum aggregate output: 1 MiB.
- Maximum raw chunk: 16 KiB.
- Maximum decoded event text: 16 KiB.
- Optional report buffer: 256 KiB.
- Separate bounded control channel.

Output handling must:

- Safely process invalid UTF-8.
- Preserve stdout and stderr identity.
- Explicitly report truncation.
- Continue draining or safely discard excess.
- Avoid blocking termination.
- Avoid blocking watchdog and control events.

Python output cannot establish trusted state.

Printed messages such as SUCCESS, FAILED or
CANCELLED are ordinary untrusted text.

Only trusted observations establish process
exit status and termination evidence.

Output must not execute ANSI control sequences,
HTML or other active content in the frontend.

## 18. Execution outcome

The runtime records trusted observations such as:

- Whether sandbox creation succeeded.
- Whether Python was launched.
- Process exit code or termination signal.
- Deadline observations.
- Resource enforcement observations.
- Cancellation observations.
- Output truncation.
- Cleanup evidence.

Stderr output alone does not establish failure.

An arbitrary nonzero exit does not prove
memory exhaustion or another resource violation.

Resource-related failure classifications
require supporting runtime evidence.

Public terminal outcome follows QEC rules.

Phase 6 must not invent an alternative public
execution state or error vocabulary.

Uncertain cleanup must not become a successful
terminal result.

## 19. Artifact collection boundary

The first SCRIPT capability set does not
authorize public file artifact publication.

Phase 6 implements and tests safe collection
mechanisms independently.

The initial future artifact allowlist follows
the QEC CSV and PNG policy.

Collection requires:

- Verified execution termination or equivalent
  immutable safe capture.
- Trusted output directory identity.
- Regular files only.
- Valid relative file paths.
- Bounded file sizes and counts.
- Aggregate byte limits.
- SHA-256 content digests.
- Safe staging and cleanup.

Symlinks, unsafe hardlinks, devices and other
unsupported filesystem entries are rejected.

Generated files must never be automatically
executed or imported as trusted models.

Collection capability does not imply public
artifact publication capability.

Durable artifact storage and authorized
publication are integrated separately.

## 20. Failure and cleanup policy

Cleanup must handle:

- Preparation failures.
- Sandbox creation failures.
- Python runtime failures.
- Explicit cancellation.
- Execution deadlines.
- Resource enforcement stops.
- Output collection failures.
- Supervisor crashes.
- Worker restarts.

Cleanup operations must be idempotent.

Cleanup uses trusted infrastructure identifiers.

The runtime verifies that execution processes
and temporary resources have been removed.

If cleanup cannot be verified:

- Do not report successful completion.
- Do not release affected capacity as safe.
- Quarantine the affected resources.
- Preserve bounded diagnostic evidence.
- Require trusted reconciliation.

## 21. Capacity model

Phase 6 starts with one configured execution slot.

Concurrent isolation may be tested using
explicitly provisioned test capacity.

The worker must not overcommit CPU, memory,
staging storage or writable storage based
solely on currently observed idle usage.

The host requires reserved resources for:

- Runtime management.
- Supervisor operations.
- Watchdog operations.
- Output collection.
- Cleanup.
- Operating system stability.

Production concurrency requires measured
capacity and explicit operational approval.

Per-user admission quotas and global queue
management belong to Phase 8.

## 22. Deferred functionality

Phase 6 does not implement:

- Public execution submission endpoints.
- Durable execution job scheduling.
- Distributed worker leases.
- Distributed fencing authority.
- Public execution event replay.
- Complete environment catalog.
- Unrestricted package installation.
- Market data providers.
- Dataset authorization services.
- Production artifact delivery.
- Research Studio Run integration.
- Research Studio Stop integration.
- Backtesting.
- Paper trading.
- Matching Engine integration.
- Portfolio integration.

Existing Research Studio functionality remains
unchanged unless a shared contract correction
is explicitly reviewed and approved.

## 23. Phase 6 checkpoints

6.1 Architecture and threat model.

6.2 Linux worker and Python runtime foundation.

6.3 Private filesystem and source materialization.

6.4 Sandbox lifecycle implementation.

6.5 Resource enforcement.

6.6 Privilege and network isolation.

6.7 Bounded process output.

6.8 Safe artifact collection foundation.

6.9 Cancellation, watchdog and cleanup.

6.10 Security and reliability acceptance.

Minimum isolation controls must be applied from
the first executable checkpoint.

Later checkpoints strengthen and verify them.

No intermediate checkpoint authorizes public
execution of untrusted workloads.

## 24. Acceptance gate

Phase 6 development acceptance requires:

- Automated functional execution tests.
- Verified source materialization.
- Verified resource enforcement.
- Verified network isolation.
- Verified filesystem isolation.
- Verified process termination.
- Verified supervisor crash behavior.
- Bounded output handling.
- Safe artifact collection tests.
- Verified cleanup and quarantine behavior.
- Existing QEC regression tests.
- Existing application regression baseline.

Production multi-tenant approval is separate.

No public arbitrary Python execution is enabled
solely because Phase 6 development tests pass.

## 25. Open decisions

The following require later validation:

- Production sandbox backend.
- Concrete runtime controller implementation.
- Independent watchdog implementation.
- Exact Linux image and Python version.
- Immutable image build and digest mechanism.
- Writable storage quota implementation.
- Worker deployment topology.
- Authenticated internal worker transport.
- Durable artifact storage.
- Measured worker capacity.
- Production operational security policy.

## 26. References

- docs/contracts/QEC-v1.0-architecture.md
- docs/contracts/QEC-v1.0-execution-modes.md
- docs/contracts/QEC-v1.0-execution-request.md
- docs/contracts/QEC-v1.0-execution-lifecycle.md
- docs/contracts/QEC-v1.0-execution-results.md
- docs/contracts/QEC-v1.0-security-and-resource-policy.md
- docs/architecture/M03-workspace-persistence-v1.md
- docs/architecture/M03-security-audit-v1.md
- contracts/json-schema/strategy/v1/
- tests/contracts/fixtures/source-archives/v1/
- https://docs.docker.com/engine/security/
- https://docs.docker.com/engine/containers/resource_constraints/
- https://docs.docker.com/engine/storage/tmpfs/
- https://gvisor.dev/docs/architecture_guide/security/

## 27. Conclusion

M05 provides controlled research computation
without granting infrastructure or financial
authority to researcher-authored Python.

The initial runtime remains local and bounded.

The design preserves QEC compatibility,
immutable research source, modular application
boundaries and future runtime replaceability.
