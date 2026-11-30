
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
