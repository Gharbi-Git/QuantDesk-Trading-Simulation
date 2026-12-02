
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
## 14. Phase 4.7D.2 - Cross-operation concurrency

Run configuration mutations are validated against
concurrent workspace saves and project deletions.

Eight integration test cases cover:

- Configuration creation versus workspace save.
- Configuration update versus workspace save.
- Configuration creation versus project deletion.
- Configuration update versus project deletion.

Each operation pair is tested in both
controlled commit orderings.

### Configuration-first ordering

The configuration mutation acquires the parent
project lock before its initial persistence call.

A test-only interceptor pauses the configuration
transaction while the project lock is held.

The competing workspace save or project deletion
is started using an independent database context.

A third PostgreSQL connection observes the actual
blocking relationship using pg_blocking_pids.

The configuration transaction is released only
after PostgreSQL reports the expected lock wait.

The configuration mutation commits first.

The competing project operation subsequently
continues and commits.

A workspace save may remove a previously valid
Python entry point.

The persisted configuration remains intact.

Its entry-point availability is recalculated
against the newly committed workspace revision.

Project deletion preserves configuration records
while removing owner access to the deleted project.

### Project-first ordering

The configuration mutation pauses immediately
before acquiring its parent project lock.

The competing workspace save or project deletion
commits before the configuration mutation resumes.

If a workspace save wins, configuration creation
or update returns WorkspaceRevisionConflict.

If project deletion wins, configuration creation
or update returns ProjectNotFound.

Rejected configuration creations leave no records.

Rejected configuration updates preserve the
previous committed configuration metadata.

### Persistence invariants

Independent verification contexts confirm:

- Correct project concurrency version.
- Correct project deletion status.
- Correct current workspace revision.
- Contiguous historical revision numbering.
- Valid source archive integrity.
- Absence of unreferenced source archives.
- Preservation of original Python source.
- Correct configuration metadata and version.
- Correct resolved entry-point availability.
- Unchanged blueprint provenance.
- Unchanged dataset attachment state.

All synchronization waits are bounded.

Paused operations are released through finally
blocks before database context disposal.

Thirteen dedicated configuration concurrency
integration tests now cover the selected
configuration and cross-operation races.

No new production synchronization mechanism,
database migration or external dependency
is introduced.

## 15. Phase 4.7D - Concurrency validation completion

The Run Configuration application service
has completed the selected concurrency
validation scenarios.

Validated invariants include:

- Project-scoped normalized name uniqueness.
- Maximum 50 configurations per project.
- Configuration optimistic concurrency.
- Independent progress across different projects.
- Workspace revision consistency.
- Project soft deletion protection.
- Transactional lock coordination.
- Preservation of immutable workspace history.

The next checkpoint introduces authenticated
Run Configuration REST endpoints.

Runtime execution and profile authorization
remain subsequent implementation phases.
## 16. Phase 4.7E.1 - HTTP contracts and wire representations

Explicit HTTP request and response contracts
are introduced for run configuration management.

HTTP contracts remain separate from application
contracts and persisted domain entities.

The planned project-scoped REST resource is:

/api/research/projects/{projectId}/run-configurations

Supported execution-mode wire values:

- script
- research
- model
- backtest
- simulation

Execution modes are represented by exact,
case-sensitive lowercase strings.

Numeric execution-mode representations
are not accepted.

Entry-point availability wire values:

- available
- missing
- not-python-file
- no-saved-workspace

Configuration parameters are represented
as structured JSON objects on the HTTP boundary.

The request mapper converts these objects
into the existing ParametersJson representation.

Detailed parameter constraints remain the
responsibility of the existing domain rules.

On creation, omitted or null parameters
use the existing domain default.

On update, omitted or null parameters
preserve the existing parameter object.

An empty JSON object clears existing parameters.

A supplied valid JSON object replaces
existing parameters.

Omitted or null profile identifiers represent
default environment or resource selection.

Create and update requests require an expected
workspace revision identifier.

Update requests additionally require an
expected configuration concurrency version.

The strict JSON deserializer rejects:

- Unknown root-level properties.
- Duplicate root-level properties.
- Incorrect property-name casing.
- Missing required constructor properties.
- Invalid JSON property types.
- String representations of numeric versions.

Malformed payloads are translated into HTTP
client errors by the upcoming endpoint layer.

Response contracts expose configuration metadata
and structured execution parameters.

List and detail responses additionally expose
derived entry-point availability and the
workspace revision used for its resolution.

Mutation responses return committed configuration
metadata without performing another workspace read.

