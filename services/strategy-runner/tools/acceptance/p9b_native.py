"""Restricted P9B.8 real HTTP acceptance driver; never a production installer.
Requires an independently configured, exclusive native worker and test API.
Only writes the explicitly selected disposable workspace through genuine PLAYER APIs.
"""
import argparse
import getpass
import http.cookies
import json
import math
import re
import ssl
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[4]
TERMINAL = {"SUCCEEDED", "FAILED", "CANCELLED", "TIMED_OUT"}
MIGRATION = "20261212213000_ResearchRenewalOwnershipAuthority"
MAX_HTTP = 8 * 1024 * 1024


class Failure(Exception):
    pass


def require(condition, message):
    if not condition:
        raise Failure(message)


def guid(value):
    parsed = str(uuid.UUID(value))
    require(parsed == value and parsed != str(uuid.UUID(int=0)), "noncanonical or empty UUID")
    return parsed


def digest(value):
    require(re.fullmatch(r"sha256:[0-9a-f]{64}", value), "invalid digest")
    return value


def identifier(value):
    require(re.fullmatch(r"[A-Za-z0-9_.:-]{1,128}", value), "invalid identifier")
    return value


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "duplicate JSON property")
        result[key] = value
    return result


def finite(value):
    number = float(value)
    require(math.isfinite(number), "nonfinite JSON number")
    return number


def parse(data):
    return json.loads(data, object_pairs_hook=unique, parse_float=finite,
                      parse_constant=lambda _: (_ for _ in ()).throw(Failure("nonfinite JSON constant")))


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def origin(value):
    p = urllib.parse.urlsplit(value)
    require(p.scheme == "https" and p.hostname in ("localhost", "127.0.0.1") and p.port
            and not p.username and not p.password and p.path in ("", "/")
            and not p.query and not p.fragment, "explicit HTTPS loopback API origin required")
    return value.rstrip("/")


def session_cookies(raw):
    jar = http.cookies.SimpleCookie()
    jar.load(raw)
    require(bool(jar) and "QuantDesk.Session" in jar, "provide the local PLAYER session cookie")
    require(all(re.fullmatch(r"QuantDesk\.Session(?:C[1-9][0-9]*)?", key) for key in jar),
            "only QuantDesk.Session and its chunk cookies are accepted")
    return {key: morsel.coded_value for key, morsel in jar.items()}


class Client:
    def __init__(self, base, ca, cookies):
        self.base = origin(base)
        self.cookies = dict(cookies)
        self.csrf = None
        self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect(),
            urllib.request.HTTPSHandler(context=ssl.create_default_context(cafile=ca)))

    def request(self, method, path, expected=(200,), body=None, key=None, csrf=True, authenticated=True):
        require(path.startswith("/api/") and not path.startswith("//"), "unexpected request path")
        headers = {"Accept": "application/json"}
        if authenticated:
            headers["Cookie"] = "; ".join(f"{k}={v}" for k, v in self.cookies.items())
        if method != "GET" and csrf:
            require(self.csrf, "CSRF token missing")
            headers["X-CSRF-TOKEN"] = self.csrf
        if key:
            headers["Idempotency-Key"] = key
        data = None if body is None else json.dumps(body, ensure_ascii=False, allow_nan=False).encode()
        if data is not None:
            headers["Content-Type"] = "application/json"
        request = urllib.request.Request(self.base + path, method=method, headers=headers, data=data)
        try:
            response = self.opener.open(request, timeout=15)
        except urllib.error.HTTPError as exc:
            response = exc
        with response:
            if response.status not in expected:
                error_code = "UNKNOWN"

                try:
                    payload = parse(response.read(MAX_HTTP + 1))
                    candidate = payload.get("error", {}).get("code")

                    if isinstance(candidate, str) and re.fullmatch(
                        r"[A-Z0-9_]{1,128}", candidate
                    ):
                        error_code = candidate
                except (ValueError, AttributeError, Failure):
                    pass

                raise Failure(
                    f"{method} {path}: unexpected HTTP "
                    f"{response.status}; code={error_code}"
                )
            if authenticated:
                for raw in response.headers.get_all("Set-Cookie", []):
                    jar = http.cookies.SimpleCookie()
                    jar.load(raw)
                    for name, item in jar.items():
                        if item["max-age"] == "0" or not item.value:
                            self.cookies.pop(name, None)
                        else:
                            self.cookies[name] = item.coded_value
            raw = response.read(MAX_HTTP + 1)
            require(len(raw) <= MAX_HTTP, "oversized API response")
            if response.status == 401 and not raw:
                return None
            if response.status in (401, 403, 302) and response.headers.get_content_type() != "application/json":
                return None
            require(response.headers.get_content_type() == "application/json", "expected JSON API response")
            return parse(raw)


