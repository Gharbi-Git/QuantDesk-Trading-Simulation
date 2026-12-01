
# M03 - Research Run Configurations V1

## 1. Purpose

A research run configuration is a persistent,
reusable description of a proposed execution
of a Python entry point.

A run configuration is not an execution job,
running process or trading order.

Multiple configurations may reference the same
Python file with different execution parameters.

## 2. Persistence boundary

Run configurations are persisted separately
from immutable source archives.

Configuration mutations do not create
workspace revisions.

Configurations belong to research projects.

All application operations enforce project
ownership and active project state.

A project may contain at most 50 configurations.

Configuration names are unique within a project
according to existing domain normalization rules.

## 3. Entry-point references

Configurations reference stable workspace
node identifiers rather than physical paths.

The current logical entry-point path is resolved
against the selected saved workspace revision.

Entry-point availability is derived, not stored.

Supported availability states:

- Available
- Missing
- NotPythonFile
- NoSavedWorkspace

Moving or renaming a Python file while preserving
its node identifier preserves the reference.

Deleting a file does not delete its configurations.

Recreating a filename with a different node
identifier does not reconnect old references.

Creating a configuration requires an existing
Python entry point.

Changing an existing entry-point reference requires
a valid replacement Python file.

An existing broken reference may be retained
during other configuration modifications.

Availability alone does not establish
execution eligibility.

## 4. Execution settings

Each configuration stores:

- Stable identifier
- Project identifier
- Configuration name
- Entry-point file identifier
- Execution mode
- Optional environment profile identifier
- Optional resource profile identifier
- Structured JSON parameters
- Optimistic concurrency version
- Creation and modification timestamps

Supported execution modes:

- Script
- Research
- Model
- Backtest
- Simulation

Persisting these modes does not imply that
the corresponding execution engines are
already implemented.

Approved runtime environment and resource profile
resolution belongs to later execution phases.

## 5. Concurrency contracts

Create and update requests require a non-empty
expected workspace revision identifier.

Update and delete requests require a non-negative
expected configuration version.

Workspace revision concurrency protects
entry-point validation.

Configuration version concurrency protects
configuration mutations.

The planned persistence service will serialize
configuration mutations through project-scoped
transactional PostgreSQL synchronization.

Collection limits and uniqueness must remain
valid under concurrent creation requests.

## 6. Application contracts

Phase 4.7A introduces:

- CreateResearchRunConfigurationRequest
- UpdateResearchRunConfigurationRequest
- DeleteResearchRunConfigurationRequest
- ResearchRunConfigurationSnapshot
- ResearchRunConfigurationEntryPoint
- ResearchRunConfigurationView
- ResearchRunConfigurationList
- ResearchRunConfigurationCommandResult
- IResearchRunConfigurationService

Application contracts remain independent
of ASP.NET Core and HTTP status codes.

Detailed input validation remains delegated
to the existing run configuration domain rules.

Read operations return resolved entry-point
availability without modifying persistence state.

## 7. Application command statuses

- Success
- InvalidInput
- ProjectNotFound
- ConfigurationNotFound
- NameConflict
- VersionConflict
- WorkspaceRevisionConflict
- LimitExceeded
- EntryPointUnavailable

Successful commands include an immutable
configuration metadata snapshot.

Failed commands do not contain configuration
metadata.

## 8. Validation

Phase 4.7A introduces 37 unit test cases.

The tests cover request validation,
concurrency identifier validation,
metadata snapshot mapping, stable entry-point
resolution and command result invariants.

No database migration or new external
dependency is introduced.

## 9. Subsequent implementation

Phase 4.7B: Owner-scoped configuration reads.

Phase 4.7C: Configuration creation,
updates and deletion.

Phase 4.7D: Concurrent mutation validation.

Phase 4.7E: Authenticated REST endpoints.

Phase 4.7F: Final acceptance validation.

Dataset attachment management follows
in Phase 4.8.

Execution coordinator and Rust Strategy Runner
integration remain subsequent project phases.
## 10. Phase 4.7B - Owner-scoped configuration reads

ResearchRunConfigurationReader implements the
read side of run configuration management.

Supported operations:

- List configurations belonging to an active
  research project owned by the requesting player.

- Retrieve a specific configuration scoped
  to its project and owner.

The reader establishes project ownership before
reading configuration records or source archives.

Foreign, nonexistent and deleted projects
return no configuration data.

Configuration identifiers cannot be used
to bypass project ownership.

All entity queries use AsNoTracking.

Configuration lists are ordered by normalized
configuration name and identifier.

The reader owns a PostgreSQL RepeatableRead
transaction to establish a consistent read snapshot.

Project metadata, configuration records and
workspace contents are resolved within that
same database snapshot.

The injected workspace service must share
the reader's scoped database context.

Current workspace contents are loaded through
the existing research workspace service.

A list operation decompresses the current
workspace archive at most once.

Empty configuration collections and missing
configuration detail requests do not load archives.

Legacy projects without saved workspace revisions
do not require archive loading.

Entry-point availability is resolved against
the current workspace snapshot.

The result includes the workspace revision
used for entry-point resolution.

Supported statuses remain:

- Available
- Missing
- NotPythonFile
- NoSavedWorkspace

Workspace changes do not modify persisted
configuration metadata or concurrency versions.

Reading configurations does not create
archives, revisions or configuration records.

A configuration remains persisted after
its project is soft-deleted but becomes
inaccessible through owner-scoped reads.

Twelve integration test cases validate:

- Empty configuration collections.
- Metadata fidelity and ordering.
- Single archive loading per list.
- Stable entry-point references.
- Broken entry-point references.
- Legacy compatibility.
- Ownership and project isolation.
- Soft deletion protection.
- Invalid identifiers and cancellation.
- Consistent reads during concurrent workspace saves.