Response parameters are cloned from JsonDocument
to preserve their independent lifetime.

Internal normalized names, owner identifiers and
serialized ParametersJson strings are not exposed.

Twenty-four HTTP contract test cases validate
wire representations, strict deserialization,
request mapping and response serialization.

The tests are hosted in the existing integration
test project because it references QuantDesk.Api.

These contract tests require no running database
or authentication provider.

Authenticated endpoint registration, request
size limits, CSRF enforcement and HTTP error
translation follow in Phase 4.7E.2.

No database migration or external dependency
is introduced.

## 17. Phase 4.7E.2 - Authenticated REST endpoints

ResearchRunConfigurationEndpoints exposes
the complete run configuration application service.

Base resource:

/api/research/projects/{projectId}/run-configurations

Supported operations:

- GET collection: list configurations.
- GET configuration: retrieve configuration detail.
- POST collection: create configuration.
- PUT configuration: update configuration.
- DELETE configuration: remove configuration.

All routes require the PlayerOnly authorization policy.

The authenticated internal quantdesk_user_id
claim supplies the owner identifier.

Client-provided owner identifiers are not accepted.

POST, PUT and DELETE require valid CSRF tokens.

POST and PUT require a JSON content type.

Create and update request bodies use strict
endpoint-specific JSON deserialization.

The transport request body limit is 256 KiB.

The endpoint preserves stricter existing server
request body limits.

The actual received byte count is validated
independently of the Content-Length header.

Domain execution parameter limits remain unchanged.

Malformed request bodies return HTTP 400.

Oversized request bodies return HTTP 413.

Unsupported content types return HTTP 415.

Application command failures are translated
into standardized research API errors.

Entry-point unavailability returns HTTP 422.

Name, capacity, workspace revision and configuration
version conflicts return HTTP 409.

Inaccessible resources return HTTP 404.

Configuration detail reads do not distinguish
inaccessible projects from inaccessible configurations.

Successful configuration creation returns HTTP 201
with the configuration resource Location header.

Successful updates return HTTP 200.

Mutation responses expose committed configuration
metadata without an additional workspace read.

Successful deletion returns HTTP 204.

Deletion requires a single non-negative
expectedVersion query parameter.

Configuration handler responses use
Cache-Control: no-store.

Authorization middleware may reject requests
before the endpoint filter executes.

### Dependency injection

The following components are registered as scoped:

- ResearchRunConfigurationReader
- ResearchRunConfigurationWriter
- IResearchRunConfigurationService

ResearchRunConfigurationService composes
the reader and writer.

All three components share the existing scoped
QuantDeskDbContext and research workspace service.

Existing archive codec lifetimes remain unchanged.

The existing Program.cs authentication,
authorization and shared application services
are preserved.

### Validation

One authenticated HTTP lifecycle smoke test
exercises all five production endpoints.

The test creates a modular research project,
resolves its Python entry-point identifier,
creates a run configuration, retrieves it,
updates it and deletes it.

Configuration metadata, structured parameters,
optimistic versions, Location headers and
cache-control behavior are verified.

The project and workspace revision remain unchanged
throughout the configuration lifecycle.

Comprehensive negative HTTP integration
validation follows in Phase 4.7E.3.

No database migration or external dependency
is introduced.

## 18. Phase 4.7E.3 - Comprehensive HTTP validation

The complete Run Configuration REST API is
validated through the existing authenticated
HTTP integration test infrastructure.

Nineteen integration test cases exercise the
selected successful and rejected HTTP scenarios.

### Authentication and authorization

All five configuration routes require an
eligible authenticated PLAYER identity.

Anonymous requests are rejected.

ADMIN and SUPERUSER identities cannot access
the player-only configuration resource.

Combined administrative and player roles
follow the existing effective-role policy.

Missing, malformed and empty internal owner
identifiers are rejected.

### Ownership and project isolation

Configuration access requires ownership of
the parent active research project.

Configuration identifiers cannot be reused
to retrieve or mutate another project's records.

Soft-deleted projects reject configuration
reads, creations, updates and deletions.

Persisted configuration records survive
parent project soft deletion.

### CSRF protection

POST, PUT and DELETE reject missing and
invalid CSRF tokens.

Rejected CSRF requests preserve committed
configuration and workspace state.

### Strict JSON validation

Invalid request bodies are rejected,
including malformed JSON, incorrect property
types, unknown properties, duplicate properties
and unsupported execution-mode representations.

Invalid nested execution parameters are
rejected by the existing validation pipeline.

