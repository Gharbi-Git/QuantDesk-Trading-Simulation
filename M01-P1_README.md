# QuantDesk M01-P1 — market data acquisition checkpoint

Full updated source snapshot based on your uploaded repository; review the added/modified file manifest before applying to your active main branch.

**Start here:** [Implementation, architecture, setup and acceptance](docs/m01/M01-P1-MARKET-DATA-ACCEPTANCE.md).

Features: Sparcero + conditional Deutsche Börse delayed post-trade adapters, one-month on-demand acquisition, provider-independent canonical ticks, bounded concurrent backfill and retry/failover, daily content-addressed ZIP archive with SHA-256 manifest, PostgreSQL index, authenticated and CSRF-protected pilot API, test fixtures/mocks and acceptance instructions.

No live credentials, market data or acceptance of provider terms are included. Feature defaults to disabled. No M03/M05 behavior has changed. This is not a certified build: the authoring environment lacks .NET, Docker and PostgreSQL, and live provider credentials were not available. Execute local build/regression and live acceptance before merging or deployment.
