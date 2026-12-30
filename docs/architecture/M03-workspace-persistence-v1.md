
# M03 - Research Workspace Persistence v1.0

## Status

- Phase: 4.1
- Owner: Developer 1
- Module: StrategyRegistry
- Contract: QEC v1.0

## Objective

Replace browser-local research workspace persistence
with authenticated PostgreSQL persistence.

Workspace editing remains independent of execution.

## Architecture

Reuse the existing:

- ASP.NET Core application
- QuantDeskDbContext
- PostgreSQL and EF Core
- Keycloak authentication
- Utilisateur identity
- PlayerOnly authorization policy
- ResourceOwner authorization policy
- CSRF protection
- xUnit testing infrastructure

All research workspace functionality belongs to
M03 StrategyRegistry.

Follow the existing Domain, Application,
Infrastructure and Presentation architecture.

## Domain Model

### ResearchProject

- Id: Guid
- OwnerUserId: Guid
- Name: string
- NormalizedName: string
- Template: ResearchProjectTemplate
- CurrentRevisionId: nullable Guid
- Version: long
- CreatedAtUtc: DateTime
- UpdatedAtUtc: DateTime
- DeletedAtUtc: nullable DateTime

Ownership is immutable.

Project names are unique per owner among active projects.

### WorkspaceRevision

- Id: Guid
- ProjectId: Guid
- RevisionNumber: long
- SourceArchiveId: Guid
- CreatedAtUtc: DateTime

Revisions are immutable.

Current revision references must belong to
the same project.

### SourceArchive

- Id: Guid
- ProjectId: Guid
- FormatVersion: string
- Digest: string
- CompressedSizeBytes: long
- UncompressedSizeBytes: long
- Content: byte[]
- CreatedAtUtc: DateTime

Store compressed source in PostgreSQL bytea.

Generate archives on the backend.

Use SHA-256 integrity verification.

### RunConfiguration

Persist named execution configurations using
stable entry-point file identifiers.

Renaming or moving files must preserve references.

Deleted entry points remain invalid until repaired.

Configuration persistence does not authorize execution.

### DatasetAttachment

Persist versioned dataset reference metadata.

Actual dataset attachment and resolution require
future M01 Market Data authorization.

## Workspace Representation

Preserve:

- Stable file and folder identifiers
- Parent-child relationships
- Nested directories
- Empty directories
- Source file contents

Node identifiers remain strings scoped to a project.

Project and revision identifiers are server-generated
GUIDs.

## Archive Policy

The source archive contains a versioned manifest
and validated source files.

Exclude datasets, execution artifacts, installed
environments and transient editor state.

Enforce QEC-compatible paths, identifiers, digests
and compressed archive limits.

Reject unsafe paths, duplicate nodes, circular
hierarchies and oversized workspaces.

Exact archive quotas and manifest format will
be finalized in Phase 4.5.

## Concurrency

Use explicit long Version concurrency tokens,
consistent with existing domain conventions.

Workspace saves require an expected revision.

Revision creation and current-revision updates
must be transactional.

Stale writes must never overwrite newer source.

Database relationships must prevent cross-project
revision and archive references.

## Authorization

All public workspace endpoints require PlayerOnly.

Resolve ownership using quantdesk_user_id.

All project and nested resource queries must
be scoped to the authenticated owner.

Return 404 for inaccessible resources.

Validate CSRF tokens explicitly for mutations.

Never trust client-provided ownership.

## Project Lifecycle

Creation must atomically establish the initial revision.

Duplication creates an independent project identity.

File and folder identities may be preserved within
the duplicated project's independent scope.

The proposed deletion approach is soft deletion,
with bounded retention and eventual purge.

Retention and future execution-reference protection
must be finalized before enabling deletion.

## Persistence

Use the existing QuantDeskDbContext.

Create module-specific IEntityTypeConfiguration
implementations.

Use snake_case database and column names.

Coordinate migrations with Developer 2.

## Testing

Validate:

- Domain invariants
- Project ownership
- Archive integrity
- Workspace round-trip restoration
- Revision immutability
- Optimistic concurrency
- Cross-player access prevention
- Database constraints
- Transaction rollback
- Persistence across application restarts

Integration tests must use a dedicated test database.

## Implementation Roadmap

- 4.1: Architecture specification
- 4.2: Research workspace domain
- 4.3: EF Core persistence
- 4.4: Project management APIs
- 4.5: Source archives
- 4.6: Immutable revisions
- 4.7: Run configurations
- 4.8: Dataset attachment metadata
- 4.9: Security and concurrency audit
- 4.10: Integration tests and pull request

## Non-Goals

Phase 4 does not implement Python execution,
Rust orchestration, sandbox infrastructure,
frontend synchronization or market data providers.

Frontend persistence integration belongs to Phase 5.

## Open Decisions

- Archive manifest schema
- Unicode name normalization
- Storage quotas
- Revision retention
- Deleted project purge policy
- Final REST request and response contracts
- Dataset authorization interface

Resolve these decisions before implementing
the corresponding production functionality.
## Phase 4.2B - Workspace hierarchy decisions

Workspace source is represented by immutable logical nodes
and validated WorkspaceSnapshot instances.

Node identifiers are case-sensitive opaque ASCII strings.

Filename collision keys use Unicode 16.0.0 full default
case folding, using embedded Unicode C and F mappings.

The pinned CaseFolding.txt file and its license are
stored in the repository.

Filename spelling is preserved. Non-NFC filenames
are rejected rather than silently normalized.

Initial workspace limits:

- Maximum 511 logical nodes.
- Maximum 2 MiB per source file.
- Maximum 32 MiB aggregate source content.
- Maximum 16 relative path segments.
- Maximum 512 UTF-8 bytes per relative path.
- Maximum 128 UTF-8 bytes per path segment.

Archive generation must independently enforce:

- Maximum 512 archive entries.
- Maximum 8 MiB compressed size.
- Maximum 32 MiB expanded size.
- Maximum aggregate compression ratio of 100:1.

Archive overhead and manifest size count toward
the actual archive limits.

Workspace snapshots preserve stable file identities
across renames and moves.

Python entry-point paths are resolved by the backend
from validated stable file identifiers.

Unicode normalization version parity and actual
Windows/Linux filesystem staging remain subject
to later cross-platform verification.
## Phase 4.2C - Source archive domain

SourceArchive represents immutable, project-owned
compressed source bytes.

Each archive records:

- Archive identifier.
- Owning project identifier.
- Archive format version.
- SHA-256 digest.
- Compressed size.
- Expanded size.
- Archive entry count.
- UTC creation timestamp.

The archive owns a defensive copy of its binary content.

Binary content is never exposed through a mutable
public property.

All content retrieval returns an independent copy
after integrity verification.

The SHA-256 digest is calculated from the exact
stored bytes.

