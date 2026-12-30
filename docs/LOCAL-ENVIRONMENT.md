# QuantDesk — single local environment

This follow-up is additive to the integrated M01 P10 implementation. It does not
replace MarketData code, migrations, provider parsers, UI, worker images, the
worker's trusted control files or existing project data.

## Source of truth

Use **infra/compose/.env**. It already contains the PostgreSQL/Keycloak Compose
secrets. Do not copy it to the root or apps/web. It stays Git-ignored; the tracked
`infra/compose/.env.example` contains only placeholders and safe disabled
defaults. The launcher intentionally supports a strict single-line dotenv subset:
one unique KEY=value per line, comments on separate lines, single quotes for
literal #, $ or spaces. No substitutions, multiline values, duplicate keys or
shell evaluation. Passwords with a literal single quote are not supported by this
restricted parser; rotate to compatible strong randomly generated passwords if
necessary, using the actual database/identity service procedure.

The launcher derives `ConnectionStrings__QuantDesk` from **QD_APP_DB_PASSWORD**
(not QD_POSTGRES_ADMIN_PASSWORD). It does not load all dotenv values into a
single shell, and it removes inherited QD/MarketData/Keycloak/ResearchExecution/
connection/VITE settings from child processes. API-only provider keys are passed
to the API, and only the public Brandfetch client ID is passed to Vite.
Infrastructure uses its own seven Compose fields. Existing .NET user-secrets
are left intact for other workflows; `init` copies the known Keycloak settings
into missing .env fields without printing them. API flags and the connection are
explicitly supplied by the launcher. Do not configure extra market owner arrays
or native grants in .NET user-secrets: .NET configuration can merge array keys
from providers; move those settings to the canonical dotenv instead.

Never paste a private Brandfetch API key in VITE_BRANDFETCH_CLIENT_ID. VITE_
settings are public to the browser. For additional frontend build settings,
add an explicitly reviewed public mapping rather than passing arbitrary values.

## Initial migration (Windows PowerShell, repository root)

Stop the API (and stop the worker only once idle, using the established guard).
Preserve the existing .env and data volumes. If the existing private file is at
the repository root rather than infra/compose, move it to the latter only if the
destination does not already exist. Do not combine duplicate keys blindly.

Run `python scripts/dev/quantdesk.py init` to append missing keys, preserving all
existing values. `--pilot` is a deliberate opt-in to the already authorized M01
pilot, setting missing market rights/feature flags, Xetra source URL, and
`QD_APP_DATABASE=quantdesk_m03_test`; specify the real pilot's existing owner and
archive root. The default template otherwise leaves all market features disabled.

Example (use your actual known owner and archive directory):

```powershell
python scripts/dev/quantdesk.py init --pilot --owner YOUR_OWNER_GUID --archive-root "C:\QuantDesk-MarketData-Pilot"
code infra/compose/.env
```

For the existing validated native runtime, optionally add `--native --project
YOUR_PROJECT_GUID --digest sha256:YOUR_VERIFIED_LOCK_DIGEST --image
sha256:YOUR_VERIFIED_PYTHON_RUNTIME_IMAGE_ID` to that **first** init invocation.
This creates missing scoped native configuration using the verified digest plus
its version, not the strategy-runner image ID. Later init runs deliberately won't
overwrite existing empty/disabled values. Edit those fields explicitly if
enabling native later. The immutable environment lock must still exist on disk;
the worker control file is compared before the launcher allows native dispatch.
Use the approved scoped project, never all-project assignment. An existing
healthy native standalone launcher remains unchanged for explicit recovery.
If changing the dependency environment, use the existing offline maintenance
procedure first; update .env only after verification.

Complete the private fields in the editor once:
* Keycloak__ClientSecret (OIDC BFF client, not admin password)
* Keycloak__ManagementClientId/Secret if using administrative endpoints
* MarketData__SparceroApiKey (resolver/market acquisition)
* MarketExplorer__EurexApiKey (when enabling Eurex sync)
* VITE_BRANDFETCH_CLIENT_ID (public client ID)
* QD_REGRESSION_DB_PASSWORD (separate isolated regression role password)

Existing migrated secrets take precedence over template defaults. If a Keycloak
setting was already present but blank, the launcher will not replace it.
A pinned Xetra CSV URL can change when Deutsche Boerse updates the published
resource; update MarketExplorer__XetraCsvUrl when needed. The code does not
implement automated discovery of a changed resource link. Eurex and scheduled
ingestion remain disabled until explicitly enabled and validated. Scope Eurex to
SAP initially; leave AllEquityOptionProducts=false.

## Daily startup, from repository root

```powershell
python scripts/dev/quantdesk.py infra
python scripts/dev/quantdesk.py check
```

The check verifies the published loopback database port, actual qd_app
authentication using an internal TCP connection, database identity, reference
catalog presence when enabled, and pilot user ID. Native mode also checks the
local dependency lock hash/runtime identity and trusted worker control identity.
It does not start or mutate a worker, perform imports or run migrations.
The check prints identities/port and a success marker, not secrets.

Backend terminal: `python scripts/dev/quantdesk.py api`
Frontend terminal: `python scripts/dev/quantdesk.py web`

With native mode enabled in the .env, the HTTP+HTTPS API profile is used.
After API health is green, a third terminal can run
`python scripts/dev/quantdesk.py worker`. This delegates ONLY to the existing
Start-I7FPilot.ps1 -Mode Worker guard (no automatic container redeployment,
dependency install, privilege changes or state deletion). Recovery still follows
the existing explicit native recovery procedure.

Raw dotnet run/npm run dev are not the canonical local entry points: they do
not automatically load this dotenv. The launcher keeps native tools native
and does not alter their global settings. It uses the existing API and web
ports 5144/7257/5173; PostgreSQL and Keycloak ports are controlled by Compose.
The optional Compose containerized 'app' profile is not the supported native
Windows development workflow; it is unchanged and still needs separate
production/container topology configuration if used.

## Testing and build

```powershell
python -m unittest discover -s scripts/dev -v
python scripts/dev/quantdesk.py test-api
python scripts/dev/quantdesk.py test-web
python scripts/dev/quantdesk.py build-web
```

test-api refuses anything except the isolated quantdesk-m01-regression
container on loopback port 55433, checks both quantdesk_test and
quantdesk_m03_test authentication, then injects separate connection strings
and explicitly disables all pilot feature switches. It does not provision the
test schema; prepare migrations as before. The existing build-all/test-all and
start-infrastructure wrappers now delegate their relevant steps to the launcher.
Use the normal Rust and SDK tests separately. Provider acceptance scripts still
execute in the authenticated browser. Never run integration tests against the
pilot port 5433.

## Secret handling

Changing a password in .env does NOT rotate an existing PostgreSQL role or a
Keycloak admin/client credential. Changing an existing initialized database
requires coordinating the relevant role change, stored secret update, and restart.
Use a fresh high-entropy replacement and do not publish the old or new values.
Never use docker compose down -v, truncate tables or reset persisted volumes to
address an authentication mismatch.

## Validation

Launcher unit tests cover dotenv parsing, no inherited stale settings,
app/admin/test password separation, frontend/Compose allowlists, host mapping
guard, and secret delivery to the database preflight through stdin. Actual
Windows/Docker/Keycloak/market sync acceptance must run on the developer's host.
