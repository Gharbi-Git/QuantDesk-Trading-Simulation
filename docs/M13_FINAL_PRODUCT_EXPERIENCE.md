# M13 — Final product experience candidate

Applies after Arena Pro Workstation. Preserves the Arena trading engine, settlement, matchmaking and competition scoring. The installer refuses unexpected local edits and verifies payloads before copying.

## Setup (developer only)

Stop API and Vite. Keep a consistent database/native-journal backup. Use the normal application connection (`quantdesk`, not `quantdesk_test`) configured in ASP.NET Core User Secrets. The migration adds `user_avatars`, with an owner FK and bounded PNG bytes. Check the migration model before applying. Never reset/drop the database.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef migrations has-pending-model-changes --project .\apps\api\src\QuantDesk.Modules --startup-project .\apps\api\src\QuantDesk.Api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw 'Review EF model before proceeding.' }
dotnet ef database update --project .\apps\api\src\QuantDesk.Modules --startup-project .\apps\api\src\QuantDesk.Api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw 'Migration failed.' }
docker compose --env-file .\infra\compose\.env -f .\infra\compose\compose.yaml up -d --no-deps --force-recreate keycloak
```

Once Keycloak is ready, run `& '.\scripts\setup\Configure-QuantDesk-ProductExperience.ps1'`. The script enables the mounted login theme and a 12-character minimum with upper/lowercase, digit and special character. It refuses an existing different password policy; existing accounts/passwords are retained. Keycloak owns credential and account security screens. Sign out/in after identity edits to refresh claims. If needed, consult the existing self-registration setup script. Do not delete volumes.

Google login is optional: create a Google OAuth web client, register the exact redirect URI displayed by the Keycloak Google provider (local hostname must match configuration), then run the setup script with `-ConfigureGoogle`. Enter credentials locally; never commit or send secrets. Existing Google provider is not overwritten. Test new-user registration and existing-account linking, role assignment and local logout. No provider button is advertised until configured. The realm's existing role assignment and account-linking flow remain authoritative.

## Validation

```powershell
$project = '.\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj'
dotnet build $project --no-incremental -warnaserror
dotnet test $project --no-build --filter 'FullyQualifiedName~ArenaLobbyHttpTests|FullyQualifiedName~ArenaLiveTradingHttpTests|FullyQualifiedName~ArenaSharedDatabaseTests|FullyQualifiedName~AuthorizationHttpTests|FullyQualifiedName~OperationalApiDisabledTests|FullyQualifiedName~UserAvatarHttpTests'
```

Expected 31 targeted tests. Also run `PortfolioInsightsHttpTests` against isolated `quantdesk_test` using `QD_TEST_CONNECTION_STRING` as documented in `docs/QD-023-QD-026-local-testing.md` (5 expected). Run existing unit and Arena persistence/native regression suites. No native rebuild is required for this patch.

```powershell
Set-Location .\apps\web
npm run build
npm test
```

Expected 44 frontend tests. Normal API/Vite launch commands unchanged. Verify avatar upload, persistence after reload, replacement/removal, first-name initial fallback, unauthorized and missing-CSRF rejection, and two-account isolation. Upload supports JPEG/PNG/WebP inputs, converted locally to bounded 256px static PNG; no SVG or animated output. Photos are private to their owner, not public Arena avatars. Check navigation chevron in both directions on desktop/mobile, preferences restored, profile account console, career filters and completed report reopening, and full PvP run. Achievements use completed history (up to 500 records); no invented ranking/XP. Existing archived activity may be limited by original recorded data. Test Google/Keycloak separately if enabled.

## Verification boundaries

44 frontend test bodies passed through a local Node assertion adapter; strict TypeScript checked with temporary declarations; 32 Chromium layout fixture checks passed. Chromium generated expected PNG raster format. Full React/Vitest, .NET/EF, PostgreSQL, PowerShell, Keycloak and Google OAuth runtime remain to be validated locally. No changes to native engine or Arena execution logic. Do not merge before regression and acceptance testing.