The domain enforces aggregate QEC archive limits.

ZIP structure, manifest validation, individual file
limits, actual expanded sizes and safe entry handling
are responsibilities of the archive service in Phase 4.5.

Domain integrity verification is not a substitute
for structural ZIP validation.

Archive persistence will use PostgreSQL bytea with
an explicit EF Core backing-field mapping.

An empty logical workspace still requires a nonempty
manifest-bearing archive.
## Phase 4.2D - Immutable workspace revisions

WorkspaceRevision represents an immutable reference
to project-owned source archive content.

Each revision contains:

- Id.
- ProjectId.
- RevisionNumber.
- SourceArchiveId.
- CreatedAtUtc.

ResearchProject controls revision creation.

The project stores:

- CurrentRevisionId.
- CurrentRevisionNumber.
- Version.

The current revision number starts at zero.

The first committed workspace revision has number one.
Subsequent revisions advance sequentially.

Project Version tracks all aggregate mutations.

CurrentRevisionNumber tracks source revisions only.

Workspace saves require the expected current
revision identifier.

A stale identifier produces a dedicated
WorkspaceRevisionConflictException.

The HTTP layer will translate this exception
into a 409 Conflict response.

All validation must complete before modifying
the project aggregate.

Historical revisions and archives are immutable
through the domain API.

Deleted projects cannot create additional revisions.

Cross-project archive references are rejected.

Database persistence must enforce:

- Unique project and revision number combinations.
- Same-project source archive references.
- Same-project current revision references.
- Consistency between current revision ID and number.
- Optimistic concurrency using the project Version.
- Atomic persistence of archives, revisions and
  current revision pointer updates.

EF Core insertion ordering must accommodate the
project and current-revision relationship.

The application may use multiple SaveChanges calls
inside one database transaction when required.

Domain validation alone does not prevent concurrent
database transactions from racing.

Workspace save conflict behavior will be verified
against real PostgreSQL in subsequent checkpoints.

No-op workspace saves and historical revision
retention policies remain to be finalized.
## Phase 4.2E.1 - Named run configuration domain

RunConfiguration represents a mutable, named
execution preference associated with a research project.

Configurations have independent server-generated GUIDs.

The Phase 5 migration must remap legacy frontend
configuration identifiers, including default-main.

Each configuration contains:

- Id.
- ProjectId.
- Name.
- NormalizedName.
- EntryPointFileId.
- Mode.
- Optional EnvironmentProfileId.
- Optional ResourceProfileId.
- Version.
- CreatedAtUtc.
- UpdatedAtUtc.

Structured parameters are introduced in Phase 4.2E.2.

Configuration names contain 1 to 80 UTF-16 code units.

Display labels use NFC normalization and invariant
lowercase uniqueness keys.

The maximum number of configurations per project is 50.

Database uniqueness and transactional configuration
count enforcement belong to Phase 4.7.

Entry points reference stable workspace file identities.

New or changed entry points must reference an existing
Python file in the applicable workspace snapshot.

Existing broken references may be preserved.

Entry-point validity is derived from the workspace
and is not persisted as a potentially stale flag.

File renames and moves preserve configuration identity
and entry-point references.

Configuration changes advance the configuration Version.

Identical updates do not advance Version.

Deleted projects cannot create or modify configurations.

Configurations cannot be reassigned to another project.

The application layer must load the authenticated
project's actual current workspace snapshot.

Domain validation alone cannot prove that a supplied
workspace snapshot belongs to the project.

All five QEC modes can be represented by the domain.

Runtime mode availability is independently enforced
during execution admission.

Optional environment and resource profile selectors
use QEC-compatible identifiers.

An omitted profile requests the approved runtime default.

Storing a profile selector does not grant permission
to use that profile or its computational resources.

Active configuration selection remains a frontend
preference and is not an execution authorization.

Execution snapshots must copy resolved configuration
intent rather than depend on mutable configuration
records for historical reproducibility.
## Phase 4.2E.2 - Structured execution parameters

Named run configurations persist validated structured
execution parameters through ParametersJson.

Parameters must be a JSON object.

Omitted parameters during creation default to {}.

Omitted parameters during configuration updates
preserve existing values.

An explicit empty object clears stored parameters.

Validation uses the original JSON tokens through
Utf8JsonReader.

Limits:

- 64 KiB original parameter document.
- 64 KiB compact parameter representation.
- Maximum value depth of 16, with root depth zero.
- Maximum 2048 JSON value nodes.
- Maximum 128 properties per object.
- Maximum 128 elements per array.
- Maximum 128 UTF-8 bytes per property name.
- Maximum 8192 UTF-8 bytes per string.
- Maximum 128 characters per numeric token.

Reject duplicate decoded object keys.

Reject malformed JSON and invalid Unicode scalars.

Numeric values must remain within the QEC safe range
of plus or minus 9007199254740991.

Numbers must preserve their decimal meaning through
binary64 shortest round-trip serialization.

Exact decimal coefficients and exponents are compared
without relying on the limited C# decimal type.

Arbitrary parameter strings are preserved without
Unicode normalization or implicit numeric conversion.

The original validated JSON text is retained.

PostgreSQL text storage is proposed instead of jsonb
to preserve original numeric lexemes, escaping and
valid escaped Unicode values such as U+0000.

Parameter changes advance configuration Version.

Invalid updates leave all configuration fields unchanged.

No-op detection currently uses exact JSON text equality.

This validator does not implement execution admission,
QEC canonical submission fingerprints or raw HTTP
request-body validation.

The production HTTP layer must validate original bytes
before lossy DTO binding or numeric conversion.

Full parity between the .NET shortest-round-trip
representation and the Python QEC reference remains
a mandatory production acceptance test.

Stored parameters do not authorize execution or
runtime capabilities.
## Phase 4.2F - Dataset attachment domain

DatasetAttachment represents an immutable,
project-owned dataset selection reference.

Each attachment contains:

- Id.
- ProjectId.
- DatasetId.
- DatasetVersion.
- Alias.
- Format.
- CreatedAtUtc.

Dataset identifiers and versions follow the existing
QEC opaque identifier rules.

Dataset versions must be explicit.

The reserved latest version selector is rejected.

Dataset aliases must match:

[a-z][a-z0-9_]{0,63}

Supported formats:

- csv
- parquet

Dataset aliases must be unique within each project.

An initial maximum of 32 saved attachments per
project is proposed, matching the QEC execution
dataset-count ceiling.

The execution coordinator independently enforces
execution-specific dataset count and byte limits.

Attachments are immutable.

Changing an alias, format or version requires
transactional replacement of the attachment.

Previously accepted executions retain independent
immutable resolved dataset references.

DatasetAttachmentSetRules validates collection
ownership, identifier uniqueness, alias uniqueness
and project attachment count.

