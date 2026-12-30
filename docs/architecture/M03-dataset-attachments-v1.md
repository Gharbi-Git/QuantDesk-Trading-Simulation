
# M03 - Research Dataset Attachments V1

## 1. Purpose

Dataset attachments associate a research project
with exact versions of authorized research datasets.

Dataset attachments are persistent references,
not copies of dataset contents.

Market data ingestion, dataset generation,
storage and catalog management belong to M01.

Research project association and attachment
management belong to M03.

## 2. Persistence boundaries

Research Studio maintains separate persistence
boundaries for:

- Workspace source archives.
- Run configurations.
- Dataset attachments.

Attaching or removing a dataset does not create
a workspace revision or modify Python source.

Dataset attachment mutations do not modify
run configuration versions.

Dataset contents are not stored in workspace
source archives.

## 3. Dataset attachment identity

Each attachment stores:

- Attachment identifier.
- Research project identifier.
- Dataset identifier.
- Exact immutable dataset version.
- Logical dataset alias.
- Dataset representation format.
- Creation timestamp.

Supported dataset formats:

- CSV.
- Parquet.

Logical filenames are derived using the
existing dataset attachment domain rules.

## 4. Collection invariants

A project may contain at most 32 attachments.

Aliases must be unique within a project,
independently of their dataset format.

The same authorized dataset version may be
attached under different aliases.

Existing domain validation remains authoritative.

Attachments are immutable.

Changing a dataset reference, version, alias
or format requires removal and new attachment.

Removing an attachment does not delete the
underlying market dataset.

## 5. Authorization boundary

Dataset identity syntax does not establish
dataset access authorization.

IResearchDatasetAccessResolver defines the
trusted dataset authorization and resolution
boundary used by M03.

Authorization is scoped to:

- Requesting owner identifier.
- Research project identifier.
- Dataset identifier.
- Exact dataset version.
- Requested dataset format.

The resolver returns a matching
ResearchDatasetAccessResolution only after
successful authorization.

An inaccessible or unavailable dataset
resolution returns null.

The resolver must not substitute a newer
version, different dataset or different format.

Unexpected infrastructure failures propagate.

The access resolution contains no bearer token,
storage path, download URL or credentials.

The future M01 adapter will implement
real catalog resolution and authorization.

Production attachment creation must fail
closed until a real authorization provider
is available.

An allow-all production resolver is prohibited.

## 6. Authorization lifecycle

An attachment is not a permanent dataset
access entitlement.

Existing attachment metadata may remain
persisted when dataset access changes.

Dataset downloads and execution submissions
must perform fresh authorization.

Execution-time resolution must use the exact
dataset versions selected for the immutable
execution specification.

Dataset availability and runtime materialization
are separate concerns from attachment persistence.

## 7. Application contracts

Phase 4.8A introduces:

- CreateResearchDatasetAttachmentRequest.
- ResearchDatasetAttachmentSnapshot.
- ResearchDatasetAttachmentList.
- ResearchDatasetAttachmentCommandResult.
- ResearchDatasetAccessResolution.
- IResearchDatasetAccessResolver.
- IResearchDatasetAttachmentService.

Application request contracts perform preliminary
shape validation.

Detailed identifier, version, alias and format
validation remains in the existing domain.

Attachment collections are bounded and do
not require pagination in V1.

Application contracts remain independent
of ASP.NET Core and HTTP status codes.

## 8. Command statuses

- Success.
- InvalidInput.
- ProjectNotFound.
- AttachmentNotFound.
- AliasConflict.
- LimitExceeded.
- DatasetUnavailable.

DatasetUnavailable intentionally does not
distinguish missing datasets from inaccessible
dataset versions or unavailable formats.

Successful commands contain attachment metadata.

Failed commands do not contain attachment metadata.

## 9. Planned transaction policy

All mutations require an active research project
owned by the requesting player.

Attachment mutations will reuse project-scoped
PostgreSQL row synchronization.