class Schemas:
    def __init__(self):
        from jsonschema import Draft202012Validator, FormatChecker
        from referencing import Registry, Resource
        schemas = [parse(p.read_bytes()) for p in (ROOT / "contracts/json-schema").glob("*/v1/research-execution-*.schema.json")]
        require(len(schemas) == 23, "expected frozen 23 QEC schemas")
        registry = Registry().with_resources((s["$id"], Resource.from_contents(s)) for s in schemas)
        self.validators = {s["$id"].split("/json-schema/")[1]: Draft202012Validator(s, registry=registry, format_checker=FormatChecker()) for s in schemas}

    def check(self, kind, value, family="api"):
        validator = self.validators[
            f"{family}/v1/research-execution-{kind}.schema.json"
        ]

        error = next(validator.iter_errors(value), None)

        if error is None:
            return

        path = "/".join(map(str, error.absolute_path)) or "/"

        detail = ""

        if error.validator == "required":
            missing = [
                name
                for name in error.validator_value
                if name not in error.instance
            ]

            detail = f"; missing properties: {', '.join(missing)}"

        require(
            False,
            f"QEC {kind} schema rejected path "
            f"{path} ({error.validator}){detail}"
        )


class Database:
    """Read-only queries to the existing Docker Compose M03 test database."""
    def query(self, sql):
        command = ["docker", "compose", "-f", "infra/compose/compose.yaml", "exec", "-T", "postgres",
                   "psql", "-X", "-qAt", "-v", "ON_ERROR_STOP=1", "-U", "postgres", "-d", "quantdesk_m03_test"]
        result = subprocess.run(command, cwd=ROOT, input="BEGIN READ ONLY;\n" + sql + ";\nCOMMIT;\n",
                                text=True, encoding="utf-8", capture_output=True, timeout=20)
        require(result.returncode == 0, "read-only PostgreSQL audit failed; inspect local DB configuration")
        return parse(result.stdout.strip())

    def guard(self, project, worker):
        p, w = guid(project), identifier(worker)
        return self.query(f"""SELECT json_build_object('database',current_database(),
          'migration',(SELECT max("MigrationId") FROM "__EFMigrationsHistory"),
          'name',(SELECT name FROM research_projects WHERE id='{p}' AND deleted_at_utc IS NULL),
          'revision',(SELECT current_revision_id FROM research_projects WHERE id='{p}'),
          'worker',(SELECT enabled FROM research_execution_workers WHERE id='{w}'),
          'active',(SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL),
          'pending',(SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')))""")

    def audit(self, execution, worker):
        e, w = guid(execution), identifier(worker)
        return self.query(f"""SELECT json_build_object('state',e.state,'revision',e.revision_id,'result',e.result_json,
          'attempts',(SELECT count(*) FROM research_execution_attempts WHERE execution_id=e.id),
          'attemptId',a.id,'released',a.released_at_utc IS NOT NULL,'quarantined',a.quarantined,'worker',a.worker_id,
          'claims',(SELECT count(*) FROM research_worker_claim_receipts WHERE attempt_id=a.id),
          'starts',(SELECT count(*) FROM research_worker_deliveries WHERE attempt_id=a.id AND operation='progress' AND acknowledged),
          'runGrants',(SELECT count(*) FROM research_worker_renewal_receipts WHERE attempt_id=a.id AND directive='RUN_ALLOWED'),
          'reports',(SELECT qec_reports_json FROM research_worker_deliveries WHERE attempt_id=a.id AND operation='result' AND acknowledged),
          'ready',(SELECT count(*) FROM research_environment_preflights f JOIN research_worker_claim_receipts c ON c.worker_id=f.worker_id AND c.request_id=f.claim_id WHERE c.attempt_id=a.id AND f.decision='READY'),
          'prepare',(SELECT count(*) FROM research_environment_preflights f WHERE f.worker_id='{w}' AND f.decision='PREPARE' AND f.recorded_at_utc >= e.submitted_at_utc AND f.recorded_at_utc <= a.claimed_at_utc),
          'events',(SELECT count(*) FROM research_execution_events WHERE execution_id=e.id),
          'outstanding',(SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL))
          FROM research_executions e LEFT JOIN research_execution_attempts a ON a.execution_id=e.id WHERE e.id='{e}'""")