The database must enforce project-scoped alias
uniqueness.

Concurrent attachment count enforcement requires
transactional application-layer coordination.

Dataset IDs are opaque references, never URLs
or filesystem paths.

Logical filenames are derived exclusively from
validated aliases and supported formats.

Dataset contents are not included in source archives.

The future runner receives independently authorized
and verified dataset materializations under the
reserved read-only datasets mount.

Project ownership does not establish permission
to access a referenced dataset.

Dataset existence, availability, licensing,
authorization, provenance, digest verification
and materialization belong to M01 and execution
admission.

Saved project attachments do not automatically
become execution inputs.

QEC submissions explicitly select their effective
datasets.

Public dataset attachment functionality remains
disabled until the M01 authorization interface
is available.
## Phase 4.2G - Domain audit

All five principal research persistence entities
have been implemented:

- ResearchProject.
- WorkspaceRevision.
- SourceArchive.
- RunConfiguration.
- DatasetAttachment.

Supporting domain components include:

- Immutable workspace nodes.
- Validated workspace snapshots.
- Portable path rules.
- Pinned Unicode case folding.
- Source archive resource limits.
- QEC numeric validation.
- Structured execution parameter validation.
- Dataset attachment collection validation.
- Run configuration collection validation.

RunConfigurationSetRules enforces:

- Same-project configuration ownership.
- Unique configuration identities.
- Unique normalized configuration names.
- Maximum 50 configurations per project.
- Consistent configuration metadata.

Existing broken entry-point references remain permitted.

Collection validation does not replace transactional
database constraints or concurrency control.

Cross-component domain regression tests verify:

- Complete research workspace construction.
- Source revision and archive relationships.
- Stable entry-point identity across source changes.
- Preservation of broken run configurations.
- Independent dataset replacement.
- Rejection of stale workspace saves.
- Rejection of mutations on deleted projects.

The domain does not establish authorization to
execute code or access market datasets.

Production acceptance requirements remain:

- Database-enforced same-project relationships.
- Transactional initial revision creation.
- Optimistic concurrency.
- Archive structure and manifest validation.
- Transactional collection limits.
- Owner-scoped HTTP authorization.
- Dataset authorization.
- Revision retention and storage quotas.
- Stable node identity handling across revisions.
- Cross-platform Unicode normalization verification.
- Production QEC wire-policy parity.
- Canonical submission fingerprint implementation.

The domain audit is complete after successful local
regression tests.

This does not represent production security approval.
## Phase 4.3A - ResearchProject persistence mapping

ResearchProject is mapped using an explicit
IEntityTypeConfiguration implementation.

The relational table is research_projects.

The existing internal Utilisateur identity is
referenced by owner_user_id.

Owner deletion uses restrictive foreign key behavior.

Project identifiers are assigned by the domain.

Template values are persisted as strings.

Version is an explicit EF Core optimistic
concurrency token.

UTC timestamps use PostgreSQL timestamp with time zone.

The normalized_name column uses deterministic
PostgreSQL C collation.

Active project names are unique per owner through
a partial unique index:

(owner_user_id, normalized_name)
WHERE deleted_at_utc IS NULL

Soft-deleted projects do not reserve names.

An additional filtered index supports owner-scoped
project listing ordered by recent activity.

Database check constraints protect identifiers,
template values, timestamps, revision pointer state
and nonnegative version counters.

Computed domain properties are not persisted.

No implicit global query filter is introduced.

Application services must explicitly enforce ownership
and exclude deleted projects from ordinary access.

The current revision composite foreign key is
introduced alongside WorkspaceRevision in Phase 4.3B.

Production DbContext registration and migration
generation are deferred until all five entity
configurations are complete.

Mapping tests use the Npgsql provider without
connecting to a database.

Actual database constraint enforcement is verified
during PostgreSQL integration testing.
## Phase 4.3B - Source archive and revision persistence

SourceArchive is mapped to source_archives.

WorkspaceRevision is mapped to workspace_revisions.

Both use explicit IEntityTypeConfiguration mappings.

Archive and revision identifiers are assigned
by the domain.

Source archive binary content is persisted in
PostgreSQL bytea using the private _content field.

The binary field is not exposed through a
public mutable domain property.

Archive database constraints enforce:

- Nonempty identifiers.
- Supported archive format version.
- SHA-256 digest representation.
- Compressed and expanded size bounds.
- Archive entry-count bounds.
- Aggregate compression-ratio bounds.
- Equality between actual binary length and
  recorded compressed size.

Digest content verification remains an
application and domain responsibility.

Actual ZIP and manifest validation remains
a responsibility of the archive service.

SourceArchive defines an alternate key:

(ProjectId, Id)

WorkspaceRevision references SourceArchive through:

(ProjectId, SourceArchiveId)

This prevents cross-project archive references.

WorkspaceRevision defines a unique index on:

(ProjectId, RevisionNumber)

WorkspaceRevision also defines an alternate key:

(ProjectId, Id, RevisionNumber)

ResearchProject references its current revision
through:

(Id, CurrentRevisionId, CurrentRevisionNumber)

The referenced principal key is:

(ProjectId, Id, RevisionNumber)

This ensures that the current revision belongs
to the project and matches its declared number.

The current revision relationship is optional
during initial project construction.

Project, archive and revision relationships
use restrictive foreign key deletion behavior.

Multiple revisions may reference the same
immutable archive within a project.

Archive digest indexes are intentionally
nonunique and project-scoped.

Archive deduplication is not yet implemented.

Initial project creation and subsequent workspace
saves require atomic database transactions.

The circular project/current-revision dependency
must be handled using valid insertion ordering.

Multiple SaveChanges operations may be used
within one database transaction.

Database foreign keys must never be disabled
to accommodate application insertion ordering.

Mapping tests verify combined model construction,
composite keys, column types, check constraints
and PostgreSQL SQL generation.

Mapping tests do not connect to a live database.

Historical immutability through the application
write path remains mandatory.

Restrictive foreign keys do not prohibit all
direct SQL updates or explicit deletions.

Actual database behavior, rollback and concurrency
are verified in later integration checkpoints.
## Phase 4.3C - Run configuration and dataset persistence

RunConfiguration is mapped to run_configurations.

DatasetAttachment is mapped to dataset_attachments.

Both entities use explicit EF Core configurations
and required research project foreign keys.

Identifiers are assigned by the domain.

Project deletion uses restrictive foreign key behavior.

Run configuration names are unique within a project
through the normalized name index.

The database enforces uniqueness on:

(ProjectId, NormalizedName)

Stable entry-point identifiers are persisted as
opaque strings without relational file foreign keys.

Multiple configurations may reference the same
workspace file identifier.

Missing entry-point references remain representable.

Execution modes are persisted as enum names.

Optional environment and resource profile selectors
remain nullable opaque identifiers.