Authorization resolution should occur outside
the project mutation transaction to avoid
holding database locks during external calls.

Project ownership, active state, alias uniqueness
and collection capacity must be validated again
under the project lock where appropriate.

The existing database unique index remains
the final alias uniqueness safeguard.

Dataset authorization and M03 persistence are
not a distributed atomic transaction.

Reauthorization is required at dataset consumption.

## 10. Planned REST API

Base resource:

/api/research/projects/{projectId}/dataset-attachments

Supported operations:

- GET collection.
- GET attachment detail.
- POST attachment.
- DELETE attachment.

No attachment update endpoint is introduced.

Attachments have immutable identifiers and
no independent concurrency version.

Attachment deletion is scoped to the owner,
project and attachment identifier.

Workspace revision identifiers are not required
for attachment creation or deletion.

## 11. Future execution integration

Dataset attachments are references selected
during execution specification construction.

The execution coordinator must authorize
the exact dataset versions before dispatch.

The worker will materialize authorized
dataset representations into a read-only
dataset directory.

Proposed logical execution directories:

- /workspace/ for Python source.
- /datasets/ for read-only dataset inputs.
- /outputs/ for generated research artifacts.

Python researchers can consume attached
CSV and Parquet files through approved libraries.

Researchers may generate CSV files as
research outputs.

Arbitrary external URLs and unrestricted
filesystem paths are not trusted dataset references.

Dataset materialization, integrity verification,
storage and runtime resource limits remain
subsequent implementation phases.

## 12. Validation

Phase 4.8A introduces 32 unit test cases.

The tests cover:

- Preliminary request validation.
- CSV and Parquet attachment snapshot mapping.
- Exact authorization resolution matching.
- Invalid authorization scopes.
- Command result invariants.

No database migration, external dependency,
REST endpoint or production resolver is
introduced by this checkpoint.

## 13. Implementation roadmap

Phase 4.8B: Owner-scoped attachment reads.

Phase 4.8C: Transactional attachment
creation and removal.

Phase 4.8D: Collection limits, alias uniqueness
and concurrency validation.

Phase 4.8E: Authenticated REST endpoints.

Phase 4.8F: HTTP validation and final acceptance.

Phase 4.9: Security and architecture audit.

Phase 4.10: Final integration and pull request.

Market Data Explorer, dataset generation
and Python runtime integration follow
in later implementation phases.

## 14. Phase 4.8B - Owner-scoped attachment reads

ResearchDatasetAttachmentReader implements
the read side of dataset attachment management.

Supported operations:

- List attachments belonging to an active
  research project owned by the requesting player.

- Retrieve a specific attachment scoped
  to its project and owner.

Project ownership is established before
attachment metadata is queried.

Foreign, nonexistent and soft-deleted projects
return no attachment metadata.

Attachment identifiers cannot bypass
parent project ownership or project scope.

The reader owns a PostgreSQL RepeatableRead
transaction.

Project ownership and attachment records
are evaluated against one consistent
database snapshot.

All entity queries use AsNoTracking.

Attachment collections are ordered by
alias and attachment identifier.

Detail requests retrieve only the
selected attachment.

Collection results are exposed through
read-only collections.

### Persistence independence

Attachment reads do not require:

- A saved workspace revision.
- Source archive loading.
- Python entry-point resolution.
- Run configuration retrieval.
- Market data provider connectivity.
- Dataset authorization resolution.

Legacy projects without saved workspace
revisions support normal attachment reads.

Reading attachments returns persisted
reference metadata only.

An attachment is not proof of current
authorization to download or execute
against the referenced dataset.

Exact dataset identities, versions,
formats and logical filenames are preserved.

The same dataset version may be represented
by multiple attachments with distinct aliases.

Attachment reads do not modify project
metadata, workspace revisions, archives
or run configurations.

### Soft deletion behavior

Soft deletion preserves persisted
attachment metadata.

