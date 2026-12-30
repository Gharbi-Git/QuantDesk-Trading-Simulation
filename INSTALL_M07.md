# QuantDesk M07: database-backed stock positions and cash journal

**Patch source:** the exact eight files you uploaded after commit `0e9478f` on `feat/m07-trading-account-and-portfolio`.

This patch provides the existing `PositionAction` domain entity a PostgreSQL mapping, a portfolio foreign key, unique instrument-per-portfolio index, check constraints, owner-protected read-only positions and journal APIs, and a real React positions/journal view. No fake trading endpoint or artificial stock holdings are created.

## 1. Install only on the matching branch

From `C:\Users\Salima\Desktop\QuantDesk-Trading-Simulation`:

```powershell
git branch --show-current
git status --short
```

It should show `feat/m07-trading-account-and-portfolio` and a clean worktree before applying. If you made independent edits to any of the six files, commit or stash them before applying this ZIP.

Put the downloaded ZIP in Downloads, then **from the repository root** run:

```powershell
Expand-Archive -LiteralPath "$HOME\Downloads\QuantDesk_M07_Positions_Integration_Patch.zip" -DestinationPath . -Force
```

The ZIP contains normal `apps/...` project-relative paths, so this updates **only** six existing files, adds `StockPositionPersistenceTests.cs`, and creates `INSTALL_M07.md` / `PATCH_FILES.txt` at the project root. No existing migrations are replaced.

## 2. Create and review the EF Core migration (required)

Use `dotnet ef` in the exact same manner as your previous `TradingAccountFoundation` migration. The following command sets the projects explicitly:

```powershell
dotnet ef migrations add StockPositionPersistence `
  --project .\apps\api\src\QuantDesk.Modules\QuantDesk.Modules.csproj `
  --startup-project .\apps\api\src\QuantDesk.Api\QuantDesk.Api.csproj `
  --context QuantDeskDbContext `
  --output-dir Infrastructure/Persistence/Migrations
```

**Review the generated migration before running it.** It should `CreateTable("positions_action")` with FK to `portefeuilles(compte_trading_id)`, a unique index on `(compte_trading_id, instrument_id)`, decimal(28,8) for basis/P&L, and the three check constraints. It should NOT drop/alter your existing user, account or journal tables. Because the uploaded `QuantDeskDbContext.cs` had the old entity mappings accidentally nested under the `Utilisateur` mapping callback, this patch also normalizes that nesting without changing their intended schema. A migration that drops old tables is a blocker—stop and share it before applying.

## 3. Apply migration only to your local application database

As with your previous migration, use the project configuration and connection string that point to your local `quantdesk` database. This is a **schema change only**, and should not delete accounts or cash records.

```powershell
dotnet ef database update `
  --project .\apps\api\src\QuantDesk.Modules\QuantDesk.Modules.csproj `
  --startup-project .\apps\api\src\QuantDesk.Api\QuantDesk.Api.csproj `
  --context QuantDeskDbContext
```

Do not run against production or point the test suite at `quantdesk`.

## 4. Tests

In a new PowerShell session, set the `QD_TEST_CONNECTION_STRING` to **quantdesk_test** using the same secure password setup that previously gave you 35/35. Never print the connection string or commit credentials. Then:

```powershell
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj
npm --prefix .\apps\web run build
git diff --check
```

Expect **at least 36 tests**, including the new real PostgreSQL position persistence/uniqueness test, if no other tests were added. Do not push/merge if a test fails.

When done:

```powershell
Remove-Item Env:\QD_TEST_CONNECTION_STRING -ErrorAction SilentlyContinue
```

## 5. Verify with the app running

Sign in to `http://127.0.0.1:5173`, open **My portfolio**, and look for:

- Original personal account cash balance and account details.
- `Positions & realized performance` summary and empty state (legitimate until M06 executes actual orders).
- `Cash journal` showing your initial **$100,000 virtual funding** from the database.
- `GET /api/accounts/{yourAccountId}/positions` => HTTP 200, empty `[]` before settled trades.
- `GET /api/accounts/{yourAccountId}/journal` => HTTP 200, original funding entry.
- Unauthenticated API calls => HTTP 401; another player's account => HTTP 404 once signed in as that player.

The `positions_action` table is intentionally not writable via an HTTP endpoint. Future M06 settlement will be the exclusive pathway for authorized fills; it must update cash, positions and journal atomically with idempotent execution keys and concurrency controls. Do not pass off empty holdings as a trading completion.

## 6. Commit after verification

```powershell
git status --short
git add -- apps/api/src/QuantDesk.Api/Program.cs apps/api/src/QuantDesk.Modules/Infrastructure/Persistence apps/api/src/QuantDesk.Modules/Portfolio apps/api/tests/QuantDesk.IntegrationTests/StockPositionPersistenceTests.cs apps/web/src/app/App.tsx apps/web/src/app/styles/globals.css
git diff --cached --check
git diff --cached --stat
git commit -m "feat(portfolio): persist stock holdings and expose owner-scoped portfolio views"
git push
```

**Important**: the patch cannot be compiled in this assistant runtime because the .NET SDK is not present. All code was checked against the uploaded source and static consistency checks; your local .NET and frontend builds are the final verification.