Profile storage does not authorize execution.

Run configuration Version is an explicit optimistic
concurrency token.

ParametersJson is persisted as PostgreSQL text.

The database enforces the original parameter
document byte limit.

Full JSON syntax, Unicode, duplicate key, numeric
and structural validation remains an application
and domain responsibility.

No implicit conversion to jsonb is performed.

Dataset attachments use explicit immutable
dataset identifiers and versions.

The reserved latest version selector is rejected.

Dataset formats are persisted as Csv and Parquet.

Public QEC serialization uses csv and parquet.

Dataset aliases are unique within their project.

The database enforces uniqueness on:

(ProjectId, Alias)

Multiple aliases may reference the same dataset version.

Dataset references do not establish data authorization.

No market data catalog foreign key is introduced
before the M01 data infrastructure is available.

Attachment replacement requires transactional
application-layer coordination.

Dataset attachment immutability is enforced through
the domain and supported application write paths.

Collection limits remain:

- 50 run configurations per project.
- 32 dataset attachments per project.

Collection limits require transactional enforcement
and cannot be guaranteed by ordinary row-level
check constraints.

All five research entity configurations are tested
together using an isolated Npgsql EF Core model.

Combined mapping tests verify foreign keys,
indexes, check constraints, enum conversions,
column types and generated PostgreSQL SQL.

The shared production DbContext is registered
in Phase 4.3D.

Actual database constraint enforcement is verified
in Phase 4.3F.
## Phase 4.3D - Shared persistence integration

All five StrategyRegistry entities are registered
in the existing QuantDeskDbContext.

The existing Npgsql provider and PostgreSQL database
infrastructure are reused.

No separate research DbContext or database service
is introduced.

Registered DbSets:

- ResearchProjects.
- SourceArchives.
- WorkspaceRevisions.
- RunConfigurations.
- DatasetAttachments.

All five mappings are registered explicitly.

Existing identity, player profile, trading account,
portfolio, position, reservation and settlement
mappings remain unchanged.

ResearchDbContextRegistrationTests verify the actual
shared application EF Core model.

Tests cover:

- Research entity registration.
- Existing entity registration.
- Internal user ownership relationships.
- Composite current revision foreign keys.
- Composite archive foreign keys.
- Private archive bytea storage.
- Research concurrency tokens.
- Existing identity and trading concurrency tokens.
- Research unique indexes.
- Restrictive research foreign keys.
- Absence of unintended shadow properties.
- Combined PostgreSQL schema generation.

The ResearchWorkspacePersistence migration
introduces five research tables.

Migration generation follows synchronization
with the current shared repository migration history.

Generated migration SQL must be reviewed before
database application.

Existing nonresearch tables must not be modified
by this migration without an explicit reason.

Database constraints must not be disabled.

The migration is first applied to a dedicated
PostgreSQL test database.

No existing development database is modified
during this checkpoint.

Actual migration application, rollback, persistence,
concurrency and constraint behavior remain subject
to PostgreSQL integration testing.
## Phase 4.3E - Dedicated PostgreSQL test database

The dedicated M03 PostgreSQL database is:

quantdesk_m03_test

The database uses the existing local PostgreSQL
Docker service and qd_app application role.

The environment variable is:

QD_M03_TEST_CONNECTION_STRING

Connection credentials are never committed.

All eight migrations were successfully applied,
including:

20261130224959_ResearchWorkspacePersistence

The database contains fourteen expected tables.

Generated migration SQL was reviewed and introduces
only the intended five research tables and related
constraints and indexes.

Repeated migration application correctly performs
no additional migrations.

The main development database remains unchanged.

## Phase 4.3F.1 - PostgreSQL persistence integration

M03PostgreSqlTestDatabase provides a dedicated
integration test database connection factory.

The helper validates the configured database name,
local hostname, actual connected database name
and absence of pending migrations.

No destructive schema reset or automatic migration
application is performed by the test helper.

Research persistence integration tests cover:

- Project persistence and materialization.
- Internal user ownership.
- Complete five-entity persistence.
- Private binary archive materialization.
- Exact archive content and digest preservation.
- Composite current revision relationships.
- Exact structured parameter JSON preservation.
- Dataset reference persistence.
- Transaction rollback.
- Soft-deleted project name reuse.
- Historical archive preservation.

Tests execute inside isolated transactions.

Test data is rolled back rather than removed
using destructive database cleanup operations.

The archive test builder is synthetic and is not
the production archive manifest implementation.

Database rejection tests, committed persistence,
concurrent updates and migration rollback remain
subject to subsequent integration checkpoints.
PostgreSQL 18 reports restrictive foreign key
deletion violations using SQLSTATE 23001
(restrict_violation).

Invalid dependent foreign key references continue
to use SQLSTATE 23503.

Integration tests explicitly distinguish these cases.

The supported database version is PostgreSQL 18.
### Deferred technical debt

The existing 17 xUnit2031 analyzer warnings
are intentionally retained for later cleanup.

These warnings concern assertion syntax and
do not invalidate the passing test results.

No global analyzer suppression is introduced.

Migration lifecycle verification uses generated
SQL scripts against the explicitly named
quantdesk_m03_migration_test database.

A database identity guard prevents accidental
execution against another database.
## Phase 4.4A - Research project application contracts

The StrategyRegistry application layer follows
the existing QuantDesk module organization.

Application contracts are located in:

Application/Contracts

Application abstractions are located in:

Application/Abstractions

ResearchProjectSnapshot is an immutable
application-level read model.

It excludes internal ownership information,
normalized names and source archive content.

The snapshot is separate from the public HTTP
serialization contract.

IResearchProjectService exposes:

- ListOwnedAsync.
- GetOwnedAsync.
- CreateOwnedAsync.
- RenameOwnedAsync.
- DeleteOwnedAsync.

All operations explicitly require the trusted
internal QuantDesk owner identifier.

Ownership is never supplied by browser request
payloads.

Inaccessible, deleted and nonexistent projects
must not be distinguishable by public responses.

Project rename and deletion require an explicit
expected project version.

Application-level expected version checks and
database concurrency tokens provide separate
optimistic concurrency safeguards.

Project commands return typed outcomes:

- Success.
- InvalidInput.
- NotFound.
- NameConflict.
- VersionConflict.

Failure results contain no project snapshot.

Infrastructure failures and cancellation are
not ordinary business outcomes.

HTTP response mapping belongs to the API layer.

Project listing uses bounded offset pagination.

The default page size is 50.

The maximum page size is 100.

The intended ordering is UpdatedAtUtc descending,
with the project identifier as a deterministic
tie-breaker.

Only active projects owned by the authenticated
internal user are returned.

Project creation does not generate a source
archive or initial workspace revision at this stage.

Template materialization and transactional initial
workspace creation are implemented separately.

