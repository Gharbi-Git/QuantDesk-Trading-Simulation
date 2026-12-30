"""Native local-development launcher. Never exports the entire dotenv to a child."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[2]
ENV = ROOT / "infra/compose/.env"
TEMPLATE = ENV.with_name(".env.example")
COMPOSE = ENV.with_name("compose.yaml")
PILOT = "quantdesk_m03_test"
PILOT_CONTAINER = "quantdesk-postgres-1"
REGRESSION_CONTAINER = "quantdesk-m01-regression"
API_PREFIXES = ("keycloak__", "frontend__", "marketdata__", "marketcatalog__",
                "marketdatasets__", "marketsdk__", "marketexplorer__", "researchexecution__")
COMPOSE_KEYS = ("QD_POSTGRES_ADMIN_PASSWORD", "QD_APP_DB_PASSWORD", "QD_KC_DB_PASSWORD",
                "QD_KC_ADMIN_USERNAME", "QD_KC_ADMIN_PASSWORD", "QD_PG_PORT", "QD_KC_PORT")
KEY = re.compile(r"[A-Za-z_][A-Za-z0-9_]*\Z")
DIGEST = re.compile(r"sha256:[0-9a-f]{64}\Z")
OWNER_KEYS = ("MarketData__AllowedOwnerIds__0", "MarketCatalog__ImportOperatorIds__0",
              "MarketDatasets__IngestionOwnerIds__0", "MarketExplorer__SyncOperatorIds__0")
XETRA = "https://www.cashmarket.deutsche-boerse.com/resource/blob/1528/0ceec6f61bd879e0f3c1bb5504d5741c/data/t7-xetr-allTradableInstruments.csv"
ASSIGN = "ResearchExecution__AssignmentAcceptance__"
APPROVED = "ResearchExecution__ApprovedEnvironments__0__"
SECRET_ID = "9ee23963-6261-4721-afe4-9e79e1df8ba0"


class ConfigError(Exception):
    pass


def parse_env(raw: str) -> dict[str, str]:
    """Restricted Compose-compatible syntax; reject ambiguous expansions."""
    values, seen = {}, set()
    for no, line in enumerate(raw.splitlines(), 1):
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        k, sep, v = line.partition("=")
        k, v = k.strip(), v.strip()
        if not sep or not KEY.fullmatch(k):
            raise ConfigError(f"Invalid .env assignment on line {no}.")
        if k.casefold() in seen:
            raise ConfigError(f"Duplicate .env key: {k}")
        seen.add(k.casefold())
        if v.startswith("'"):
            if len(v) < 2 or not v.endswith("'") or "'" in v[1:-1]:
                raise ConfigError(f"Unsupported quoted value on line {no}.")
            v = v[1:-1]
        elif v.startswith('"'):
            # Avoid different expansion/escaping semantics between Compose and Python.
            if len(v) < 2 or not v.endswith('"') or any(c in v[1:-1] for c in ('"', '$', '\\')):
                raise ConfigError(f"Use a single-quoted literal on line {no}.")
            v = v[1:-1]
        elif any(c in v for c in "#$'\""):
            raise ConfigError(f"Quote literal value on line {no}; put comments on separate lines.")
        if any(ord(c) < 32 or ord(c) == 127 for c in v):
            raise ConfigError(f"Control character in .env on line {no}.")
        values[k] = v
    return values


def line_value(value: str) -> str:
    if any(ord(c) < 32 or ord(c) == 127 for c in value) or "'" in value:
        raise ConfigError("A setting cannot be represented in the supported .env syntax.")
    return "'" + value + "'" if any(c.isspace() or c in "#$\"" for c in value) else value


def read_env(path: Path | None = None) -> dict[str, str]:
    path = ENV if path is None else path
    if not path.is_file():
        raise ConfigError(f"Missing {path.relative_to(ROOT)}. Preserve your existing Compose .env.")
    return parse_env(path.read_text(encoding="utf-8-sig"))


def required(v, k):
    value = v.get(k, "")
    if not value or value.startswith("REPLACE_"):
        raise ConfigError(f"Set {k} in infra/compose/.env.")
    return value


def enabled(v, k):
    value = v.get(k, "false")
    if value not in ("true", "false"):
        raise ConfigError(f"{k} must be true or false.")
    return value == "true"


def port(v, key):
    value = required(v, key)
    if not value.isascii() or not value.isdigit() or not 1024 <= int(value) <= 65535:
        raise ConfigError(f"Invalid {key}.")
    return int(value)


def guid(value, key):
    try:
        if str(uuid.UUID(value)) != value.lower() or uuid.UUID(value).int == 0:
            raise ValueError()
    except ValueError:
        raise ConfigError(f"Set a real GUID in {key}.") from None
    return value.lower()


def connection(db, p, password):
    # Npgsql connection-string quoted value; do not concatenate unescaped credentials.
    return f'Host=127.0.0.1;Port={p};Database={db};Username=qd_app;Password="' + password.replace('"', '""') + '"'


def child_base(source=None):
    """Remove stale dev settings and credentials inherited from previous shells."""
    source = os.environ if source is None else source
    prefixes = API_PREFIXES + ("qd_", "vite_", "connectionstrings__", "connectionstrings:",
                               "aspnetcore_", "dotnet_environment", "postgres_", "kc_", "sparcero_",
                               "eurex_", "brandfetch_", "keycloak_")
    return {k: v for k, v in source.items()
            if not k.casefold().startswith(prefixes)
            and not k.casefold().startswith("pgpassword")
            and not k.casefold().startswith("docker_compose_")
            and k.casefold() not in ("compose_file", "compose_env_files", "compose_project_name", "compose_profiles")}


def template_values():
    return read_env(TEMPLATE)


def existing_keycloak():
    # Read only the existing BFF/management client settings; never print values.
    if os.name == "nt" and os.environ.get("APPDATA"):
        path = Path(os.environ["APPDATA"]) / "Microsoft/UserSecrets" / SECRET_ID / "secrets.json"
    else:
        path = Path.home() / ".microsoft/usersecrets" / SECRET_ID / "secrets.json"
    if not path.is_file():
        return {}
    try:
        raw = json.loads(path.read_text(encoding="utf-8-sig"))
        nested = raw.get("Keycloak", {})
        out = {}
        for key in ("Authority", "ClientId", "ClientSecret", "ManagementBaseUrl",
                    "ManagementRealm", "ManagementClientId", "ManagementClientSecret"):
            val = raw.get("Keycloak:" + key, nested.get(key) if isinstance(nested, dict) else None)
            if isinstance(val, str) and val:
                out["Keycloak__" + key] = val
        return out
    except (ValueError, OSError, AttributeError):
        raise ConfigError("Could not read existing Keycloak user-secrets; fill the .env fields manually.") from None


def init(args):
    current = read_env()
    ignored = subprocess.run(["git", "check-ignore", "-q", str(ENV.relative_to(ROOT))],
                             cwd=ROOT, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if ignored.returncode != 0:
        raise ConfigError("Private .env is not confirmed Git-ignored; stop and fix ignore rules first.")
    defaults = template_values()
    old_auth = existing_keycloak()
    defaults.update(old_auth)
    # Database ports in the existing file are authoritative.
    p = port(current, "QD_KC_PORT")
    if "Keycloak__Authority" not in old_auth:
        defaults["Keycloak__Authority"] = f"http://localhost:{p}/realms/quantdesk"
    if "Keycloak__ManagementBaseUrl" not in old_auth:
        defaults["Keycloak__ManagementBaseUrl"] = f"http://localhost:{p}"
    if args.pilot:
        owner = guid(args.owner or "", "--owner")
        defaults.update({k: owner for k in OWNER_KEYS})
        defaults.update({
            "QD_APP_DATABASE": PILOT,
            "MarketData__ArchiveRoot": args.archive_root or "",
            "MarketExplorer__XetraCsvUrl": XETRA,
            "MarketExplorer__EurexProductCodes__0": "SAP",
        })
        if not args.archive_root or not Path(args.archive_root).is_absolute():
            raise ConfigError("--pilot requires the existing absolute --archive-root.")
        for field in ("MarketData__Enabled", "MarketData__UsageRightsConfirmed",
                      "MarketData__DeutscheBoerseTermsAccepted", "MarketCatalog__Enabled",
                      "MarketCatalog__ReferenceRightsConfirmed", "MarketCatalog__ImportsEnabled",
                      "MarketDatasets__Enabled", "MarketDatasets__DatasetRightsConfirmed",
                      "MarketSdk__Enabled", "MarketSdk__AutomaticAcquisitionEnabled",
                      "MarketExplorer__Enabled", "MarketExplorer__ResolverEnabled",
                      "MarketExplorer__ResolverRightsConfirmed", "MarketExplorer__ReferenceSyncEnabled"):
            defaults[field] = "true"
    if args.native:
        if not args.pilot:
            raise ConfigError("--native requires --pilot.")
        project = guid(args.project or "", "--project")
        digest, image = args.digest or "", args.image or ""
        if not DIGEST.fullmatch(digest) or not DIGEST.fullmatch(image):
            raise ConfigError("--native requires verified --digest and --image.")
        defaults.update({
            "ResearchExecution__EnableAdmissionAcceptance": "true",
            ASSIGN + "Enabled": "true", ASSIGN + "EnableObservedRuns": "true",
            ASSIGN + "EnableRecovery": "true", ASSIGN + "EnableEnvironmentCoordination": "true",
            ASSIGN + "EnableNativeWorkspace": "true", ASSIGN + "EnableMarketDatasets": "true",
            ASSIGN + "WorkerId": "quantdesk-worker-01", ASSIGN + "ProjectId": project,
            ASSIGN + "EnvironmentDigest": digest, ASSIGN + "RuntimeImageId": image,
            APPROVED + "ProfileId": "python-default", APPROVED + "EnvironmentId": "python-core",
            APPROVED + "Version": "0.1.0-lock-" + digest[7:],
            APPROVED + "Digest": digest, APPROVED + "PythonVersion": "3.12.16",
            "ResearchExecution__EnvironmentLockDirectory": str(Path(os.environ.get("LOCALAPPDATA", "")) / "QuantDesk/dependency-cache"),
        })
    # Do not overwrite any existing setting, including intentionally empty keys.
    known = {k.casefold() for k in current}
    new = {k: v for k, v in defaults.items() if k.casefold() not in known}
    body = "\n# QuantDesk local launcher settings (added; existing values preserved)\n"
    body += "".join(k + "=" + line_value(v) + "\n" for k, v in new.items())
    if new:
        # Validate the combined text before touching the file; append only.
        parse_env(ENV.read_text(encoding="utf-8-sig") + "\n" + body)
        with ENV.open("a", encoding="utf-8", newline="\n") as f:
            f.write("\n" + body)
    print(f"Added {len(new)} missing settings. Existing values unchanged.")
    print("Edit infra/compose/.env once; complete empty provider/client fields before startup.")


def market_env(v):
    env = {}
    allowed = template_values()
    for k, x in v.items():
        if k.casefold().startswith(API_PREFIXES):
            # Only reviewed names or explicitly bounded array/dictionary extensions.
            if k not in allowed and not re.fullmatch(
                r"(MarketData__AllowedOwnerIds|MarketCatalog__ImportOperatorIds|MarketDatasets__IngestionOwnerIds|MarketExplorer__SyncOperatorIds|MarketExplorer__EurexProductCodes)__[0-9]+|MarketExplorer__LogoTickerOverrides__[A-Z0-9]{12}", k):
                raise ConfigError(f"Unknown API setting: {k}")
            if x or not re.search(r"__(?:[0-9]+)(?:__|$)", k):
                env[k] = x
    # Force explicit false defaults rather than inherit feature switches from user secrets.
    for k, val in allowed.items():
        if k.casefold().startswith(API_PREFIXES) and val in ("true", "false"):
            env[k] = str(enabled(v, k)).lower()
    return env


def native_check(v):
    if not enabled(v, ASSIGN + "Enabled"):
        if enabled(v, ASSIGN + "EnableMarketDatasets"):
            raise ConfigError("Native dataset binding requires assignment acceptance.")
        return
    if v.get("QD_APP_DATABASE") != PILOT or enabled(v, ASSIGN + "EnableAllProjects"):
        raise ConfigError("Native mode requires the existing scoped pilot database and project.")
    for suffix in ("EnableObservedRuns", "EnableRecovery",
                   "EnableEnvironmentCoordination", "EnableNativeWorkspace"):
        if not enabled(v, ASSIGN + suffix):
            raise ConfigError(f"Native pilot requires {ASSIGN + suffix}.")
    if not enabled(v, "ResearchExecution__EnableAdmissionAcceptance"):
        raise ConfigError("Native pilot requires admission acceptance.")
    if v.get(ASSIGN + "WorkerId") != "quantdesk-worker-01":
        raise ConfigError("Unexpected worker ID.")
    guid(required(v, ASSIGN + "ProjectId"), ASSIGN + "ProjectId")
    d, image = required(v, ASSIGN + "EnvironmentDigest"), required(v, ASSIGN + "RuntimeImageId")
    if not DIGEST.fullmatch(d) or not DIGEST.fullmatch(image) or v.get(APPROVED + "Digest") != d:
        raise ConfigError("Native immutable environment identity mismatch.")
    root = Path(required(v, "ResearchExecution__EnvironmentLockDirectory"))
    lock = root / d[7:] / "lock.json"
    if not root.is_absolute() or not lock.is_file() or "sha256:" + hashlib.sha256(lock.read_bytes()).hexdigest() != d:
        raise ConfigError("Native dependency lock not found or digest mismatch.")
    data = json.loads(lock.read_bytes())
    if data.get("imageId") != image or data.get("pythonVersion") != v.get(APPROVED + "PythonVersion"):
        raise ConfigError("Native lock runtime image/Python version differs.")


def native_worker_check(v):
    if not enabled(v, ASSIGN + "Enabled"):
        return
    if os.name != "nt":
        raise ConfigError("Native pilot requires the existing trusted Windows/Docker Desktop worker.")
    info = json.loads(capture(["docker", "inspect", "quantdesk-p9b8-worker"]))[0]
    if info.get("Config", {}).get("Cmd") != ["--config", "/i7f/worker.json"]:
        raise ConfigError("Unexpected worker command.")
    mounts = [m for m in info.get("Mounts", []) if m.get("Destination") == "/i7f"
              and m.get("Type") == "bind" and not m.get("RW")]
    if len(mounts) != 1:
        raise ConfigError("Trusted worker control mount required.")
    path = re.fullmatch(r"/run/desktop/mnt/host/([a-zA-Z])/(.+)", mounts[0]["Source"])
    if not path:
        raise ConfigError("Unsupported worker control mount path.")
    local = Path(path[1].upper() + ":/" + path[2])
    cfg = json.loads((local / "worker.json").read_text(encoding="utf-8-sig"))
    settings = cfg.get("settings", {})
    selected = cfg.get("environments", [])
    if (settings.get("workerId") != v.get(ASSIGN + "WorkerId")
            or settings.get("environmentCoordinationDigest") != v.get(ASSIGN + "EnvironmentDigest")
            or len(selected) != 1
            or selected[0].get("digest") != v.get(ASSIGN + "EnvironmentDigest")
            or selected[0].get("imageId") != v.get(ASSIGN + "RuntimeImageId")):
        raise ConfigError("Worker control identity differs from .env; do not start dispatch.")


def api_env(v, source=None):
    env = child_base(source)
    db, p = required(v, "QD_APP_DATABASE"), port(v, "QD_PG_PORT")
    if db not in ("quantdesk", PILOT) or p == port(v, "QD_REGRESSION_PORT"):
        raise ConfigError("API database must be the local app/pilot, never regression.")
    for key in ("Keycloak__Authority", "Keycloak__ClientId", "Keycloak__ClientSecret"):
        required(v, key)
    env.update(market_env(v))
    env["ASPNETCORE_ENVIRONMENT"] = "Development"
    env["ConnectionStrings__QuantDesk"] = connection(db, p, required(v, "QD_APP_DB_PASSWORD"))
    if enabled(v, "MarketData__Enabled"):
        if db != PILOT:
            raise ConfigError("M01 pilot data requires quantdesk_m03_test.")
        guid(required(v, OWNER_KEYS[0]), OWNER_KEYS[0])
        archive = Path(required(v, "MarketData__ArchiveRoot"))
        if not archive.is_absolute() or not archive.is_dir():
            raise ConfigError("Use the existing absolute MarketData__ArchiveRoot; do not create a new cache accidentally.")
    if enabled(v, "MarketExplorer__ResolverEnabled"):
        required(v, "MarketData__SparceroApiKey")
    if enabled(v, "MarketExplorer__EurexSyncEnabled"):
        required(v, "MarketExplorer__EurexApiKey")
    native_check(v)
    return env


def web_env(v, source=None):
    env = child_base(source)
    if v.get("VITE_BRANDFETCH_CLIENT_ID"):
        env["VITE_BRANDFETCH_CLIENT_ID"] = v["VITE_BRANDFETCH_CLIENT_ID"]
    return env


def compose_env(v, source=None):
    env = child_base(source)
    env.update({k: required(v, k) for k in COMPOSE_KEYS})
    return env


def capture(args, env=None, input_text=None):
    # Never report stderr or commands containing private input/credentials.
    r = subprocess.run(args, cwd=ROOT, env=env or child_base(), input=input_text.encode("utf-8") if input_text is not None else None,
                       stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
    if r.returncode:
        raise ConfigError(f"{args[0]} preflight failed; check container status or credentials.")
    return r.stdout.decode("utf-8", errors="strict").strip()


def db_check(container, p, db, password, market=False, owner=None):
    ports = capture(["docker", "port", container, "5432/tcp"]).splitlines()
    if ports != [f"127.0.0.1:{p}"]:
        raise ConfigError(f"{container} must publish only 127.0.0.1:{p}.")
    try:
        with socket.create_connection(("127.0.0.1", p), timeout=3):
            pass
    except OSError:
        raise ConfigError(f"PostgreSQL host port {p} is unreachable.") from None
    sql = "SELECT current_database(), current_user"
    if market:
        sql += ", to_regclass('market_data.catalog_import_batch') IS NOT NULL"
    if owner is not None:
        owner = guid(owner, OWNER_KEYS[0])
        sql += ", EXISTS (SELECT 1 FROM utilisateurs WHERE id = '" + owner + "'::uuid)"
    # Pass the password over stdin, not a command argument, and test TCP auth.
    result = capture(["docker", "exec", "-i", container, "sh", "-c",
                      'IFS= read -r PGPASSWORD; export PGPASSWORD; exec psql -X -qAt -v ON_ERROR_STOP=1 -h 127.0.0.1 -U qd_app -d "$1" -c "$2"',
                      "qd-preflight", db, sql], input_text=password + "\n")
    if result != f"{db}|qd_app" + ("|t" if market else "") + ("|t" if owner else ""):
        raise ConfigError("Unexpected database identity, missing market catalog, or pilot user not found.")
    print(f"Database verified: {container} / {db} / port {p} / qd_app")


def migrate_reference_sync(v, target):
    """Apply only additive M01 P10.1 DDL to the selected, verified pilot database."""
    pilot_port = port(v, "QD_PG_PORT")
    regression_port = port(v, "QD_REGRESSION_PORT")
    if regression_port != 55433 or pilot_port == regression_port:
        raise ConfigError("Regression requires isolated port 55433.")
    if target == "pilot":
        if required(v, "QD_APP_DATABASE") != PILOT:
            raise ConfigError("P10.1 migration requires the existing M01 pilot database.")
        container, p, password = PILOT_CONTAINER, pilot_port, required(v, "QD_APP_DB_PASSWORD")
    elif target == "regression":
        container, p, password = REGRESSION_CONTAINER, regression_port, required(v, "QD_REGRESSION_DB_PASSWORD")
    else:
        raise ConfigError("Unknown migration target.")
    db_check(container, p, PILOT, password, market=True)
    migration = ROOT / "infra/postgres/market-data/004_reference_sync_progress.sql"
    sql = migration.read_text(encoding="utf-8")
    # Password is consumed by the shell; the remaining stdin is the SQL file.
    capture(["docker", "exec", "-i", container, "sh", "-c",
             'IFS= read -r PGPASSWORD; export PGPASSWORD; exec psql -X -q -v ON_ERROR_STOP=1 -h 127.0.0.1 -U qd_app -d "$1" -f -',
             "qd-migration", PILOT], input_text=password + "\n" + sql)
    check = """SELECT to_regclass('market_data.reference_sync_scope') IS NOT NULL
        AND to_regclass('market_data.reference_sync_product') IS NOT NULL
        AND to_regclass('market_data.reference_sync_xetra') IS NOT NULL"""
    result = capture(["docker", "exec", "-i", container, "sh", "-c",
                      'IFS= read -r PGPASSWORD; export PGPASSWORD; exec psql -X -qAt -v ON_ERROR_STOP=1 -h 127.0.0.1 -U qd_app -d "$1" -c "$2"',
                      "qd-migration-check", PILOT, check], input_text=password + "\n")
    if result != "t":
        raise ConfigError("Reference synchronization schema verification failed.")
    print(f"M01_P101_MIGRATION_OK ({target})")


def test_env(v, source=None):
    env = child_base(source)
    p = port(v, "QD_REGRESSION_PORT")
    if p != 55433 or p == port(v, "QD_PG_PORT"):
        raise ConfigError("Regression requires isolated port 55433.")
    pw = required(v, "QD_REGRESSION_DB_PASSWORD")
    env["QD_TEST_CONNECTION_STRING"] = connection("quantdesk_test", p, pw)
    env["QD_M03_TEST_CONNECTION_STRING"] = connection(PILOT, p, pw)
    env["ConnectionStrings__QuantDesk"] = env["QD_M03_TEST_CONNECTION_STRING"]
    env["ASPNETCORE_ENVIRONMENT"] = "Development"
    for k, val in v.items():
        if k.startswith("Keycloak__") and val:
            env[k] = val
    # Keep market and native features off even if the caller/user-secrets enabled them.
    for k, val in template_values().items():
        if k.casefold().startswith(API_PREFIXES) and val == "false":
            env[k] = "false"
    return env


def run(cmd, env, cwd=ROOT):
    return subprocess.call(cmd, env=env, cwd=cwd)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    subs = parser.add_subparsers(dest="command", required=True)
    p = subs.add_parser("init", help="Append missing dotenv fields without replacing existing values")
    p.add_argument("--pilot", action="store_true", help="Opt in to the already authorized M01 pilot")
    p.add_argument("--owner")
    p.add_argument("--archive-root")
    p.add_argument("--native", action="store_true")
    p.add_argument("--project")
    p.add_argument("--digest")
    p.add_argument("--image")
    for c in ("infra", "check", "api", "web", "build-web", "test-web", "worker", "test-api"):
        subs.add_parser(c)
    migration = subs.add_parser("migrate-market-sync", help="Apply P10.1 to an explicit verified database")
    migration.add_argument("--target", choices=("pilot", "regression"), required=True)
    args = parser.parse_args()
    if args.command == "init":
        init(args)
        return 0
    v = read_env()
    if args.command == "migrate-market-sync":
        migrate_reference_sync(v, args.target)
        return 0
    if args.command == "infra":
        return run(["docker", "compose", "--env-file", str(ENV), "-f", str(COMPOSE),
                    "up", "-d", "postgres", "keycloak"], compose_env(v))
    if args.command in ("web", "build-web", "test-web"):
        for name in (".env", ".env.local", ".env.development", ".env.development.local",
                     ".env.production", ".env.production.local", ".env.test", ".env.test.local"):
            if (ROOT / "apps/web" / name).exists():
                raise ConfigError("Migrate the existing apps/web dotenv into infra/compose/.env and remove it from apps/web.")
        npm = "npm.cmd" if os.name == "nt" else "npm"
        task = {"web":"dev", "build-web":"build", "test-web":"test"}[args.command]
        return run([npm, "run", task], web_env(v), ROOT / "apps/web")
    if args.command == "test-api":
        env = test_env(v)
        for db in ("quantdesk_test", PILOT):
            db_check(REGRESSION_CONTAINER, port(v, "QD_REGRESSION_PORT"), db,
                     required(v, "QD_REGRESSION_DB_PASSWORD"))
        return run(["dotnet", "test", "apps/api/QuantDesk.sln"], env)
    env = api_env(v)
    db_check(PILOT_CONTAINER, port(v, "QD_PG_PORT"), required(v, "QD_APP_DATABASE"),
             required(v, "QD_APP_DB_PASSWORD"), enabled(v, "MarketCatalog__Enabled"),
             v.get(OWNER_KEYS[0]) if enabled(v, "MarketData__Enabled") else None)
    native_worker_check(v)
    if args.command == "check":
        print("QD_LOCAL_CONFIGURATION_OK (no values of secrets printed)")
        return 0
    if args.command == "worker":
        if not enabled(v, ASSIGN + "Enabled"):
            raise ConfigError("Native assignment is disabled in .env.")
        if os.name != "nt":
            raise ConfigError("The existing guarded worker launcher is Windows-specific.")
        # Existing worker script checks control mount, lock, engine, journal and host safety.
        # Supply only Compose credentials; no market/provider/OIDC secrets to the worker launcher.
        return run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                    str(ROOT / "services/strategy-runner/tools/acceptance/Start-I7FPilot.ps1"),
                    "-Mode", "Worker", "-NativeWorkspace"], compose_env(v))
    return run(["dotnet", "run", "--project", "apps/api/src/QuantDesk.Api",
                "--launch-profile", "https" if enabled(v, ASSIGN + "Enabled") else "http"], env)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ConfigError, OSError, subprocess.TimeoutExpired, json.JSONDecodeError, UnicodeError) as exc:
        # ConfigError messages contain field names only. Other error messages can contain paths
        # or subprocess arguments, so report only their types.
        print(f"Configuration stopped: {exc if isinstance(exc, ConfigError) else type(exc).__name__}", file=sys.stderr)
        sys.exit(1)
