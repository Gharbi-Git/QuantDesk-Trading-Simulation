# M13.3 — Match creation (internal review)

Prerequisite: M13.2 persistence smoke passed and all eight M13.2 files committed.

`ArenaMatchCreationService` takes a trusted internal request GUID, mode, and a version from a constructor-injected rules catalog. The GUID is the match ID and idempotency key; the service generates a separate session ID. A database primary-key conflict reads the committed winner, and a changed mode or rules snapshot is rejected. A lost or uncertain commit is not reported as success; retry the same request ID. A session uniqueness conflict is not swallowed. Read/retry may return the current state of an already-existing match, not its original response.

The catalog is a review-only configuration mechanism. No production defaults, rules approval workflow, or ranked policies are defined. Rules versions must not be reused for different values, and historical rules must be retained to support retries. The test values (USD 10,000, 30s warm-up, 5s countdown, 10min trading) are illustrative, not product decisions. TimeProvider supplies creation time; the actual start and end remain unset until lifecycle transitions.

The application port is independent of Npgsql; the adapter reuses the M13.2 repository and its local quantdesk_test restriction. No shared EF migration, API route, dependency, funding, participant authorization, matchmaking, engine book registration, or timer worker is added. Only trusted internal code may use this service. A public API will need authenticated ownership/idempotency scoping and eligibility checks. Session identity is not proof of a registered market session. No actual money or account changes.

Run `dotnet test .\apps\api\tests\QuantDesk.UnitTests\QuantDesk.UnitTests.csproj` (27 total expected: 18 previous + 9 creation cases), then `scripts/test/Test-ArenaPersistence.ps1 -ConfirmStoppedWriters` on local quantdesk_test. The existing smoke runner now also exercises creation, replay, conflicting reuse and simultaneous same-ID inserts. It retains the M13.2 schema guard and cleanup. No independent writers may run. No permanent schema is installed. Test failure must stop promotion.
