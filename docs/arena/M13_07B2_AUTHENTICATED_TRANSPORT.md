# M13.7b.2 — authenticated Arena transport review candidate

This is the transport portion of authenticated dispatch, not the database dispatcher or settlement worker. No public API, database migration, background process, production enablement or portfolio mutation is included. Use only fresh isolated test journals and synthetic orders; do not connect to a live Arena or existing financial journal.

* `quantdesk.v3.arena.ArenaExchangeService` is a distinct gRPC service. The `qd_exchange_arena` executable accepts only secure Arena create/open modes and binds an ephemeral loopback port. It uses the existing mutual TLS server authentication and exact backend leaf certificate allowlist. No plaintext fallback exists. The ordinary V2 service remains on its own executable and cannot open an Arena journal.
* The trusted process launcher supplies unique UUIDv4 epoch, session, two distinct account UUIDs and exact UTC microsecond bounds. The Arena journal binds these on create and verifies them on reopen. The C# `ArenaExchangeClient` checks status scope and format before calls, uses existing strict wire validation, and validates returned scope and fill timestamps. The transport reuses V2 decision messages, not the V2 service or journal format. A timeout/transport error is not proof of rejection: retain the original command ID and payload for recovery.
* The adapter serializes engine operations and preserves the existing bounded capacity and cancellation headroom. The native engine determines acceptance time, not the client; new submissions outside the window are effect-free durable rejections. Replays can recover prior receipts after cutoff. Registration and cancellation are separate operations. Test clock seam is not exposed by the server.
* Trust model: the pinned backend is trusted to submit only committed admitted orders and reviewed instruments. This candidate does not enforce database reservation provenance, instrument allowlist at the RPC boundary, user suspension after admission, globally unique epoch provisioning, or market liquidity. Do not expose it to players. Scope status checks are not a substitute for correct trusted process provisioning. Do not reuse an epoch for a new journal or change the scope across reconnects. The next slice must durably bind epoch and scope to match, map admitted reservations to stable command IDs, implement dispatch/retry/lookup, and keep uncertain outcomes reserved until reconciliation. All settlement and terminal drain remain separate.

## Validation

Native CMake suite expected 78 cases (77 previous, one new bounded Arena adapter regression). Linux native suite passed 78/78; the pre-existing V4 adapter test executable passed separately. gRPC generated code and C# builds, Windows native build, mTLS cross-language smoke and PostgreSQL tests must be executed locally. The new transport smoke uses ephemeral loopback listeners, temporary certificate files and synthetic journals; no DB or machine trust-store changes. It checks service isolation, authentication, status scope, real native matching, receipt retry, cancellation, restart, and expiry. Existing V2 transport regression can be run with `Test-ExchangeMtls.ps1`.

From repository root, after installing the patch:

```powershell
Set-Location .\engines
cmake --preset windows-x64 -DBUILD_TESTING=ON
cmake --build --preset windows-x64-debug --clean-first
ctest --test-dir out/build/windows-x64 -C Debug --output-on-failure
Set-Location ..
& '.\engines\exchange\transport\outcomes\Test-ArenaTransport.ps1' -RepoRoot (Get-Location).Path
& '.\engines\exchange\transport\outcomes\Test-ExchangeMtls.ps1' -RepoRoot (Get-Location).Path
```

Uses existing vcpkg prefix and toolchain from the M06 mTLS script. No automatic dependency installation. Run accumulated .NET unit and isolated PostgreSQL smoke tests before committing M13.6 onward. Never apply the fresh-schema review SQL to production.