New owner-scoped reads reject attachments
belonging to deleted projects.

An in-flight read may complete against
its earlier authorized database snapshot.

Subsequent reads observe committed deletion.

### Validation

Seven integration test cases validate:

- Empty attachment collections.
- Saved and legacy project compatibility.
- Exact dataset metadata preservation.
- CSV and Parquet logical filenames.
- Deterministic collection ordering.
- Ownership and project isolation.
- Soft deletion protection.
- Invalid identifiers and cancellation.
- Transaction ownership guards.
- Read behavior during concurrent project deletion.

A test-only command interceptor verifies
that attachment reads do not query source
archives, workspace revisions or run
configuration tables.

Test attachment records are seeded using
the existing domain entity.

The shared M03 HTTP fixture removes
fixture-owned attachments during cleanup.

Transactional authorized attachment creation
and removal follow in Phase 4.8C.

No REST endpoint, database migration,
production dataset resolver or external
dependency is introduced.

## 15. Phase 4.8C.1 - Authorized transactional attachment creation

ResearchDatasetAttachmentWriter implements
authorized persistent dataset attachment creation.

### Request validation

Creation requires:

- An active research project owned by the requester.
- A valid dataset identifier.
- An exact immutable dataset version.
- A valid logical alias.
- A supported dataset representation format.
- Successful trusted dataset authorization.

Project ownership is established before
contacting the dataset authorization provider.

Detailed request validation is delegated
to the existing DatasetAttachment domain entity.

Invalid dataset references do not reach
the authorization provider.

The preliminary domain candidate is not
tracked or persisted.

### Dataset authorization

IResearchDatasetAccessResolver supplies
the trusted dataset authorization boundary.

Authorization is performed before beginning
the PostgreSQL mutation transaction.

The returned resolution must match:

- Requesting owner identifier.
- Research project identifier.
- Dataset identifier.
- Exact dataset version.
- Requested dataset format.

A missing or mismatched authorization
resolution returns DatasetUnavailable.

Unauthorized or unavailable references
are not persisted.

Unexpected resolver exceptions propagate.

Cancellation is checked after authorization
and before beginning local persistence.

### Fail-closed resolver

UnavailableResearchDatasetAccessResolver
implements the safe default authorization
behavior when no trusted dataset provider
is available.

The resolver never authorizes dataset access.

It does not generate dataset references,
download links or synthetic authorization.

The future M01 Market Data adapter will
replace this implementation when real
catalog authorization becomes available.

Integration tests use explicitly scoped
test authorization implementations.

### Transactional persistence

Successful authorization is followed by
a PostgreSQL ReadCommitted transaction.

The parent research project is locked using
SELECT FOR NO KEY UPDATE.

The existing run configuration project-row
locking policy is reused.

Project ownership and active state are
revalidated after acquiring the lock.

A project deleted during authorization
cannot receive a new dataset attachment.

The attachment domain entity is created
against the locked project state.

Aliases remain unique within a project,
independently of dataset format.

The maximum attachment collection size
is 32 records per project.

Alias uniqueness and collection capacity
are checked under the project lock.

The database unique index remains the
final alias uniqueness safeguard.

Attachment timestamps are aligned with
PostgreSQL microsecond precision.

### Persistence independence

Attachment creation does not modify:

- Project concurrency version.
- Workspace revision pointer.
- Workspace revision history.
- Source archives.
- Run configurations.
- Blueprint provenance.
- Underlying market dataset contents.

Legacy projects without saved workspace
revisions support authorized attachments.

Uncommitted transactions are rolled back
through asynchronous transaction disposal.

Candidate attachment entities are detached
after successful or failed persistence.

Nested transactions, ambient transactions
and unrelated pending changes are rejected.

### Authorization lifecycle

Attachment creation does not establish
permanent dataset access authorization.

The authorization provider and attachment
database do not participate in a distributed
atomic transaction.

Dataset access must be authorized again
during download and execution preparation.

