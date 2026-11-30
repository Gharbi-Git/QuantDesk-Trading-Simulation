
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