### Transport limits

POST and PUT require a JSON content type.

The 256 KiB request transport limit is validated
using known-length and unknown-length HTTP content.

A valid request exactly at the configured limit
is accepted.

Requests exceeding the limit by one byte
are rejected.

The separate domain execution parameter
constraints remain unchanged.

### Concurrency and collection rules

Stable HTTP error codes are verified for:

- Duplicate normalized configuration names.
- Stale configuration versions.
- Stale workspace revisions.
- Configuration collection capacity.

Identical updates preserve configuration
versions and modification timestamps.

Deletion requires one valid non-negative
expectedVersion query parameter.

Missing and malformed deletion versions
are rejected.

The 50-configuration collection limit is
validated through the production HTTP endpoints.

Deleting a configuration releases capacity
and allows its name to be reused.

### Entry-point lifecycle

Missing and non-Python entry points
return HTTP 422.

Workspace revisions may invalidate an
existing configuration without deleting it.

Configuration detail responses expose
the resulting entry-point availability.

An existing broken reference may be retained
while editing other configuration metadata.

Changing to a valid Python node repairs
the broken entry-point reference.

Stale workspace revision identifiers
cannot authorize configuration mutations.

### Persistence guarantees

Rejected HTTP mutations preserve committed
configuration state.

Configuration mutations do not create
workspace revisions or source archives.

The test database is cleaned using
fixture-owned project and configuration records.

No production code modification,
database migration or external dependency
is introduced by this checkpoint.

Final Run Configuration acceptance and
architecture consolidation follow in Phase 4.7F.

## 19. Phase 4.7F - Final acceptance

Run configuration management is validated
through complete research workspace lifecycles.

Two end-to-end acceptance cases use:

- Modular research blueprint.
- Pipeline research blueprint.

Each workflow creates a versioned research
project through the production REST API.

An initial configuration references the
authoritative blueprint Python node identifier.

The workspace is extended by moving and
renaming the original Python entry point
while preserving its identifier.

A second Python file and configuration
are introduced.

Both configurations resolve against the
current saved workspace revision.

Restoring the original blueprint creates
a new immutable workspace revision.

The original configuration remains available.

The second configuration becomes unavailable
because its referenced node is absent.

Restoring the extended workspace creates
another immutable revision.

Restoration of the second Python node
automatically recovers its configuration
entry-point availability.

No configuration mutation is required.

Configuration identities, execution modes,
profile identifiers, structured parameters,
versions and timestamps remain unchanged
throughout the workspace lifecycle.

Repeated identical restoration is a no-op.

Historical source contents remain immutable,
including Unicode and CRLF line endings.

Independent PostgreSQL verification confirms:

- Correct project version.
- Correct current revision pointer.
- Contiguous revision numbering.
- Valid source archive integrity.
- Absence of unreferenced archives.
- Independent configuration lifecycles.
- Preserved blueprint provenance.

### Shared test fixture cleanup

The shared M03 HTTP fixture now removes
fixture-owned run configurations and dataset
attachments before removing parent projects.

Cleanup remains transactional and restricted
to the fixture's randomly generated owner IDs.

This prepares the integration infrastructure
for dataset attachment management.

## 20. Phase 4.7 completion

The Run Configuration application and
REST persistence layers are complete.

Implemented capabilities:

- Persistent configuration application contracts.
- Owner-scoped configuration reads.
- Consistent workspace revision resolution.
- Transactional configuration creation.
- Configuration updates and deletion.
- Configuration optimistic concurrency.
- Project-scoped normalized name uniqueness.
- Maximum 50 configurations per project.
- Stable Python entry-point references.
- Derived entry-point availability.
- Broken reference retention and repair.
- Structured execution parameter persistence.
- Strict HTTP request and response contracts.
- Authenticated configuration REST endpoints.
- CSRF protection.
- Bounded request body reading.
- Standardized HTTP failure responses.
- PostgreSQL concurrency validation.
- Historical restoration acceptance.

Validation introduced during Phase 4.7:

- 37 application contract unit test cases.
- 92 integration-project test cases.

The integration-project cases include
HTTP contract tests that do not require
a running database.

Run configurations remain independent
of workspace source archives.

Configuration persistence does not imply
execution eligibility or runtime availability.

Execution profile authorization, immutable
execution specifications, execution job
persistence and Python sandbox integration
remain subsequent implementation phases.

Deployment-level HTTP transport validation
and final security review remain pending.

Dataset attachment management follows
in Phase 4.8.