### Validation

Nineteen integration test cases validate:

- Authorized CSV and Parquet creation.
- Saved and legacy project compatibility.
- Exact dataset metadata persistence.
- Denied and unavailable authorization.
- Authorization scope substitution protection.
- Domain validation before authorization.
- Ownership validation before authorization.
- Project deletion during authorization.
- Alias uniqueness across formats.
- Independent project alias scope.
- Maximum attachment collection capacity.
- Transaction rollback after insertion.
- Resolver exception propagation.
- Cancellation handling.
- Mutation context and transaction guards.

The shared HTTP fixture removes fixture-owned
dataset attachments during test cleanup.

Concurrent collection mutation validation
remains Phase 4.8D.

Attachment deletion and complete application
service composition follow in Phase 4.8C.2.

No REST endpoint, database migration or
external dependency is introduced.

## 16. Phase 4.8C.2 - Attachment removal and service composition

ResearchDatasetAttachmentWriter now implements
both attachment creation and removal.

### Attachment removal

Removal requires an active research project
owned by the requesting player.

The selected attachment must belong to
the specified research project.

Removal physically deletes the attachment
reference from PostgreSQL.

Removal does not delete the underlying
market dataset or its immutable version.

Dataset authorization resolution is not
required for attachment removal.

Unavailable or unauthorized dataset
references remain removable.

Workspace revision identifiers and independent
attachment concurrency versions are not required.

Removal returns the deleted attachment snapshot
to the application layer.

Repeated removal of a missing attachment
returns AttachmentNotFound.

### Transaction policy

Attachment removal owns a PostgreSQL
ReadCommitted transaction.

The parent project row is locked using
SELECT FOR NO KEY UPDATE.

Creation and removal follow the same
project-first locking policy.

The selected attachment is retrieved from
committed database state after acquiring
the parent project lock.

Previously tracked copies are not used
as authoritative persistence state.

Unrelated pending context changes are rejected.

Uncommitted mutations roll back through
transaction disposal.

Mutation entities are detached after
successful or unsuccessful commands.

Unexpected persistence exceptions propagate.

### Identity and capacity

Removing an attachment releases its alias
and one attachment collection slot.

New attachments receive new identifiers,
including when a previous alias is reused.

Delayed removal requests referencing old
attachment identifiers cannot remove
replacement attachments.

Attachment removal preserves other
attachments belonging to the project.

### Persistence independence

Attachment removal does not modify:

- Project concurrency version.
- Current workspace revision.
- Historical workspace revisions.
- Source archives.
- Python source contents.
- Run configuration metadata.
- Run configuration concurrency versions.
- Blueprint provenance.
- Underlying market dataset contents.

Python source referencing a removed
dataset is not automatically rewritten.

Entry-point availability is independent
of dataset availability.

The future execution coordinator must
validate dataset selection, authorization
and materialization before dispatch.

### Application service composition

ResearchDatasetAttachmentService implements
IResearchDatasetAttachmentService.

Read operations delegate to
ResearchDatasetAttachmentReader.

Creation and removal delegate to
ResearchDatasetAttachmentWriter.

All components must share the existing
scoped QuantDeskDbContext.

Reads use RepeatableRead isolation.

Mutations use ReadCommitted isolation
with parent project row synchronization.

Only creation calls the trusted
dataset access resolver.

Dependency injection and HTTP endpoint
registration remain deferred to Phase 4.8E.

### Validation

Seven integration test cases validate:

- Removal from saved and legacy projects.
- Removal without dataset authorization.
- Preservation of other attachments.
- Alias reuse with new attachment identifiers.
- Protection against delayed removal requests.
- Ownership and project isolation.
- Parent project soft deletion protection.
- Collection capacity recovery.
- Workspace and configuration independence.
- Rollback after actual SQL deletion.
- Invalid identifiers and cancellation.
- Mutation context and transaction guards.