The application service implementation,
authentication binding and HTTP endpoints
remain subsequent checkpoints.
## Phase 4.4B - Research project application service

ResearchProjectService implements
IResearchProjectService using the existing
QuantDeskDbContext.

The implementation resides in StrategyRegistry
Infrastructure/Persistence.

No additional database context, repository layer
or database migration is introduced.

All project queries explicitly restrict access
to the trusted internal owner identifier.

Normal project operations exclude soft-deleted
projects.

Project listing uses bounded offset pagination
ordered by UpdatedAtUtc descending and Id ascending.

One additional record is retrieved to determine
whether another page exists.

Read operations use no-tracking queries.

Project creation validates the requested name
and template through existing domain rules.

Project ownership is not supplied by request
payloads.

Rename and deletion require matching expected
project versions.

The existing EF Core concurrency token protects
against competing database writes.

Duplicate active project names are enforced by
the PostgreSQL partial unique index.

Only the exact active project name uniqueness
violation is translated into NameConflict.

EF Core concurrency failures are translated
into VersionConflict.

Failed project mutations are detached from
the EF Core change tracker.

Unexpected infrastructure failures are propagated.

Cancellation tokens are forwarded to database
operations.

Project deletion uses the domain soft-delete
operation and preserves historical records.

Identical rename operations preserve the
existing project version.

Timestamps are obtained through TimeProvider.

New timestamps are aligned to PostgreSQL
microsecond precision.

Backward clock adjustments do not regress the
project lifecycle timestamp.

The service is intended for scoped use with the
existing scoped application DbContext.

The DbContext must not contain unrelated pending
writes when executing a standalone project command.

M03ResearchProjectServiceTests cover thirteen
database-backed application scenarios.

Service integration tests use the dedicated M03
database and rollback-based test isolation.

HTTP serialization, authentication binding,
CSRF enforcement and dependency injection
remain Phase 4.4C responsibilities.

Production project template materialization
and initial workspace archive creation remain
future workspace service responsibilities.
## Phase 4.4C - Authenticated research project REST API

ResearchProjectEndpoints exposes five project
management endpoints under:

/api/research/projects

Supported operations:

- GET collection.
- POST creation.
- GET individual project.
- PATCH project rename.
- DELETE soft deletion.

All endpoints require the existing PlayerOnly
authorization policy.

The authenticated quantdesk_user_id claim supplies
the trusted internal project owner identifier.

POST, PATCH and DELETE explicitly validate CSRF
using the existing IAntiforgery infrastructure.

No new authentication mechanism is introduced.

Public HTTP contracts are separate from the
internal application contracts.

Public template values are:

- blank
- momentum
- options

Unknown JSON properties are rejected for project
creation and rename request bodies.

Browser requests cannot assign project ownership.

Rename requires an explicitly supplied
expectedVersion JSON property.

Delete requires an explicitly supplied
expectedVersion query parameter.

Project version conflicts return HTTP 409.

Duplicate active project names return HTTP 409.

Valid requests for nonexistent, foreign-owned and
soft-deleted projects return identical HTTP 404
project-not-found responses.

Project responses exclude internal owner IDs,
normalized names, deleted timestamps and
source archive content.

Successful endpoint handler responses use
Cache-Control: no-store.

Application errors use stable public error codes.

Framework-level JSON and parameter binding errors
may use the framework response format.

IResearchProjectService is registered as a
scoped dependency.

TimeProvider.System is registered without
overwriting an existing clock registration.

The existing QuantDeskDbContext is reused.

No database migration is required.

Project creation currently persists metadata only.

HTTP authorization, CSRF enforcement, JSON binding
and dependency injection are subject to
Phase 4.4D integration testing.
### Request binding error handling

RouteHandlerOptions.ThrowOnBadRequest is explicitly
disabled to ensure consistent client error responses
for invalid minimal API request binding.

Malformed JSON and invalid parameter types return
HTTP 400 instead of entering the global exception
handler as unexpected server failures.

Production authentication, authorization,
antiforgery and exception handling remain active.

Framework-generated binding errors are not required
to use the research-specific error envelope.
## Phase 4.5A - Production source archive writer

ISourceArchiveWriter defines the application
abstraction for creating immutable source archives.

ZipSourceArchiveWriter implements the archive
construction process using System.IO.Compression.

Source archives use ZIP format version 1.0.

The ZIP contains:

- One manifest.json entry.
- Source file entries under source/.
- Explicit directory entries for workspace folders.

The source/ root prefix is implicit and does not
consume an additional ZIP entry.

The manifest stores stable node identifiers,
parent identifiers, node names and node kinds.

File contents are stored in separate ZIP entries.

Workspace paths are derived from the validated
workspace tree.

The manifest does not contain ownership,
database identity or execution configuration.

Source text uses strict UTF-8 without BOM.

Source line endings are preserved exactly.

Manifest nodes and source entries use deterministic
ordinal workspace path ordering.

ZIP entries use a fixed timestamp and explicitly
controlled external attributes.

Identical workspaces produce identical archive
bytes under the tested runtime.

Cross-runtime and cross-platform reproducibility
remain subsequent verification requirements.

Existing domain workspace limits are reused.

The manifest introduces an additional 1 MiB limit.

Expanded archive size includes manifest bytes.

Directory entries count towards the entry limit
but contain no source bytes.

The writer prefers compressed ZIP entries.

If the overall compression ratio exceeds the
permitted maximum, a deterministic subset of
entries is stored without compression.

The final archive is validated again against
compressed size and compression ratio limits.

SourceArchive owns the immutable binary content,
SHA-256 digest and associated metadata.

The writer does not access PostgreSQL,
the filesystem, Docker or execution workers.

Nine unit tests cover the archive writer.

No database migration is introduced.

The archive reader, strict ZIP validation,
malicious archive rejection and workspace
reconstruction remain subsequent checkpoints.

The writer is not yet connected to production
project creation or workspace save endpoints.
## Phase 4.5B - Source archive reader

ISourceArchiveReader defines the application
abstraction for workspace reconstruction.

ZipSourceArchiveReader implements logical
workspace archive decoding.

The reader consumes a SourceArchive entity
rather than an external ZIP upload or path.

Archive metadata and SHA-256 integrity
are verified before ZIP reconstruction.

The ZIP entry count and declared expanded
size must match the stored archive metadata.

Duplicate entry names are rejected.

Nonzero ZIP external attributes are rejected
under the current internal archive profile.

Exactly one manifest.json entry is required.

Manifest parsing rejects unknown, duplicate
and missing JSON properties.

Only format version 1.0 is supported.

The manifest must contain valid file
and folder node declarations.

A workspace skeleton is reconstructed
before source file contents are decoded.

The skeleton reuses existing workspace
domain rules for node identifiers,
relationships, names and path validation.

Expected ZIP paths are derived exclusively
from the validated workspace tree.