Test-only configuration seeding uses the
existing domain entity and persistence mapping.

The configuration reader will be composed into
IResearchRunConfigurationService in Phase 4.7C.

No REST endpoints, database migrations or
external dependencies are introduced.
## 11. Phase 4.7C.1 - Transactional configuration creation

ResearchRunConfigurationWriter implements persistent
run configuration creation.

Creation requires:

- An active research project owned by the requester.
- A valid expected workspace revision identifier.
- An existing Python entry-point node.
- A valid configuration name.
- A supported execution mode.
- Valid optional profile identifiers.
- Valid structured execution parameters.

The writer owns a PostgreSQL ReadCommitted transaction.

The parent research project is locked using
SELECT FOR NO KEY UPDATE.

The locking query is parameterized and scoped
to the project identifier, owner identifier
and active project state.

The project lock is acquired before workspace
revision validation and configuration collection
inspection.

Configuration mutations must follow the same
project-first locking policy.

The injected workspace service shares the
writer's scoped database context.

The current workspace is resolved within
the mutation transaction.

Configuration creation requires the expected
revision to match the current saved revision.

The existing domain entity owns configuration
name normalization and detailed validation.

Configuration names must be unique within
their research project.

The existing database unique index remains
the final name uniqueness safeguard.

A project may contain at most 50 configurations.

The collection count is validated while
holding the parent project lock.

Multiple configurations may reference
the same Python entry-point identifier.

All five execution modes may be persisted.

Optional profile identifiers remain descriptive
until the runtime profile registries exist.

Omitted execution parameters default to
the existing domain representation.

Configuration creation does not modify:

- Project concurrency version.
- Current workspace revision.
- Source archives.
- Workspace revision history.
- Dataset attachments.
- Blueprint provenance.

Configuration timestamps are aligned with
PostgreSQL microsecond precision.

Uncommitted operations are rolled back
through transaction disposal.

Unexpected persistence exceptions propagate.

Candidate configuration entities are detached
after successful and unsuccessful commands.

Mutation operations reject nested transactions,
ambient transactions and unrelated pending changes.

Thirteen integration test cases validate creation,
execution modes, ownership, stale revisions,
domain validation, entry-point availability,
name uniqueness, capacity and transaction rollback.

Concurrent enforcement of collection limits and
cross-operation lock ordering will be validated
in Phase 4.7D.

Update and deletion follow in Phase 4.7C.2.

No REST endpoint, database migration or
external dependency is introduced.
## 12. Phase 4.7C.2 - Configuration update and deletion

ResearchRunConfigurationWriter now implements
configuration creation, update and deletion.

All configuration mutations acquire the parent
research project row lock before inspecting
configuration state.

Mutations require an active project belonging
to the requesting owner.

Configuration lookup is scoped to both the
project identifier and configuration identifier.

The writer retrieves fresh committed configuration
state after acquiring the parent project lock.

Previously tracked copies are not used as the
authoritative concurrency state.

### Configuration updates

Updates require:

- Expected workspace revision identifier.
- Expected configuration concurrency version.
- Valid configuration metadata.
- Valid execution mode and parameters.

The expected workspace revision protects
entry-point validation.

The expected configuration version protects
against lost configuration updates.

An existing broken entry-point reference may
be retained during other configuration changes.

Changing an entry-point identifier requires
an existing Python file in the current workspace.

Configuration metadata validation and name
normalization remain domain responsibilities.

Normalized names remain unique within a project.

A configuration may retain its own normalized
name during an update.

Null ParametersJson preserves existing parameters.

An empty JSON object clears existing parameters.

Null environment and resource profile identifiers
represent default profile selection.

Identical updates preserve the existing
configuration version and modification timestamp.

Changed updates increment the configuration
version through the existing domain entity.

### Configuration deletion

Configuration deletion physically removes the
selected configuration record.

Deletion requires the expected configuration version.

Deletion does not require a workspace revision
identifier or valid Python entry point.

Deletion does not load source archives.

Deleted configuration names become available
for reuse by new configuration records.

Repeated deletion of an absent configuration
returns ConfigurationNotFound.

### Persistence guarantees

Configuration mutations do not modify:

- Project concurrency version.
- Current workspace revision.
- Workspace revision history.
- Source archive contents.
- Blueprint provenance.
- Dataset attachments.

Rejected mutations do not commit changes.

Unexpected persistence exceptions propagate.

Database concurrency exceptions are translated
into configuration version conflicts.

Tracked mutation entities are detached after
command completion or failure.

### Application service composition

ResearchRunConfigurationService implements
IResearchRunConfigurationService.

Read operations delegate to
ResearchRunConfigurationReader.

Mutation operations delegate to
ResearchRunConfigurationWriter.

The reader, writer and workspace service must
share the same scoped database context.

Read operations use RepeatableRead isolation.

Mutation operations use ReadCommitted isolation
and parent project row synchronization.

Dependency injection and REST endpoint registration
remain deferred until Phase 4.7E.

### Validation

Eight integration test cases validate:

- Successful configuration updates.
- Unchanged update detection.
- Parameter preservation and clearing.
- Stale configuration and workspace versions.
- Duplicate name protection.
- Broken entry-point retention and repair.
- Physical configuration deletion.
- Ownership and project isolation.
- Transaction rollback after database mutation.
- Invalid identifiers and cancellation.
- Context and transaction guards.

All five application service operations
are implemented following this checkpoint.

Concurrent mutation validation follows
in Phase 4.7D.

No database migration or external dependency
is introduced.