The shared M03 fixture removes remaining
fixture-owned attachments during cleanup.

The complete dataset attachment application
service is implemented at this checkpoint.

Concurrent attachment mutation validation
follows in Phase 4.8D.

No REST endpoint, database migration or
external dependency is introduced.

## 17. Phase 4.8D - Concurrent attachment mutations

Dataset attachment concurrency is validated
against PostgreSQL using independent database
contexts and controlled transaction orderings.

### Synchronization infrastructure

Test-only interceptors pause attachment
mutations at two synchronization points:

- Immediately before the project locking query.
- Immediately before attachment persistence,
  after acquiring the project lock.

Independent PostgreSQL connections identify
the participating database backend processes.

An observer connection uses pg_blocking_pids
to confirm actual database lock waits.

All synchronization waits are bounded.

Paused operations are released before their
database contexts are disposed.

### Concurrent attachment creation

Two creation requests compete for the final
available attachment collection slot.

Exactly one creation succeeds.

The losing request returns LimitExceeded.

The committed collection never exceeds
32 attachment records.

Concurrent requests using the same alias
cannot both succeed, including when their
dataset formats differ.

The losing request returns AliasConflict.

### Concurrent attachment removal

Two removal operations target the same
immutable attachment identifier.

The first removal succeeds.

The second returns AttachmentNotFound.

Unrelated attachment records remain unchanged.

### Creation versus removal

Creation and removal are tested against
a full attachment collection.

When removal commits first, the competing
creation can consume the released capacity.

When creation evaluates capacity first,
it returns LimitExceeded.

A subsequent successful removal allows
a later creation retry to succeed.

Both orderings preserve collection invariants.

### Independent project synchronization

An attachment mutation is paused while holding
its parent research project lock.

A competing attachment mutation belonging
to another project completes independently.

Synchronization remains project-scoped
rather than application-global.

### Concurrent project deletion

Attachment creation and removal are tested
against parent project soft deletion.

Both controlled commit orderings are validated.

When the attachment mutation commits first,
project deletion subsequently succeeds.

When project deletion commits first,
the attachment mutation returns ProjectNotFound.

Soft deletion preserves previously committed
attachment records unless they were explicitly
removed before project deletion.

New owner-scoped reads reject deleted projects.

### Shared Run Configuration synchronization

Dataset attachment creation and run configuration
creation use the same parent project row lock.

A configuration creation request waits while
an attachment creation owns the project lock.

After the attachment commits, configuration
creation continues and succeeds.

Both records are independently persisted.

Their collection limits and identities
remain independent.

### Persistence invariants

Independent verification contexts confirm:

- Correct committed attachment counts.
- Unique project-scoped aliases.
- Unique attachment identifiers.
- Exact dataset identifiers and versions.
- Correct project concurrency versions.
- Correct project deletion state.
- Preserved workspace revision pointers.
- Preserved source archive integrity.
- Preserved original Python source.
- Independent configuration persistence.

Completed operations release their transactions
and detach attachment mutation entities.

### Validation

Eleven integration test cases cover the
selected concurrent mutation scenarios.

These tests validate the specified transaction
orderings rather than proving the absence of
every possible database concurrency failure.

No production synchronization mechanism,
database migration or external dependency
is introduced.

Authenticated Dataset Attachment REST
contracts and endpoints follow in Phase 4.8E.

## 19. Phase 4.8E.2 - Authenticated REST endpoints

ResearchDatasetAttachmentEndpoints exposes
the complete dataset attachment application service.

Base resource:

/api/research/projects/{projectId}/dataset-attachments

Supported operations:

- GET collection.
- GET attachment detail.
- POST attachment.
- DELETE attachment.

All endpoints require the existing PlayerOnly
authorization policy.

The authenticated internal quantdesk_user_id
claim supplies the owner identifier.

Client-supplied ownership metadata is not accepted.

### HTTP security

POST and DELETE require valid CSRF tokens.