Missing and undeclared ZIP entries are rejected.

Directory entries must contain no source bytes.

ZIP entry reads are bounded by the applicable
manifest and source file limits.

Declared entry lengths are checked against
the observed decompressed content.

Source files are decoded using strict UTF-8.

Stable node identifiers, Unicode content,
line endings, empty folders and empty files
are preserved.

The reconstructed workspace is validated
again through WorkspaceSnapshot.Create.

Archive validation failures use
InvalidDataException.

The reader performs no filesystem extraction,
database writes or execution.

Seventeen new unit test cases cover workspace
reconstruction and malformed logical archives.

Same-runtime read/write archive reproducibility
is covered by a round-trip test.

Lower-level ZIP structural validation,
independent CRC verification, adversarial
resource boundaries and cross-platform
compatibility remain subsequent requirements.

The archive reader and writer are not yet
connected to workspace HTTP endpoints.
## Phase 4.5C.1 - ZIP binary structure and CRC integrity

ZipSourceArchiveStructure implements independent
binary validation of the internal QuantDesk ZIP
archive profile.

Binary validation occurs before constructing the
System.IO.Compression.ZipArchive reader.

QuantDesk supports stored and Deflate entries.

UTF-8 filenames are supported.

Unflagged filenames must contain only ASCII.

The internal archive profile rejects:

- ZIP64 structures.
- Multi-volume archives.
- Encryption.
- Data descriptors.
- Unsupported compression methods.
- Extra header fields.
- Entry and archive comments.
- Nonzero external attributes.
- Invalid UTF-8 filenames.
- Duplicate entry names.
- Overlapping local records.
- Unexpected prefixes, gaps and trailing bytes.
- Inconsistent local and central header fields.

The end-of-central-directory record must occupy
the final 22 bytes of the archive.

Central directory records must be bounded and
consistent with the stored entry count.

Local records must be contiguous and follow
central directory ordering.

Local and central filenames, extraction versions,
flags, methods, timestamps, sizes and CRC fields
must agree.

Every decompressed entry is independently
verified against its CRC32 checksum.

CRC32 is calculated using the standard reflected
CRC32 polynomial 0xEDB88320.

CRC verification applies to manifest entries,
source files and empty directories.

SHA-256 verification remains mandatory and
serves a separate archive integrity purpose.

Twenty-two new unit test cases cover structural
validation and binary corruption rejection.

Malformed archive tests recompute SHA-256 to
ensure rejection does not depend solely on
the archive digest.

The archive codec remains an internal storage
format rather than a general-purpose ZIP importer.

Adversarial workspace paths, resource boundaries,
cross-platform compatibility and complete
worker-side staging validation remain subsequent
acceptance requirements.

The validator does not extract files, access
PostgreSQL or execute user source code.

No database migration or external dependency
is introduced.
## Phase 4.5C.2 - Adversarial archive security tests

ZipSourceArchiveSecurityTests introduces
33 adversarial and boundary test cases.

Malformed test archives are independently
constructed instead of using the production
archive writer.

Malformed archives retain valid SHA-256 digests
to exercise structural and domain validation.

Coverage includes:

- Workspace path traversal.
- Absolute and platform-specific paths.
- Reserved device filenames.
- Invalid trailing filename characters.
- Exact manifest-to-ZIP path matching.
- Case-insensitive path collisions.
- Full Unicode case-folding collisions.
- Unicode normalization collisions.
- Duplicate workspace node identifiers.
- Missing parent references.
- File nodes used as parents.
- Circular folder relationships.
- Excessive workspace path depth.

Resource-boundary coverage includes:

- Exact maximum manifest size.
- Oversized manifest rejection.
- Exact maximum source file size.
- Oversized source file rejection.
- Maximum workspace node count.
- Excessive physical ZIP entry count.
- Exact maximum expanded archive size.
- Oversized expanded archive rejection.
- Expanded size including manifest overhead.
- Oversized compressed archive rejection.
- Highly compressible source reconstruction.

All archive resource limits must be satisfied
simultaneously.

A logically valid workspace may exceed the
physical archive storage limits.

Expanded archive size includes the manifest.

Boundary tests construct inconsistent stored
metadata where necessary to exercise reader
validation independently of domain metadata
constraints.

The archive codec does not extract files onto
the host filesystem.

No database schema change or external
dependency is introduced.

The archive test suite contains 81 test cases.

Cross-platform verification and final archive
format acceptance remain Phase 4.5D.

Worker-side archive staging and extraction
security remain separate runtime requirements.
## Phase 4.5D - Source archive portability

ZipSourceArchiveCompatibilityTests introduces
two reference workspace test cases.

The portable fixture covers nested workspace
structure, stable node identifiers, Unicode
filenames, Unicode source content, empty files,
empty directories and original line endings.

The compressible fixture covers highly
compressible source content.

Both fixtures support opt-in export through:

QD_ARCHIVE_FIXTURE_OUTPUT

Both fixtures support opt-in import through:

QD_ARCHIVE_FIXTURE_INPUT

Normal unit tests remain self-contained and do
not generate repository files.

Windows reference archives are independently
read by the Linux .NET test application.

Linux reference archives are independently
read by the Windows .NET test application.

The Linux test environment uses Docker and
a clean snapshot of committed source code.

An independent Python standard-library verifier
checks reference archive metadata, SHA-256,
CRC32, manifest content, entry names, source bytes
and resource limits.

The shared reference corpus is located at:

tests/contracts/fixtures/source-archives/v1

Logical workspace equivalence is mandatory
across supported runtimes.

Same-runtime deterministic generation is
mandatory.

Cross-runtime byte equivalence is measured
but is not required.

The archive codec contains 83 unit test cases.

The source archive format remains an internal
QuantDesk storage format.

Rust worker interoperability and secure
sandbox staging require separate validation.

The archive reader and writer are ready for
transactional workspace service integration
after successful acceptance testing.
## Phase 4.6A - Workspace application contracts

IResearchWorkspaceService defines owner-scoped
workspace loading and saving operations.

Workspace application contracts remain separate
from public HTTP serialization contracts.

SaveResearchWorkspaceRequest contains:

- ExpectedRevisionId.
- A validated WorkspaceSnapshot.

A null expected revision represents an initial
save against a project without a current revision.

An empty GUID is invalid.

ResearchWorkspaceRevisionSnapshot exposes
immutable revision and source archive metadata.

ResearchWorkspaceSnapshot combines project
metadata, logical workspace contents and
the current revision when one exists.

A project without a saved revision exposes
an empty workspace and null revision metadata.

A saved empty workspace retains its revision
and manifest-only source archive.

Workspace contracts reject inconsistent
project and revision associations.

Deleted projects cannot expose active
workspace snapshots.

ResearchWorkspaceSaveReceipt returns project
and revision metadata without repeating
the entire source workspace.

