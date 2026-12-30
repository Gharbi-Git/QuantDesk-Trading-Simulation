
# ADR-M05-001 — Research Execution Isolation

## Status

Proposed for implementation review.

## Context

QuantDesk Research Studio supports persistent
research projects, immutable source revisions
and execution configurations.

Actual Python execution is not implemented.

Researcher-authored Python must be considered
untrusted.

Running Python directly inside the application
process or on an unrestricted host would
violate the intended security boundaries.

## Decision

Use temporary isolated Linux execution
sandboxes, one per execution attempt.

Use hardened OCI containers as the initial
local development runtime.

Maintain native Windows development with
Docker Desktop.

Implement a replaceable sandbox runtime
abstraction within the Rust Strategy Runner.

Keep the .NET backend authoritative for
authentication, authorization, admission
and durable execution state.

Keep PostgreSQL authoritative for persistent
application and research data.

Do not grant the Rust runner direct database
access.

Do not grant user Python infrastructure
management authority.

Require an independent watchdog for bounded
termination after supervisor failure.

Use the existing QEC v1.0 contracts and
mvp-001 resource policy.

Initially enable only the SCRIPT runtime
capability set.

Retain a separate production isolation
selection and approval process.

## Alternatives considered

### Direct host Python subprocess

Advantages:

- Minimal implementation complexity.
- Fast process startup.

Rejected because ordinary subprocess execution
does not provide the required isolation.

### Persistent container per researcher

Advantages:

- Potentially fast repeated execution.
- Persistent working environment.

Rejected for the initial architecture because
it complicates cleanup, reproducibility,
resource allocation and tenant isolation.

### Temporary hardened OCI containers

Advantages:

- Existing Docker Desktop compatibility.
- Familiar development infrastructure.
- Standardized image packaging.
- Suitable for initial runtime validation.

Selected for controlled local development.

Not automatically approved for production
multi-tenant execution.

### Sandboxed container runtime

Advantages:

- Additional isolation layer.
- Potential OCI compatibility.

Retained as a production candidate.

Requires compatibility, operational and
security validation.

### Lightweight virtual machines and microVMs

Advantages:

- Stronger architectural separation from
  the execution host kernel.

Retained as production candidates.

Require additional infrastructure evaluation.

## Consequences

Execution requires temporary resource
allocation and cleanup.

The runtime implementation must enforce
filesystem, network, privilege, process,
memory, CPU, writable storage and time limits.

The supervisor must preserve trusted evidence.

The system must fail closed when required
controls cannot be applied.

Runtime-specific details remain isolated
behind internal interfaces.

Docker management access becomes a privileged
infrastructure concern.

Local development acceptance does not authorize
public execution of arbitrary user code.

## Deferred decisions

- Production isolation backend.
- Exact runtime management adapter.
- Independent watchdog implementation.
- Python runtime version and immutable image.
- Writable quota implementation.
- Worker transport.
- Durable artifact storage.
- Production worker capacity.

## Acceptance

This ADR becomes an accepted project decision
after repository review.

Implementation acceptance requires the
Phase 6 security and reliability tests.

Production approval remains a separate gate.

## References

- docs/architecture/M05-isolated-execution-v1.md
- docs/architecture/M05-execution-threat-model-v1.md
- docs/contracts/QEC-v1.0-security-and-resource-policy.md
