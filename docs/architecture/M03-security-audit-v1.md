
# M03 - Research Studio Security and Architecture Audit

## 1. Purpose

Phase 4.9 consolidates the Research Studio
backend persistence implementation before
final integration and frontend connectivity.

The audit covers research project management,
blueprint generation, source archives,
workspace revisions, run configurations
and dataset attachments.

The audit does not introduce new financial
or execution functionality.

## 2. Audit roadmap

- 4.9A.1: CSRF security consolidation.
- 4.9A.2: HTTP transport and request limits.
- 4.9B: Source archive security.
- 4.9C: PostgreSQL persistence and concurrency.
- 4.9D: Domain validation consolidation.
- 4.9E: Architecture and module boundaries.
- 4.9F: Test quality and analyzer warnings.
- 4.9G: Final security acceptance.

## 3. Phase 4.9A.1 - CSRF security consolidation

### Finding

Research Studio mutation endpoints use
ASP.NET Core antiforgery validation.

When the configured request token header
is absent, the default antiforgery token
store may attempt to retrieve a token
from a form request body.

Research Studio does not require
form-based antiforgery token submission.

### Remediation

ResearchRequestSecurity centralizes
the Research Studio antiforgery
header validation policy.

Mutation requests require:

- A configured antiforgery header name.
- Exactly one header value.
- A non-empty token.
- No comma-separated token values.
- Successful ASP.NET Core antiforgery validation.

Missing and ambiguous header values are
rejected before invoking antiforgery validation.

The configured header name is obtained from
AntiforgeryOptions rather than duplicated
inside the production security helper.

The framework remains responsible for
cryptographic token validation, cookie binding
and authenticated identity binding.

No custom antiforgery token implementation
is introduced.

### Endpoint coverage

The policy applies to all nine Research
Studio mutation endpoints:

- Research project creation.
- Research project rename.
- Research project deletion.
- Workspace saving.
- Run configuration creation.
- Run configuration update.
- Run configuration deletion.
- Dataset attachment creation.
- Dataset attachment deletion.

Existing HTTP status codes and standardized
research error responses are preserved.

### Module isolation

The global antiforgery configuration
remains unchanged.

Other QuantDesk modules are not affected
by the Research Studio-specific policy.

Authentication and authorization middleware
remain unchanged.

### Validation

Six HTTP integration test cases exercise:

- Missing request token headers.
- Blank request token headers.
- Duplicate header values.
- Combined header values.
- Invalid tokens.
- Genuine antiforgery tokens submitted
  only through form bodies.

All nine mutation routes are covered by
the invalid-header regression tests.

All three DELETE routes are covered by
the form-only token regression test.

Rejected requests preserve project
metadata, workspace source, configuration
collections and attachment collections.

Valid header-based antiforgery tokens
continue to permit legitimate mutations.

### Remaining considerations

Request-body limit consolidation remains
Phase 4.9A.2.

Actual Kestrel and reverse-proxy transport
behavior requires deployment-level validation.

The selected integration tests do not
constitute a complete penetration test.

No database migration or external
dependency is introduced.

## 4. Phase 4.9A.2.1 - Shared bounded JSON request reader

### Finding

Research Studio resources contain duplicated
bounded JSON request-reading implementations.

The existing implementations allocate an
additional complete request body during
deserialization.

### Remediation

ResearchJsonRequestReader centralizes
bounded UTF-8 JSON request reading.

The shared reader:

- Requires a positive endpoint-specific limit.
- Preserves stricter server-configured limits.
- Enforces the effective limit independently
  of the server transport implementation.
- Rejects oversized declared content lengths.
- Enforces actual received byte counts.
- Reads at most one byte beyond the limit.
- Respects request cancellation.
- Avoids an additional complete body copy.
- Preserves resource-specific HTTP errors.
- Propagates unexpected transport failures.

The reader retains the existing endpoint-specific
strict JSON deserializers.

### Initial integration

Run Configuration Management retains its
256 KiB request limit.

Dataset Attachment Management retains its
4 KiB request limit.

Authentication, authorization, CSRF protection
and application-level validation remain unchanged.

### Validation

Twelve direct request-reader test cases cover
exact boundaries, unknown-length content,
stricter server limits, malformed JSON,
cancellation and transport error propagation.

The existing authenticated HTTP regression
suites verify endpoint compatibility.

### Remaining work

Workspace and project mutation transport
consolidation follows in Phase 4.9A.2.2.

Accepted JSON bodies remain buffered in memory.

Deployment-level Kestrel and reverse-proxy
transport validation remains pending.

No database migration or external dependency
is introduced.

## 6. Phase 4.9B.1 - Workspace input security

Ten authenticated HTTP regression cases
validate rejection of invalid workspace
structures before persistent source changes.

Covered scenarios include:

- Parent-directory traversal.
- Embedded path separators.
- Windows path separators.
- Absolute paths.
- Duplicate node identifiers.
- Duplicate sibling names.
- Missing parent nodes.
- Files used as parent nodes.
- Self-referential hierarchy cycles.
- Multi-node hierarchy cycles.

Rejected requests preserve:

- Project metadata and version.
- Current workspace revision pointer.
- Original workspace source.
- Existing source archive integrity.
- Workspace revision and archive counts.

Independent PostgreSQL verification checks
that rejected saves do not leave orphan
source archives or workspace revisions.

Archive decoding and decompression security
remain subject to subsequent source review.

Workspace validation does not establish
that user-provided Python code is safe
to execute.

Execution isolation remains a separate
security boundary.
