"""Run directly from any directory; test-only semantic reference suite."""
from copy import deepcopy
import sys
from jsonschema import Draft202012Validator, FormatChecker
from referencing import Registry, Resource
from validate_qec import ROOT, SCHEMAS, FIXTURES, read_json
import qec_semantics as q

schemas={s['$id']:s for p in SCHEMAS.glob('*/v1/research-execution-*.schema.json') for s in [read_json(p)]}
registry=Registry().with_resources((sid,Resource.from_contents(s)) for sid,s in schemas.items())
validators={sid:Draft202012Validator(s,registry=registry,format_checker=FormatChecker()) for sid,s in schemas.items()}
manifest={c['file'].split('/')[-1]:c['schema'] for p in FIXTURES.glob('manifest-*.json') for c in read_json(p) if c['valid']}
passed=failed=0

def fixture(name):
    return read_json(FIXTURES/'valid'/(name+'.json'))

def run(label,name,check,mutate=None,expected=None):
    global passed,failed
    value=fixture(name)
    try:
        if mutate: mutate(value)
        # Negative semantic examples MUST remain structurally valid.
        validators[manifest[name+'.json']].validate(value)
        try: check(value)
        except q.SemanticError as exc:
            if str(exc)!=expected: raise AssertionError(f'expected {expected}, got {exc}') from exc
        else:
            if expected: raise AssertionError(f'expected {expected}, accepted')
        passed+=1; print('PASS',label)
    except Exception as exc:
        failed+=1; print('FAIL',label,str(exc))

def setat(value, keys, new):
    for k in keys[:-1]: value=value[k]
    value[keys[-1]]=new

def change(*keys,value): return lambda x:setat(x,keys,value)

def case(name,check,label,expected,*keys,value):
    run(label,name,check,change(*keys,value=value),expected)