The receipt distinguishes newly created
revisions from unchanged workspace saves.

The proposed save policy preserves the current
revision when the logical workspace is unchanged.

Expected revision validation must occur
before unchanged-workspace detection.

Logical workspace equality must consider
stable node identifiers, parent relationships,
names, kinds and exact source content.

Compressed archive equality alone is
insufficient for cross-runtime logical equality.

Workspace save outcomes include:

- Success.
- InvalidInput.
- NotFound.
- RevisionConflict.
- VersionConflict.
- ArchiveLimitExceeded.

Failure results expose no save receipt.

Unexpected infrastructure failures,
stored archive corruption and cancellation
remain exceptional outcomes.

Ownership is provided through the trusted
internal authenticated user identifier.

Project aggregate version and workspace
revision identity remain distinct concepts.

Nineteen unit test cases validate the
workspace application contracts.

No database migration or HTTP endpoint
is introduced in this checkpoint.

Owner-scoped loading, transactional saving,
revision history and template materialization
remain subsequent implementation requirements.
## Phase 4.6B - Owner-scoped workspace loading

ResearchWorkspaceService implements the workspace
loading operation defined by IResearchWorkspaceService.

Loading uses the existing QuantDeskDbContext and
ISourceArchiveReader abstraction.

The trusted internal owner identifier is mandatory.

Project queries require matching ownership,
project identity and active project state.

Foreign-owned, nonexistent and soft-deleted
projects return null.

Ownership is established before querying workspace
revisions or retrieving source archive bytes.

A metadata-only project with no current revision
returns an empty WorkspaceSnapshot and null
revision metadata.

A saved empty workspace retains its immutable
workspace revision and source archive.

The current revision is resolved using project
identity, revision identity and revision number.

Archive queries require matching project identity
and source archive identity.

All loading queries use AsNoTracking.

The production archive reader reconstructs source
content and applies all existing ZIP, SHA-256,
CRC32, manifest and workspace validation rules.

Missing referenced records and invalid archive
contents represent integrity failures.

Stored archive corruption must not be interpreted
as an empty workspace or ordinary not-found result.

The load operation returns the immutable revision
identified by its initial authorized project read.

A concurrent save may advance the current revision
without invalidating the previously read immutable
revision and source archive.

This behavior depends on retention of historical
revisions and archives.

Cancellation is propagated.

Loading does not modify persisted project state.

Eleven PostgreSQL integration test cases validate
the workspace loading operation.

The tests use the dedicated quantdesk_m03_test
database and transaction-scoped fixture data.

Test transactions are rolled back.

Transactional saving remains unimplemented
until Phase 4.6C.

ResearchWorkspaceService is not yet registered
for production HTTP endpoint consumption.

No database migration or external dependency
is introduced.
## Phase 4.6C - Transactional workspace saving

ResearchWorkspaceService implements both loading
and saving using the existing workspace contracts.

The service depends on:

- QuantDeskDbContext.
- ISourceArchiveReader.
- ISourceArchiveWriter.
- TimeProvider.

Workspace saves require a trusted owner identifier.

The service verifies ownership and active project
state before accessing source archive contents.

Expected revision validation occurs before
unchanged-workspace detection.

The first workspace save creates an immutable
revision, including for empty workspaces.

Subsequent identical logical workspaces do not
generate additional revisions or archives.

Logical equality compares node identifiers,
parent identifiers, names, node kinds and exact
source contents independently of node ordering.

Candidate archives are generated before opening
the write transaction.

The project state is checked again before writes.

The service owns an independent transaction and
rejects existing explicit transactions or pending
DbContext changes.

The transaction inserts:

1. Immutable source archive.
2. Immutable workspace revision.
3. Updated project revision pointer and version.

The project update uses an explicit conditional
ExecuteUpdateAsync operation.

The update requires matching project identity,
owner identity, active status, original project
version and expected workspace revision.

A failed conditional update rolls back the
candidate archive and revision.

The unique project revision number constraint
protects against competing revision creation.

Only the specific revision uniqueness conflict
is translated into a revision conflict result.

Unexpected infrastructure exceptions propagate.

Stored archive corruption remains an integrity
failure rather than a normal save rejection.

The production writer's archive limit failures
are translated into ArchiveLimitExceeded.

Project mutation timestamps use UTC and
PostgreSQL-compatible microsecond precision.

Seventeen PostgreSQL integration test cases
validate transactional workspace saving.

Committed test fixture data is cleaned up using
fixture-specific project and owner identifiers.

A test-only SaveChangesInterceptor verifies
rollback following a failure after archive insertion.

The workspace service is not yet exposed through
production HTTP endpoints.

True simultaneous save requests, additional
transaction failure scenarios and cancellation
during persistence remain subsequent validation
requirements.

No migration or external dependency is introduced.
## Phase 4.6D - Workspace revision history

IResearchWorkspaceHistoryService defines separate
owner-scoped revision history operations.

ResearchWorkspaceHistoryService implements
paginated history listing and historical
workspace reconstruction.

The trusted internal owner identifier is
required for both operations.

Only active projects owned by the requesting
user are accessible.

Foreign-owned, nonexistent and soft-deleted
projects return null.

History listing uses explicit metadata
projection without retrieving source archive
binary contents.

Revision metadata is ordered by descending
revision number.

Cursor-based pagination uses an exclusive
beforeRevisionNumber boundary.

Default page size is 50.

Maximum page size is 100.

The query retrieves one additional record
to determine whether another page exists.

Newly created revisions do not shift existing
exclusive cursor boundaries.

Each operation observes the current revision
boundary from its initial authorized project read.

Historical revision retrieval requires matching
project identity and revision identity.

Source archive retrieval additionally requires
matching archive identity and project identity.

HistoricalResearchWorkspaceSnapshot separates
historical workspace contents from the current
project revision snapshot contract.

Historical workspace reconstruction uses the
existing validated source archive reader.

Archive corruption propagates as an integrity
failure.

Metadata listing does not establish archive
binary integrity.

All history operations are read-only and use
AsNoTracking queries.

Historical revisions and source archives are
not modified by history access.

Future restoration will create a new revision
using the existing revision-aware save operation.

Seventeen PostgreSQL integration test cases
validate revision history behavior.

Test data is isolated using rollback
transactions in quantdesk_m03_test.

Production HTTP endpoints and dependency
injection registration remain subsequent work.

Long-term history retention and aggregate
project storage quotas remain open decisions.

No database migration or external dependency
is introduced.
## Phase 4.6F.2 - Workspace save REST endpoint

The complete logical research workspace can be
persisted through the authenticated endpoint:

PUT /api/research/projects/{projectId}/workspace

The request contains:

