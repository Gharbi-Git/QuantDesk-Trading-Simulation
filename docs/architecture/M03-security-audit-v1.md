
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
