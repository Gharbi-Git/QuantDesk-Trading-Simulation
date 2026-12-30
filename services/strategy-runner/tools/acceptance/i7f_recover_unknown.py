"""Verify or recover one existing unknown-launch attempt using the native journal.
No SQL writes, no new executions, no manual native cleanup, no automatic retries.
"""
import argparse
import getpass
import json
from pathlib import Path
import subprocess
import sys
import time
import warnings

import i67_native as n

q = n.q


def identity(a, audit, cfg):
    q.require(a and audit and a['execution'] == cfg.execution and
              a['attempt'] == cfg.attempt == audit['attemptId'] and
              a['project'] == cfg.project and a['worker'] == cfg.worker and
              audit['worker'] == cfg.worker and a['attempts'] == audit['attempts'] == 1,
              'not the specified exclusive pilot attempt')
    q.require(a['fence'] == 2 and a['quarantined'] is True and
              audit['starts'] == 0 and audit['runGrants'] > 0,
              'not an unknown-launch fenced attempt')


def preflight(a, audit, cfg):
    identity(a, audit, cfg)
    q.require(a['state'] == 'RECONCILING' and a['released'] is False and
              a['leaseExpired'] is True and a['active'] == a['pending'] == 1 and
              a['result'] is None and not a['grantActive'],
              'recovery authority not yet available; preserve evidence')


def verify(a, audit, cfg):
    identity(a, audit, cfg)
    q.require(a['released'] is True and a['active'] == a['pending'] == 0,
              'fenced capacity not released')
    expected = {'USER_CANCELLED': 'CANCELLED', 'DEADLINE_EXCEEDED': 'TIMED_OUT'}.get(a['stopReason'], 'FAILED')
    r = a['result']
    q.require(a['state'] == expected and r and r['state'] == expected and
              r['executionId'] == cfg.execution and r.get('stopReason') == a['stopReason'],
              'terminal result or stop reason mismatch')
    q.require(r['process'] == {'launched': None, 'launchStatus': 'UNKNOWN'},
              'recovery invented process history')
    q.require(r['output'] == {'status': 'UNAVAILABLE', 'reason': 'COLLECTION_FAILED',
                              'stdout': {'capturedBytes': 0}, 'stderr': {'capturedBytes': 0}} and
              r['resourceUsage'] == {} and r['diagnostics'] == [] and
              r['structuredResults'] == {'status': 'DISABLED', 'metrics': [], 'tables': [], 'charts': []} and
              r['artifacts'] == {'status': 'DISABLED', 'entries': []},
              'recovery fabricated output or usage')
    if expected == 'FAILED':
        q.require(r['error']['code'] == 'INFRASTRUCTURE_FAILURE' and r['error']['retryable'] is False,
                  'unknown launch is not a retryable process failure')
    else:
        q.require('error' not in r, 'recovery rewrote a committed stop')
    d = a['deliveries']
    grants = {x['id']: x for x in d if x['operation'] == 'recoverGrant' and x['ack'] and x['fence'] == 1}
    proofs = [x for x in d if x['operation'] == 'recovered' and x['ack']]
    q.require(len(proofs) == 1 and proofs[0]['fence'] == 1, 'unique acknowledged recovery proof missing')
    proof = proofs[0]
    q.require(proof['id'].endswith('-evidence') and proof['id'][:-9] in grants, 'recovery proof not bound to grant')
    grant = grants[proof['id'][:-9]]
    delta = (n.i5.timestamp(proof['at']) - n.i5.timestamp(grant['at'])).total_seconds()
    q.require(0 <= delta < 60, 'proof outside recovery grant window')
    return {'executionId': cfg.execution, 'attemptId': cfg.attempt, 'state': expected,
            'launchStatus': 'UNKNOWN', 'fence': 2, 'recoveryGrant': grant['id'],
            'recoveryAcknowledged': True}


def proof_payload(db, cfg):
    a = q.guid(cfg.attempt)
    rows = db.query(f"""SELECT COALESCE(json_agg(json_build_object(
        'outcome',p->'outcome','cleanupMethod',p->'cleanupObservation'->'method',
        'sandboxRemoved',p->'sandboxRemoved','sourceDisposed',p->'sourceDisposed',
        'requiresReconciliation',p->'requiresReconciliation')),'[]'::json)
        FROM (SELECT convert_from(payload,'UTF8')::jsonb AS p
        FROM research_worker_deliveries WHERE attempt_id='{a}' AND operation='recovered'
        AND acknowledged) x""")
    q.require(rows == [{'outcome': 'RecoveredAfterWorkerLoss', 'cleanupMethod': 'RECOVERY_INVENTORY_ABSENT',
                         'sandboxRemoved': True, 'sourceDisposed': True, 'requiresReconciliation': False}],
              'native absence evidence not established')