- Explicit expectedRevisionId.
- Complete logical workspace snapshot.
- Stable workspace node identifiers.
- Parent-folder relationships.
- File and folder names.
- Explicit node kinds.
- Exact source file contents.

A null expectedRevisionId is permitted for
previously unsaved legacy projects.

Omitting expectedRevisionId is invalid.

The HTTP layer applies strict JSON validation.

Unknown properties, duplicate properties,
missing required fields and incorrect property
casing are rejected.

The existing workspace domain model validates
node identities, names, hierarchy, paths,
content and workspace quotas.

The endpoint delegates persistence to
IResearchWorkspaceService.

The endpoint enforces PlayerOnly authorization,
a valid internal player identity and CSRF protection.

The request body is limited to 64 MiB.

The HTTP payload limit is independent of the
existing domain and source archive limits.

Unsupported media types return HTTP 415.

Invalid workspace requests return HTTP 400.

Inaccessible projects return HTTP 404.

Stale revision identifiers and concurrent
project modifications return HTTP 409.

Transport and compressed archive size failures
return HTTP 413.

Successful saves return HTTP 200 with:

- Authoritative project metadata.
- Saved revision metadata.
- createdNewRevision indicator.

Successful save responses do not echo the
complete workspace contents.

Identical workspace saves do not create
redundant archives or revisions.

Blueprint provenance remains unchanged
during workspace modifications.

Users may freely modify or remove generated
blueprint files and folders.

An empty workspace remains a valid
manifest-only source archive.

Persistence remains atomic across the project,
source archive and immutable revision.

Nineteen HTTP integration test cases validate
workspace saving, validation, source fidelity,
optimistic concurrency, authorization, CSRF,
ownership, request limits and no-op behavior.

No new database migration or external
dependency is introduced.

Deployment-specific request-size configuration
and simultaneous transaction races remain
subject to final integration validation.
## Phase 4.6G.1 - Concurrent creation and workspace saves

Concurrent persistence operations are validated
against the dedicated PostgreSQL test database.

Each competing operation uses an independent
EF Core database context.

A test-only SaveChangesInterceptor coordinates
two transactions at their first persistence call.

Both transactions must be open before the
synchronization gate releases either operation.

Synchronization uses bounded asynchronous waiting.

Concurrent project creation validates:

- Owner-scoped active project name uniqueness.
- Exactly one successful same-owner creation.
- Name conflict translation for the losing creation.
- Independent creation for different owners.

Concurrent workspace saving validates:

- Competing saves against an existing revision.
- Competing initial saves of an unsaved legacy project.
- Exactly one committed new workspace revision.
- Conflict translation for the losing transaction.
- Preservation of original blueprint provenance.
- Preservation of existing historical revisions.

Independent verification contexts inspect the
committed project, archive and revision graph.

Revision numbering remains contiguous.

The current revision pointer identifies the
latest committed revision.

Every committed revision has a valid source archive.

No unreferenced source archives remain within
the tested projects after competing operations.

Archive digest integrity and structural
readability are verified.

Four concurrent integration test cases are added.

Repeated execution exercises different possible
transaction scheduling outcomes.

No production synchronization mechanism,
database migration or dependency is introduced.
## Phase 4.6G.2 - Concurrent workspace and metadata mutations

Concurrent workspace saves and project metadata
mutations are validated against PostgreSQL.

Four deterministic concurrency scenarios are tested:

- Rename commits before workspace save.
- Workspace save commits before rename.
- Soft deletion commits before workspace save.
- Workspace save commits before soft deletion.

A test-only SaveChangesInterceptor pauses the first
operation before its initial persistence call.

The competing operation commits before the
paused operation is released.

Independent database contexts prevent shared
EF Core tracking state between operations.

The existing project concurrency version
protects both metadata and workspace mutations.

A stale operation cannot silently overwrite
a newer project version.

When a metadata mutation wins, the workspace
save returns a version conflict and rolls back
its candidate source archive and revision.

When a workspace save wins, the stale metadata
mutation returns a version conflict.

Exactly one competing operation advances
the project concurrency version.

Independent verification confirms:

- Correct project name.
- Correct deletion status.
- Correct current revision pointer.
- Exact committed source contents.
- Immutable original workspace revision.
- Valid source archive integrity.
- Absence of unreferenced archives.
- Unchanged blueprint provenance.

Soft deletion preserves persisted research
history while removing owner access to it.

Synchronization uses bounded asynchronous
waiting and guaranteed gate release.

Four integration test cases are introduced.

No production locking mechanism, database
migration or external dependency is introduced.

## Phase 4.6G.3 - No-op concurrency, cancellation and restoration

Concurrent unchanged workspace saves are validated
using independent PostgreSQL database contexts.

Test-only command interceptors synchronize the
final project-state revalidation queries.

Two unchanged saves can complete successfully
without creating redundant revisions.

Changed and unchanged saves are tested in both
deterministic completion orderings.

An unchanged save may succeed while its expected
workspace revision remains current.

When a changed workspace commits before the
unchanged operation's final state revalidation,
the unchanged operation reports a conflict.

Only the modified workspace produces a new
source archive and workspace revision.

Transaction cancellation is injected after
a successful source archive persistence call
inside an uncommitted transaction.

Cancellation must roll back the candidate
source archive and preserve the original
project and workspace revision.

A subsequent valid save must succeed normally.

Historical restoration is validated using
the production REST endpoints.

Restoration retrieves historical workspace
contents and submits them through the existing
workspace PUT endpoint using the current
expected revision identifier.

Restoring different historical contents creates
a new immutable revision.

Historical revision identifiers and source
contents remain unchanged.

Repeating an identical restoration with the
current expected revision is a no-op.

Revision numbering remains contiguous.

Blueprint provenance remains unchanged.

Independent verification contexts inspect
committed project, archive and revision state.

Five integration test cases are introduced.

No production synchronization mechanism,
restore-specific endpoint, migration or
external dependency is introduced.

## Phase 4.6 - Core workspace persistence completion

Following successful validation of Phase 4.6G.3,
the core workspace persistence implementation
is complete.

Implemented capabilities:

- Owner-scoped research project management.
- Versioned research blueprint discovery.
- Atomic blueprint project creation.
- Deterministic virtual workspace generation.
- Source-only archive compression and validation.
- Immutable PostgreSQL workspace revisions.
- Current workspace loading.
- Revision-aware workspace saving.
- Unchanged workspace detection.
- Paginated revision history.
- Historical workspace retrieval and restoration.
- Optimistic concurrency protection.
- Concurrent creation and workspace saving.
- Concurrent metadata mutation protection.
- Transaction rollback validation.

Thirteen dedicated concurrency integration
test cases cover the selected race scenarios,
including historical restoration validation.

Run configuration management follows in Phase 4.7.

Dataset attachment management follows in Phase 4.8.

Final security and integration audits remain
Phase 4.9 and Phase 4.10.