# QuantDesk M07 — QD-050 Stock Positions

This package adds:
- `apps/api/src/QuantDesk.Modules/Portfolio/Domain/Entities/PositionAction.cs`
- `apps/api/tests/QuantDesk.IntegrationTests/StockPositionDomainTests.cs`

These are **new files**, not replacements. They model long-only stock positions using average-cost accounting and calculate **pre-fee** realized P&L from executed buy/sell fills. They do not create fictitious orders, cash movements or trades.

## Test
```powershell
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj --filter "FullyQualifiedName~StockPositionDomainTests"
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj
```

## Important next step — Persistence
Before positions appear on the React dashboard, extend `QuantDeskDbContext` with a `DbSet<PositionAction>` and configure an FK to the 1:1 `Portefeuille` account key, a unique `(CompteTradingId, InstrumentId)` index, SQL precision and concurrency protection. Generate and review a new EF Core migration. Do not add a public BUY/SELL mutation endpoint that bypasses matching, reservations or cash settlement.

The final integration with M06 requires idempotent execution IDs, atomic cash+position settlement, fee policy, ownership tests and migration tests. QD-050's domain tests are only one phase of the required M07 feature.