def collect_events(client, schemas, path, execution, latest):
    cursor, events = 0, []
    while cursor < latest:
        page = client.request("GET", f"{path}/events?afterSequence={cursor}&limit=50")
        schemas.check("event-page", page)
        require(page["executionId"] == execution and page["latestSequence"] == latest and page["earliestAvailableSequence"] == 1, "event history identity or extent mismatch")
        chunk = page["events"]
        require(chunk and len(chunk) <= 50, "event pagination did not advance")
        for event in chunk:
            cursor += 1
            require(event["executionId"] == execution and event["eventSequence"] == cursor, "event sequence gap or wrong identity")
            events.append(event)
        require(page["nextAfterSequence"] == cursor and page["hasMore"] == (cursor < latest), "event cursor mismatch")
    require(cursor == latest, "event count mismatch")
    return events


def verify(events, result, status, audit, worker, revision, archive, env, expected, marker, require_cold, exit_code, schemas):
    require(result["state"] == status["state"] == audit["state"] == expected, "unexpected terminal state")
    require(result["executionId"] == status["executionId"] and result["resultId"] == status["resultId"], "public identity mismatch")
    source = result["reproducibility"]["source"]
    require(source["revisionId"] == revision == audit["revision"] and source["archiveDigest"] == archive, "immutable source mismatch")
    require(result["reproducibility"]["environment"]["digest"] == env, "environment mismatch")
    require(result["process"]["launched"] is True, "actual launched process required")
    if exit_code is not None:
        require(result["process"].get("exitCode") == exit_code, "process exit code mismatch")
    if expected == "CANCELLED":
        require(result.get("stopReason") == "USER_CANCELLED", "wrong cancellation authority")
    if expected == "TIMED_OUT":
        require(result.get("stopReason") == "DEADLINE_EXCEEDED", "wrong timeout authority")
    require(audit["attempts"] == audit["claims"] == audit["starts"] == audit["ready"] == 1 and audit["runGrants"] >= 1,
            "missing or duplicate claim/start/readiness authority")
    require(audit["released"] is True and audit["quarantined"] is False and audit["worker"] == worker and audit["outstanding"] == 0,
            "native attempt remains unreleased or unexpected worker")
    require(audit["result"] == result and audit["events"] == len(events), "durable result/event mismatch")
    require(bool(audit["reports"]), "no durable QEC report batch")
    reports = audit["reports"]
    for seq, report in enumerate(reports, 1):
        schemas.check("worker-report", report, "strategy")
        require(report["executionId"] == result["executionId"] and report["attemptId"] == audit["attemptId"] and report["fenceGeneration"] == 1 and report["reportSequence"] == seq, "QEC report identity or sequence mismatch")
    require(len({r["reportId"] for r in reports}) == len(reports) and reports[0]["type"] == "PROCESS_STARTED" and reports[-1]["type"] == "TERMINAL_PROPOSAL", "missing or duplicate QEC lifecycle reports")
    require(sum(r["type"] == "PROCESS_EXITED" for r in reports) == 1 and sum(r["type"] == "FINALIZATION_OBSERVED" and r["payload"].get("stage") == "CLEANUP_VERIFIED" for r in reports) == 1, "exit or cleanup proof missing")
    require(reports[-1]["payload"]["proposedState"] == expected and reports[-1]["payload"]["process"] == result["process"], "terminal proposal mismatch")
    require(not require_cold or audit["prepare"] >= 1, "cold preparation receipt was not observed")
    if not require_cold:
        require(audit["prepare"] == 0, "warm scenario unexpectedly required preparation")
    require(sum(e["type"] == "RESULT_AVAILABLE" for e in events) == 1 and sum(e["type"] == "EXECUTION_COMPLETED" for e in events) == 1 and events[-1]["type"] == "EXECUTION_COMPLETED", "terminal events missing or duplicated")
    require(any(e["type"] == "STATE_CHANGED" and e["payload"].get("state") == "RUNNING" for e in events), "durable RUNNING event absent")
    stdout = "".join(e["payload"]["text"] for e in events if e["type"] == "STDOUT")
    require(marker in stdout, "actual Python stdout marker absent")
    if expected == "SUCCEEDED":
        require(result["output"]["status"] == "COMPLETE", "successful output not complete")