def client(cfg, guard):
    # Fail rather than falling back to visible cookie entry. No clipboard access.
    with warnings.catch_warnings():
        warnings.simplefilter('error', getpass.GetPassWarning)
        raw = getpass.getpass('Paste fresh local PLAYER session cookie (hidden): ').strip()
    q.require(raw, 'session cookie required')
    c = q.Client(cfg.origin, cfg.ca_file, q.session_cookies(raw if raw.startswith('QuantDesk.Session=') else 'QuantDesk.Session='+raw))
    c.request('GET', '/api/me')
    w = c.request('GET', f'/api/research/projects/{cfg.project}/workspace')
    q.require(w['project']['name'] == guard['name'] and w['project']['currentRevisionId'] == guard['revision'],
              'API and database disagree')
    return c


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--execution', type=q.guid, required=True)
    p.add_argument('--attempt', type=q.guid, required=True)
    p.add_argument('--project', type=q.guid, required=True)
    p.add_argument('--worker', type=q.identifier, default='quantdesk-worker-01')
    p.add_argument('--origin', default='https://localhost:7257'); p.add_argument('--ca-file')
    p.add_argument('--report', type=Path, required=True)
    p.add_argument('--timeout', type=int, default=180)
    p.add_argument('--confirm-disposable-test-project', action='store_true', required=True)
    p.add_argument('--start-existing-worker', action='store_true', help='authorize one existing stopped worker start; no recreate or retries')
    cfg = p.parse_args()
    q.require(60 <= cfg.timeout <= 600 and cfg.report.is_absolute() and not cfg.report.exists() and
              not cfg.report.resolve().is_relative_to(q.ROOT), 'invalid timeout/report')
    db = q.Database(); schemas = q.Schemas(); guard = db.guard(cfg.project, cfg.worker)
    q.require(guard['database'] == 'quantdesk_m03_test' and guard['migration'] == q.MIGRATION and
              guard['worker'] is True and (guard['name'] or '').startswith('P9B8-'), 'not established pilot')
    a = n.snapshot(db, cfg.execution); audit = db.audit(cfg.execution, cfg.worker)
    identity(a, audit, cfg)
    if a['state'] not in q.TERMINAL:
        preflight(a, audit, cfg)
        q.require(cfg.start_existing_worker, 'explicit --start-existing-worker required for recovery')
        n.sole_owner(stopped=True)
    else:
        q.require(not cfg.start_existing_worker, 'already settled; use verify-only without --start-existing-worker')
        verify(a, audit, cfg)
        n.sole_owner()
    c = client(cfg, guard)
    with cfg.report.open('x', encoding='utf-8') as out:
        if a['state'] not in q.TERMINAL:
            # Revalidate after login; preserve old journal, worker image, and all mounts.
            preflight(n.snapshot(db, cfg.execution), db.audit(cfg.execution, cfg.worker), cfg)
            n.sole_owner(stopped=True)
            n.log_record(out, {'stage': 'preflight', 'executionId': cfg.execution, 'attemptId': cfg.attempt, 'fence': 2})
            n.docker('start', n.WORKER_CONTAINER)
        until = time.monotonic() + cfg.timeout
        while time.monotonic() < until:
            a = n.snapshot(db, cfg.execution); audit = db.audit(cfg.execution, cfg.worker)
            identity(a, audit, cfg)
            q.require(n.docker('inspect', n.WORKER_CONTAINER, '--format', '{{.State.Status}}') == 'running',
                      'worker exited during recovery; preserve evidence; no automatic retry')
            if a['state'] in q.TERMINAL:
                record = verify(a, audit, cfg); proof_payload(db, cfg)
                n.check_public(c, schemas, cfg.execution, db)
                n.sole_owner()
                clean = n.host.audit(n.WORKER_CONTAINER)
                record['hostAudit'] = clean
                n.log_record(out, record)
                n.log_record(out, {'marker': 'M05_I7F_UNKNOWN_LAUNCH_RECOVERY_OK'})
                return
            q.require(a['state'] == 'RECONCILING' and a['active'] == a['pending'] == 1,
                      'unexpected concurrent work or state change')
            time.sleep(1)
        raise q.Failure('recovery not settled within bound; preserve evidence')


if __name__ == '__main__':
    try:
        main()
    except (q.Failure, ValueError, KeyError, TypeError, OSError, subprocess.SubprocessError, getpass.GetPassWarning, EOFError) as exc:
        print(str(exc) if isinstance(exc, q.Failure) else 'recovery stopped: '+type(exc).__name__, file=sys.stderr)
        sys.exit(1)