POST requires a JSON content type.

Strict endpoint-specific JSON deserialization
is used for attachment creation.

The request transport limit is 4 KiB.

The endpoint preserves stricter existing
server request body limits.

The actual received body size is checked
independently of Content-Length.

Endpoint handler responses use
Cache-Control: no-store.

Authorization middleware may reject requests
before the endpoint filter executes.

### HTTP responses

Successful collection and detail reads
return HTTP 200.

Successful creation returns HTTP 201
and the attachment resource Location header.

Successful deletion returns HTTP 204.

Attachment responses expose persisted
reference metadata only.

Dataset contents and storage credentials
are not exposed.

### Error translation

Standardized research API errors include:

- INVALID_DATASET_ATTACHMENT.
- INVALID_CSRF_TOKEN.
- PROJECT_NOT_FOUND.
- DATASET_ATTACHMENT_NOT_FOUND.
- DATASET_UNAVAILABLE.
- DATASET_ATTACHMENT_ALIAS_CONFLICT.
- DATASET_ATTACHMENT_LIMIT_EXCEEDED.
- DATASET_ATTACHMENT_REQUEST_TOO_LARGE.
- UNSUPPORTED_CONTENT_TYPE.

Missing, unauthorized or unavailable
dataset versions and representations
share the DATASET_UNAVAILABLE error.

The corresponding HTTP status is 404.

Alias and collection capacity conflicts
return HTTP 409.

Oversized request bodies return HTTP 413.

Unsupported content types return HTTP 415.

Unexpected infrastructure failures propagate.

### Dependency injection

The following services are registered as scoped:

- ResearchDatasetAttachmentReader.
- ResearchDatasetAttachmentWriter.
- IResearchDatasetAttachmentService.
- IResearchDatasetAccessResolver.

All persistence components share the existing
scoped QuantDeskDbContext.

UnavailableResearchDatasetAccessResolver
is registered using TryAddScoped as the
default fail-closed authorization provider.

Production attachment creation remains
unavailable until a trusted M01 dataset
authorization implementation is registered.

Existing attachment reads and removal
remain operational.

### Test authorization infrastructure

The shared M03 HTTP fixture accepts an
optional test-only dataset resolver.

Existing fixture creation calls remain compatible.

The test resolver replacement is implemented
exclusively within the integration test project.

M03ResearchDatasetTestAccessResolver authorizes
only explicitly permitted combinations of:

- Owner identifier.
- Project identifier.
- Dataset identifier.
- Exact dataset version.
- Dataset representation format.

All other dataset references are denied.

Test authorization can be revoked to validate
independence between persisted references
and current dataset access.

### Validation

Three authenticated HTTP smoke test cases
validate:

- Authorized CSV attachment lifecycle.
- Authorized Parquet attachment lifecycle.
- Default production fail-closed behavior.

All four production REST routes are exercised.

The tests verify exact dataset authorization,
Location headers, metadata retrieval, access
revocation and attachment removal.

Reads and removal remain possible after
dataset authorization is revoked.

The original project and workspace revision
remain unchanged.

Comprehensive negative HTTP validation
and final acceptance follow in Phase 4.8F.

No database migration or external
dependency is introduced.

## 20. Phase 4.8F - HTTP validation and final acceptance

The complete Dataset Attachment REST API is
validated through authenticated HTTP integration
tests using the production application services
and PostgreSQL persistence.

### Authentication and authorization

All four routes require an authenticated,
eligible PLAYER identity.

Anonymous requests and invalid internal
owner identifiers are rejected.

Administrative roles remain subject to
the existing effective-role policy.

### Ownership and isolation

Attachment operations require an active
research project owned by the requester.

Attachment identifiers cannot bypass
project ownership or project scope.

Empty resource identifiers are rejected.

Soft-deleted projects reject subsequent
attachment reads and mutations.

Previously committed attachment references
remain persisted following project soft deletion.

### CSRF protection