def verify_public_status(schemas, status, result):
    """Status and result must represent the same terminal facts, not just IDs."""
    schemas.check("status", status)
    schemas.check("result", result)
    for field in ("executionId", "resultId", "state", "submittedAt", "completedAt", "stopReason", "error"):
        require(status.get(field) == result.get(field), f"status/result mismatch: {field}")
    require(status.get("startedAt") == result["process"].get("startedAt"), "status/result mismatch: startedAt")


def run_case(client, schemas, db, cfg, name, cold):
    project = cfg.project
    prefix = f"/api/research/projects/{project}"
    marker = "QD_P9B8_" + uuid.uuid4().hex
    body = f"import time, sys\nprint({marker!r}, flush=True)\n"
    if name == "success":
        body += "time.sleep(3)\nprint('native stderr', file=sys.stderr, flush=True)\n"
        if cfg.numerical:
            body += "import numpy as np\nassert int(np.array([1, 2, 3]).sum()) == 6\nprint('numerical-ok', flush=True)\n"
    elif name == "failure":
        body += "time.sleep(3)\nraise SystemExit(7)\n"
    else:
        body += "time.sleep(90)\n"
    old = client.request("GET", prefix + "/workspace")
    require(old["project"]["id"] == project and old["project"]["name"].startswith("P9B8-"), "disposable P9B8- project required")
    previous = old["revision"]["id"] if old["revision"] else None
    saved = client.request("PUT", prefix + "/workspace", body={"expectedRevisionId": previous, "workspace": {"nodes": [{"id": "p9b8-main", "parentId": None, "name": "main.py", "kind": "file", "content": body}]}})
    revision = guid(saved["revision"]["id"])
    archive = digest(saved["revision"]["archiveDigest"])
    request = {"contractVersion": "1.0", "projectId": project, "expectedRevision": revision, "entryPointFileId": "p9b8-main", "mode": "SCRIPT", "environmentProfileId": cfg.profile, "resourceProfileId": "standard", "parameters": {}, "datasets": []}
    key = "p9b8-" + uuid.uuid4().hex
    print(f"{name}: submitting revision={revision} idempotencyKey={key}", flush=True)
    start = time.monotonic()
    receipt = client.request("POST", prefix + "/executions", (202,), request, key)
    schemas.check("receipt", receipt)
    require(receipt["state"] == "QUEUED", "admission receipt not QUEUED")
    execution = guid(receipt["executionId"])
    print(f"{name}: execution={execution}", flush=True)
    replay = client.request("POST", prefix + "/executions", (200,), request, key)
    require(replay == receipt, "idempotent submission changed receipt")
    conflict = client.request("POST", prefix + "/executions", (409,), dict(request,entryPointFileId="p9b8-conflicting-entry"), key)
    schemas.check("error", conflict)
    require(conflict.get("error", {}).get("code") == "IDEMPOTENCY_CONFLICT", "conflicting submission not rejected")
    path = f"/api/research/executions/{execution}"
    cancelled, running_ms = False, None
    last_revision = 0
    while time.monotonic() - start < cfg.timeout:
        status = client.request("GET", path)
        schemas.check("status", status)
        require(status["executionId"] == execution and status["stateRevision"] >= last_revision, "state identity/revision regression")
        last_revision = status["stateRevision"]
        state = status["state"]
        if state == "RECONCILING":
            raise Failure("execution is RECONCILING; retain journal and evidence, do not resubmit")
        if state == "RUNNING" and running_ms is None:
            running_ms = round((time.monotonic() - start) * 1000)
            if name == "cancel":
                # Allow the synthetic script to emit its marker after the interpreter observation.
                time.sleep(1)
                cancel_status = client.request("POST", path + "/cancel")
                schemas.check("status", cancel_status)
                require(cancel_status["executionId"] == execution and cancel_status["stateRevision"] >= last_revision,
                        "cancel response identity/revision mismatch")
                cancelled = True
        if state in TERMINAL:
            break
        time.sleep(.25)
    else:
        raise Failure("execution did not settle within bounded acceptance deadline; do not resubmit")
    require(name != "cancel" or cancelled, "cancel scenario never observed RUNNING")
    result = client.request("GET", path + "/result")
    verify_public_status(schemas, status, result)
    require(client.request("GET", path + "/result") == result, "result read replay differs")
    events = collect_events(client, schemas, path, execution, status["latestEventSequence"])
    audit = db.audit(execution, cfg.worker)
    expected, code = {"success": ("SUCCEEDED",0), "failure": ("FAILED",7), "cancel": ("CANCELLED",None), "timeout": ("TIMED_OUT",None)}[name]
    verify(events,result,status,audit,cfg.worker,revision,archive,cfg.environment,expected,marker,cold,code,schemas)
    if name == "success":
        require("native stderr" in "".join(e["payload"]["text"] for e in events if e["type"] == "STDERR"), "stderr marker missing")
        if cfg.numerical:
            require("numerical-ok" in "".join(e["payload"]["text"] for e in events if e["type"] == "STDOUT"), "approved numerical environment did not execute")
    history = client.request("GET", prefix + "/executions?limit=100")
    matching = [x["status"] for x in history if x["status"]["executionId"] == execution]
    require(len(matching) == 1, "execution history missing or duplicate")
    verify_public_status(schemas, matching[0], result)
    return {"case": name, "executionId": execution, "revisionId": revision, "state": expected,
            "prepareReceipts": audit["prepare"], "firstRunningPollMs": running_ms,
            "endToEndMs": round((time.monotonic() - start) * 1000), "events": len(events)}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--origin", required=True)
    p.add_argument("--ca-file", help="trusted local API CA/certificate PEM")
    p.add_argument("--project", required=True, type=guid)
    p.add_argument("--worker", required=True, type=identifier)
    p.add_argument("--environment", required=True, type=digest)
    p.add_argument("--profile", required=True, type=identifier)
    p.add_argument("--expect-cold", action="store_true")
    p.add_argument("--include-timeout", action="store_true")
    p.add_argument("--numerical", action="store_true", help="require NumPy from the already approved numerical environment")
    p.add_argument("--timeout", type=int, default=300)
    p.add_argument("--report", type=Path, required=True)
    p.add_argument("--confirm-disposable-test-project", action="store_true", required=True)
    cfg = p.parse_args()
    require(120 <= cfg.timeout <= 600, "timeout must be 120–600 seconds")
    require(cfg.report.is_absolute() and not cfg.report.exists(), "new absolute report path required")
    require(not cfg.report.is_relative_to(ROOT), "report must be outside repository")
    schemas = Schemas()
    db = Database()
    guard = db.guard(cfg.project,cfg.worker)
    require(guard["database"] == "quantdesk_m03_test" and guard["migration"] == MIGRATION and guard["worker"] is True and guard["active"] == guard["pending"] == 0 and (guard["name"] or "").startswith("P9B8-"), "database, migration, worker, disposable project or idle guard failed")
    client = Client(cfg.origin,cfg.ca_file,session_cookies(getpass.getpass("Local PLAYER Cookie header (QuantDesk.Session only; never share): ")))
    client.request("GET", "/api/me")
    workspace = client.request("GET", f"/api/research/projects/{cfg.project}/workspace")
    require(workspace["project"]["name"] == guard["name"] and workspace["project"]["currentRevisionId"] == guard["revision"], "API and PostgreSQL project disagree")
    client.csrf = client.request("GET", "/api/auth/csrf")["csrfToken"]
    client.request("GET", f"/api/research/projects/{cfg.project}/workspace", (401,403,302), authenticated=False)
    # Rejected mutation is intentionally empty and lacks CSRF; must fail before saving.
    rejected = client.request("PUT", f"/api/research/projects/{cfg.project}/workspace", (400,), body={}, csrf=False)
    require(rejected.get("code") == "INVALID_CSRF_TOKEN", "missing CSRF not rejected by CSRF guard")
    cases = ["success", "success", "failure", "cancel"] + (["timeout"] if cfg.include_timeout else [])
    with cfg.report.open("x", encoding="utf-8") as log:
        for i, name in enumerate(cases):
            record = run_case(client,schemas,db,cfg,name,cfg.expect_cold and i == 0)
            log.write(json.dumps(record) + "\n")
            log.flush()
            print(f"PASS {name} {record['endToEndMs']} ms", flush=True)
        log.write(json.dumps({"marker":"M05_P9B8_RESTRICTED_NATIVE_SMOKE_OK","cases":len(cases)})+"\n")
    print("M05_P9B8_RESTRICTED_NATIVE_SMOKE_OK", flush=True)


if __name__ == "__main__":
    try:
        main()
    except (Failure, ValueError, KeyError, OSError, subprocess.SubprocessError) as exc:
        # Only intentional Failure messages are safe to print (no raw response, SQL or cookie).
        print(str(exc) if isinstance(exc, Failure) else f"acceptance stopped: {type(exc).__name__}", file=sys.stderr)
        sys.exit(1)
