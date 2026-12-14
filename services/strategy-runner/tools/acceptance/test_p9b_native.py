"""Offline acceptance-driver tests; no native or HTTP acceptance is claimed."""
import copy
import json
import unittest
from unittest.mock import Mock, patch
import p9b_native as q


class DriverTests(unittest.TestCase):
    def test_origin_requires_explicit_loopback_https(self):
        self.assertEqual(q.origin('https://localhost:7257/'), 'https://localhost:7257')
        for bad in ('http://localhost:7257','https://example.org:7257','https://localhost:7257/path',
                    'https://u@localhost:7257','https://localhost:7257?x=y','https://localhost'):
            with self.subTest(bad=bad), self.assertRaises(q.Failure):
                q.origin(bad)

    def test_identifiers_cannot_inject_sql(self):
        for bad in ("a'; DROP TABLE x;--", 'a b', ''):
            with self.assertRaises(q.Failure):
                q.identifier(bad)
        with self.assertRaises(ValueError):
            q.guid("';DROP")

    def test_session_cookie_chunks(self):
        self.assertEqual(q.session_cookies('QuantDesk.Session=chunks-2; QuantDesk.SessionC1=one; QuantDesk.SessionC2=two'),
                         {'QuantDesk.Session':'chunks-2','QuantDesk.SessionC1':'one','QuantDesk.SessionC2':'two'})
        for bad in ('', 'other=abc', 'QuantDesk.Session=ok; other=abc'):
            with self.assertRaises(q.Failure):
                q.session_cookies(bad)

    def test_json_rejects_duplicates_and_nonfinite(self):
        for bad in ('{"a":1,"a":2}', '{"a":NaN}', '{"a":1e999}'):
            with self.assertRaises(q.Failure):
                q.parse(bad)

    def test_schema_names_and_real_fixtures(self):
        schema = q.Schemas()
        path = q.ROOT / 'contracts/fixtures/executions/research/valid'
        for kind, file, family in [('result','b-result-script.json','api'), ('event','b-event-state_changed.json','api'),
                                  ('worker-report','c-report-process_started.json','strategy'),('status','status-succeeded.json','api'),('receipt','receipt-queued.json','api')]:
            schema.check(kind,q.parse((path/file).read_bytes()),family)
        with self.assertRaises(q.Failure):
            schema.check('result',{})

    def test_db_read_only_fixed_database_and_no_shell(self):
        with patch('p9b_native.subprocess.run') as run:
            run.return_value = Mock(returncode=0,stdout='{"ok":true}\n')
            self.assertEqual(q.Database().query("SELECT json_build_object('ok',true)"), {'ok':True})
            command = run.call_args.args[0]
            self.assertEqual(command[-2:], ['-d','quantdesk_m03_test'])
            self.assertIn('BEGIN READ ONLY;',run.call_args.kwargs['input'])
            self.assertNotIn('shell',run.call_args.kwargs)

    def test_db_error_not_leaked(self):
        with patch('p9b_native.subprocess.run') as run:
            run.return_value = Mock(returncode=1,stderr='private data')
            with self.assertRaisesRegex(q.Failure,'read-only PostgreSQL audit failed'):
                q.Database().query('SELECT 1')

    def test_paginated_events_and_gap(self):
        client, schemas = Mock(), Mock()
        event = {'executionId':'x','eventSequence':1}
        def page(events,next_cursor):
            return {'executionId':'x','earliestAvailableSequence':1,'latestSequence':2,
                    'events':events,'nextAfterSequence':next_cursor,'hasMore':next_cursor<2}
        client.request.side_effect = [page([event],1),page([dict(event,eventSequence=2)],2)]
        self.assertEqual(len(q.collect_events(client,schemas,'/api/x','x',2)),2)
        client.request.side_effect = [page([dict(event,eventSequence=2)],1)]
        with self.assertRaisesRegex(q.Failure,'sequence gap'):
            q.collect_events(client,schemas,'/api/x','x',2)

    def test_paginated_events_cannot_stall(self):
        client, schemas = Mock(), Mock()
        client.request.return_value = {'executionId':'x','earliestAvailableSequence':1,'latestSequence':2,'events':[]}
        with self.assertRaisesRegex(q.Failure,'did not advance'):
            q.collect_events(client,schemas,'/api/x','x',2)

    def test_settlement_checks_fail_closed(self):
        result = {'executionId':'e','resultId':'r','state':'SUCCEEDED','reproducibility':{'source':{'revisionId':'rev','archiveDigest':'arc'},'environment':{'digest':'env'}},'process':{'launched':True,'exitCode':0},'output':{'status':'COMPLETE'}}
        status = {'executionId':'e','resultId':'r','state':'SUCCEEDED'}
        events = [{'type':'STATE_CHANGED','payload':{'state':'RUNNING'}},{'type':'STDOUT','payload':{'text':'marker'}},{'type':'RESULT_AVAILABLE'},{'type':'EXECUTION_COMPLETED'}]
        reports = [{'executionId':'e','attemptId':'a','fenceGeneration':1,'reportSequence':i,'reportId':str(i),'type':kind,'payload':payload} for i,(kind,payload) in enumerate([('PROCESS_STARTED',{}),('PROCESS_EXITED',{}),('FINALIZATION_OBSERVED',{'stage':'CLEANUP_VERIFIED'}),('TERMINAL_PROPOSAL',{'proposedState':'SUCCEEDED','process':result['process']})],1)]
        audit = {'state':'SUCCEEDED','revision':'rev','attemptId':'a','attempts':1,'claims':1,'starts':1,'ready':1,'runGrants':1,'released':True,'quarantined':False,'worker':'w','outstanding':0,'result':result,'events':len(events),'reports':reports,'prepare':0}
        def verify(a):
            q.verify(events,result,status,a,'w','rev','arc','env','SUCCEEDED','marker',False,0,Mock())
        verify(audit)
        for key,value in [('released',False),('outstanding',1),('quarantined',True),('starts',0),('ready',0),('claims',2),('prepare',1),('reports',[])]:
            with self.subTest(key=key), self.assertRaises(q.Failure):
                verify(dict(audit,**{key:value}))
        changed = copy.deepcopy(audit)
        changed['reports'][-1]['reportSequence']=99
        with self.assertRaises(q.Failure):
            verify(changed)
    def test_status_diagnostic_identifies_missing_started_at(self):
        schemas = q.Schemas()

        path = (
            q.ROOT
            / "contracts/fixtures/executions/research/valid"
            / "status-succeeded.json"
        )

        status = q.parse(path.read_bytes())

        schemas.check("status", status)

        del status["startedAt"]

        with self.assertRaisesRegex(
            q.Failure,
            "missing properties: startedAt"
        ):
            schemas.check("status", status)

    def test_public_status_matches_terminal_result(self):
        schemas = q.Schemas()
        fixtures = q.ROOT / 'contracts/fixtures/executions/research/valid'
        result = q.parse((fixtures / 'b-result-script.json').read_bytes())
        status = q.parse((fixtures / 'status-succeeded.json').read_bytes())
        for field in ('executionId', 'resultId', 'state', 'submittedAt', 'completedAt'):
            status[field] = result[field]
        status['startedAt'] = result['process']['startedAt']
        q.verify_public_status(schemas, status, result)
        wrong = dict(status, startedAt='2026-01-01T00:00:00Z')
        with self.assertRaisesRegex(q.Failure, 'status/result mismatch: startedAt'):
            q.verify_public_status(schemas, wrong, result)

if __name__ == '__main__':
    unittest.main()