Creation and removal reject missing,
invalid and foreign antiforgery tokens.

Rejected requests preserve committed state.

### Request validation

Malformed JSON, duplicate properties,
unexpected properties, invalid format values
and invalid domain references are rejected.

Invalid requests do not reach the dataset
authorization resolver.

Client-supplied authorization flags,
storage paths and download URLs are rejected.

### Transport security

Creation requires a JSON content type.

The 4 KiB request body limit is validated
using known-length and unknown-length content.

Valid requests exactly at the configured
limit are accepted.

Requests exceeding the limit are rejected.

### Dataset authorization

Authorization is scoped to the requesting
owner, project, dataset identity, exact
dataset version and representation format.

Unauthorized dataset scopes return the
same DATASET_UNAVAILABLE error representation.

A client cannot silently substitute
another version or format.

Only explicitly authorized references
can be persisted.

### Collection invariants

The 32-attachment project capacity is
validated through the production REST API.

Aliases remain unique across dataset formats.

Removal releases collection capacity.

New attachments receive new identifiers,
including when reusing a removed alias.

Delayed deletion requests cannot remove
replacement attachments.

### Final Research Studio acceptance

The acceptance workflow combines:

- Versioned research blueprint creation.
- Persistent run configuration creation.
- Authorized CSV and Parquet attachments.
- Workspace source modification.
- Entry-point availability resolution.
- Dataset authorization revocation.
- Dataset attachment removal.
- Historical workspace restoration.

Removing a Python entry point makes
the corresponding run configuration
unavailable without deleting it.

Dataset attachments remain unchanged
when a workspace revision is created.

Removing a dataset attachment does not
modify workspace source or configurations.

Restoring historical source recovers
the original Python entry point.

Historical restoration does not resurrect
previously removed dataset attachments.

Run configuration identities, parameters,
versions and timestamps remain unchanged.

Retained dataset references preserve
their exact identities and versions.

Independent PostgreSQL verification confirms
the expected project version, revision pointer,
source archive integrity, configuration
identity and attachment persistence.

### Validation

Fifteen additional HTTP integration test
cases validate the selected security,
transport, authorization and acceptance
scenarios.

The shared HTTP fixture removes remaining
fixture-owned configurations and attachments
during transactional cleanup.

## 21. Phase 4.8 completion

Dataset Attachment Management is complete
at the application and REST persistence layers.

Implemented capabilities:

- Dataset attachment application contracts.
- Trusted dataset authorization abstraction.
- Exact authorization scope verification.
- Fail-closed default resolver.
- Consistent owner-scoped reads.
- Transactional authorized creation.
- Transactional attachment removal.
- Immutable attachment identities.
- Project-scoped alias uniqueness.
- Maximum 32 attachments per project.
- Shared PostgreSQL project synchronization.
- Strict HTTP request contracts.
- Metadata-only response contracts.
- Authenticated REST endpoints.
- CSRF protection.
- Bounded request body reading.
- Standardized HTTP errors.
- Concurrent mutation validation.
- Complete Research Studio acceptance.

Phase 4.8 introduces:

- 32 application contract unit test cases.
- 78 integration-project test cases.

The integration-project cases include
16 HTTP contract tests that do not
require a running PostgreSQL database.

Dataset Attachment Management remains
independent of workspace source persistence
and run configuration persistence.

Production attachment creation remains
fail-closed until a trusted M01 Market Data
authorization adapter is registered.

The following capabilities remain pending:

- Centralized market data ingestion.
- Dataset catalog and discovery.
- Immutable dataset generation and storage.
- Real dataset access authorization.
- Dataset download endpoints.
- Execution-time dataset reauthorization.
- Dataset integrity verification.
- Read-only sandbox dataset materialization.
- Research Studio frontend integration.

Deployment-level HTTP transport testing
and final security review remain pending.

Phase 4.9 performs the complete M03
persistence security and architecture audit
before final integration and pull request.