def main():
    # Positive fixtures are independent examples, not one historical execution.
    for n in ('submission-minimal','submission-dataset-parameters','submission-reserved-mode-structurally-valid'):
        run(n,n,q.submission)
    for n in ('job-script','job-uppercase-entrypoint'):run(n,n,q.job)
    run('specification-script','specification-script',q.specification)
    for n in ('status-queued','status-succeeded','status-queued-cancelled'):run(n,n,q.status)
    for n in ('c-lease-running','c-lease-stopping','c-lease-finalizing'):run(n,n,q.lease)
    for n in ('b-event-stdout','b-event-stderr','b-event-diagnostic'):run(n,n,q.event)
    run('page contiguous','b-page',lambda x:q.event_page(x,1))
    run('page empty at end','b-page-empty',lambda x:q.event_page(x,8))
    for n in ('b-user-results','b-user-results-empty'):run(n,n,q.user_results)
    for n in ('b-result-script','b-result-rich','b-result-failed','b-result-partial','b-result-queued-cancel','b-result-timeout'):run(n,n,q.result)
    for n in ('c-report-terminal_proposal','c-terminal-cancelled','c-terminal-preparation-failure','c-terminal-rich'):run(n,n,q.terminal_report)
    run('result matches accepted spec','b-result-script',lambda x:q.result(x,fixture('specification-script')))
    run('terminal report matches accepted budgets','c-report-terminal_proposal',lambda x:q.terminal_report(x,fixture('specification-script')))
    run('SCRIPT supported','submission-minimal',lambda x:q.submission(x,{'SCRIPT'},q.BASE))
    run('reserved mode rejected','submission-reserved-mode-structurally-valid',lambda x:q.submission(x,{'SCRIPT'},q.BASE),expected='MODE_UNAVAILABLE')
    run('optional capabilities disabled','submission-dataset-parameters',lambda x:q.submission(x,{'SCRIPT'},q.BASE),expected='CAPABILITY_UNAVAILABLE')
    # Parameters: multibyte counts, total size, depth and nodes.
    n='submission-minimal'
    case(n,q.submission,'key UTF8 bytes','PARAMETER_KEY_BYTES','parameters',value={'é'*65:1})
    case(n,q.submission,'string UTF8 bytes','PARAMETER_STRING_BYTES','parameters',value={'a':'é'*4097})
    case(n,q.submission,'parameter total bytes','PARAMETER_BYTES','parameters',value={str(i):'x'*8192 for i in range(9)})
    v=0
    for _ in range(17):v=[v]
    case(n,q.submission,'parameter depth','JSON_DEPTH','parameters',value={'v':v})
    case(n,q.submission,'parameter nodes','JSON_NODES','parameters',value={'v':[[0]*128 for _ in range(17)]})
    n='submission-dataset-parameters'
    d=fixture(n)['datasets'][0]
    case(n,q.submission,'alias collision','DATASET_ALIAS_DUPLICATE','datasets',value=[d,{**d,'datasetId':'dataset-002'}])
    n='specification-script'
    def dataset_spec(x):
        x['datasets']=[{**d,'contentRef':'content-001','contentDigest':'sha256:'+'a'*64,'sizeBytes':129,'schemaRef':'schema-001','provenanceRef':'provenance-001'}]
        x['requiredCapabilities'].append('dataset-inputs')
        x['resources']['limits'].update(maxDatasetBytes=128,maxDatasetCount=1)
    run('dataset aggregate budget',n,q.specification,dataset_spec,'DATASET_BYTES')
    def dataset_count(x):
        dataset_spec(x); x['resources']['limits']['maxDatasetBytes']=1024
        x['datasets'].append({**x['datasets'][0],'alias':'another'})
    run('dataset count budget',n,q.specification,dataset_count,'DATASET_COUNT')
    def dataset_cap(x):dataset_spec(x);x['requiredCapabilities'].remove('dataset-inputs')
    run('dataset capability',n,q.specification,dataset_cap,'DATASET_CAPABILITY')
    case(n,q.specification,'parameter capability','PARAMETER_CAPABILITY','parameters',value={'x':1})
    case(n,q.specification,'inconsistent dataset limits','DATASET_LIMIT_CONSISTENCY','resources','limits','maxDatasetBytes',value=1)
    case(n,q.specification,'inconsistent artifact limits','ARTIFACT_LIMIT_CONSISTENCY','resources','limits','maxArtifactBytes',value=1)
    case(n,q.specification,'artifact exceeds total','ARTIFACT_LIMIT_ORDER','resources','limits','maxArtifactFileBytes',value=1)
    case(n,q.specification,'reserved source path','PATH_UNSAFE','source','entryPointPath',value='src/CON.py')
    case(n,q.specification,'path component byte length','PATH_BOUNDS','source','entryPointPath',value='é'*65+'.py')
    case(n,q.specification,'non-normalized path','PATH_NORMALIZATION','source','entryPointPath',value='src/e\u0301.py')
    case('job-script',q.job,'expired dispatch lease','JOB_LEASE_ORDER','leaseExpiresAt',value='2026-11-30T16:59:59Z')
    case('job-script',q.job,'preparation after absolute deadline','JOB_DEADLINE_ORDER','preparationDeadlineAt',value='2026-11-30T17:03:00Z')
    case('status-succeeded',q.status,'start before submission','TIMESTAMP_ORDER','startedAt',value='2026-11-30T16:59:59Z')
    case('status-succeeded',q.status,'terminal timestamp differs','TERMINAL_TIMESTAMP','completedAt',value='2026-11-30T17:00:06Z')
    case('status-queued-cancelled',q.status,'stop timestamp invalid','STOP_TIMESTAMP','stopRequestedAt',value='2026-11-30T16:59:59Z')
    case('c-lease-running',q.lease,'expired renewal','LEASE_EXPIRY','leaseExpiresAt',value='2026-11-30T17:00:04Z')
    case('c-lease-stopping',q.lease,'future stop directive','STOP_TIMESTAMP','stopDirective','requestedAt',value='2026-11-30T17:00:06Z')
    case('c-lease-finalizing',q.lease,'past finalization deadline','FINALIZATION_DEADLINE','finalizationDeadlineAt',value='2026-11-30T17:00:03Z')
    case('b-event-stdout',q.event,'multibyte stdout overflow','LOG_CHUNK_BYTES','payload','text',value='é'*8193)
    n='b-page'; check=lambda x:q.event_page(x,1)
    case(n,check,'event sequence gap','EVENT_SEQUENCE','events',1,'eventSequence',value=4)
    case(n,check,'event foreign execution','EVENT_EXECUTION_ID','events',0,'executionId',value='execution-other')
    case(n,check,'wrong next cursor','REPLAY_NEXT_CURSOR','nextAfterSequence',value=4)
    case(n,check,'wrong hasMore','REPLAY_HAS_MORE','hasMore',value=False)
    run('cursor before retained range',n,lambda x:q.event_page(x,0),change('earliestAvailableSequence',value=2),'REPLAY_CURSOR')
    run('cursor beyond high water',n,lambda x:q.event_page(x,9),expected='REPLAY_CURSOR')
    run('empty page skips events','b-page-empty',lambda x:q.event_page(x,7),change('nextAfterSequence',value=7),'REPLAY_HAS_MORE')
    n='b-user-results'; m=fixture(n)['metrics'][0]
    case(n,q.user_results,'duplicate metrics','DUPLICATE_METRICID','metrics',value=[m,{**m,'name':'other'}])
    case(n,q.user_results,'currency unit mismatch','CURRENCY_UNIT','metrics',0,'unit',value='percent')
    n='b-result-rich'; a=fixture(n)['artifacts']['entries']
    case(n,q.result,'dangling artifact reference','ARTIFACT_REFERENCE','structuredResults','tables',0,'artifactId',value='artifact-missing')
    case(n,q.result,'chart refers to csv','ARTIFACT_MEDIA_TYPE','structuredResults','charts',0,'artifactId',value='artifact-001')
    case(n,q.result,'duplicate artifact ID','ARTIFACT_ID_DUPLICATE','artifacts','entries',1,'artifactId',value='artifact-001')
    case(n,q.result,'case-fold path collision','ARTIFACT_PATH_DUPLICATE','artifacts','entries',1,'relativePath',value='TRADES.CSV')
    case(n,q.result,'artifact parent path conflict','ARTIFACT_PATH_CONFLICT','artifacts','entries',1,'relativePath',value='trades.csv/chart.png')
    case(n,q.result,'artifact file budget','ARTIFACT_FILE_BYTES','artifacts','entries',0,'sizeBytes',value=33554433)
    def aggregate(x):x['reproducibility']['resources']['limits'].update(maxArtifactBytes=200,maxArtifactFileBytes=128)
    run('aggregate artifact budget',n,q.result,aggregate,'ARTIFACT_BYTES')
    case(n,q.result,'artifact count budget','ARTIFACT_COUNT','reproducibility','resources','limits','maxArtifactCount',value=1)
    case(n,q.result,'artifact timestamp','ARTIFACT_TIMESTAMP','artifacts','entries',0,'createdAt',value='2026-11-30T17:00:06Z')
    case(n,q.result,'combined output budget','OUTPUT_BYTES','output','stdout','capturedBytes',value=1048577)
    case(n,q.result,'process exit before launch','TIMESTAMP_ORDER','process','exitedAt',value='2026-11-30T17:00:02Z')
    case('b-result-script',lambda x:q.result(x,fixture('specification-script')),'source revision mismatch','REPRODUCIBILITY_MISMATCH','reproducibility','source','revisionId',value='revision-099')
    case('b-result-script',lambda x:q.result(x,fixture('specification-script')),'environment mismatch','REPRODUCIBILITY_MISMATCH','reproducibility','environment','version',value='environment-002')
    case('c-terminal-rich',q.terminal_report,'duplicate staged storage ref','STORAGE_REF_DUPLICATE','payload','artifacts','entries',1,'storageRef',value='stage-1')
    case('c-terminal-rich',q.terminal_report,'missing staged reference','ARTIFACT_REFERENCE','payload','structuredResults','document','tables',0,'relativePath',value='missing.csv')
    case('c-report-terminal_proposal',q.terminal_report,'cleanup before process exit','CLEANUP_TIMESTAMP','payload','cleanupEvidence','verifiedAt',value='2026-11-30T17:00:03Z')
    run('public error bytes valid','error-revision-conflict',lambda x:q.error(x['error']))
    case('error-revision-conflict',lambda x:q.error(x['error']),'error multibyte message','ERROR_MESSAGE_BYTES','error','message',value='é'*513)
    case('error-revision-conflict',lambda x:q.error(x['error']),'error multibyte field','ERROR_FIELD_BYTES','error','field',value='é'*129)
    case('b-event-diagnostic',q.event,'diagnostic multibyte message','DIAGNOSTIC_MESSAGE_BYTES','payload','diagnostic','message',value='é'*513)
    def rich_spec():
        s=fixture('specification-script');r=fixture('b-result-rich')['reproducibility']
        s['resources']=r['resources'];s['requiredCapabilities']+=['file-artifacts','structured-results']
        q.specification(s);return s
    run('rich result matches accepted spec','b-result-rich',lambda x:q.result(x,rich_spec()))
    run('rich terminal report matches accepted spec','c-terminal-rich',lambda x:q.terminal_report(x,rich_spec()))
    def boolean_spec():
        s=fixture('specification-script');s['parameters']={'flag':True};s['requiredCapabilities'].append('structured-parameters');return s
    case('b-result-script',lambda x:q.result(x,boolean_spec()),'boolean differs from numeric parameter','REPRODUCIBILITY_MISMATCH','reproducibility','parameters',value={'flag':1})
    run('fractional lease ordering','c-lease-running',q.lease,lambda x:x.update(serverTime='2026-11-30T17:00:04.000000000000000001Z',leaseExpiresAt='2026-11-30T17:00:04.000000000000000002Z'))
    print(f'\n{passed} semantic checks passed; {failed} failures.')
    return bool(failed)

if __name__=='__main__':sys.exit(main())
