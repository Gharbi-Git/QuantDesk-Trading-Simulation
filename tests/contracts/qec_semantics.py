"""Pure QEC 1.0 semantic reference rules; inputs must pass JSON Schema first.
No authorization, persistence, filesystem access, or process execution.
"""
import json
import unicodedata
from datetime import datetime

KIB = 1024
MIB = KIB * KIB
BASE = {'python-entrypoint', 'process-output', 'cancellation'}

class SemanticError(ValueError):
    pass

def require(condition, code):
    if not condition:
        raise SemanticError(code)

def encoded(value):
    try:
        return json.dumps(value, ensure_ascii=False, allow_nan=False,
                          separators=(',', ':')).encode('utf-8')
    except (ValueError, UnicodeError, RecursionError) as exc:
        raise SemanticError('JSON_ENCODING') from exc

def size(text):
    try:
        return len(text.encode('utf-8'))
    except UnicodeError as exc:
        raise SemanticError('JSON_ENCODING') from exc

def bounded_tree(value, max_depth, max_nodes=None, container_limit=None):
    stack = [(value, 0)]
    count = 0
    while stack:
        node, depth = stack.pop()
        count += 1
        require(depth <= max_depth, 'JSON_DEPTH')
        require(max_nodes is None or count <= max_nodes, 'JSON_NODES')
        if isinstance(node, (dict, list)):
            require(container_limit is None or len(node) <= container_limit, 'JSON_CONTAINER')
            if isinstance(node, dict):
                if container_limit is not None:
                    require(all(size(k) <= 128 for k in node), 'PARAMETER_KEY_BYTES')
                children = node.values()
            else:
                children = node
            stack.extend((child, depth + 1) for child in children)
        elif isinstance(node, str) and container_limit is not None:
            require(size(node) <= 8*KIB, 'PARAMETER_STRING_BYTES')

def parameters(value):
    bounded_tree(value, 16, 2048, 128)
    require(len(encoded(value)) <= 64*KIB, 'PARAMETER_BYTES')

def unique(items, key, code):
    values = [key(item) for item in items]
    require(len(set(values)) == len(values), code)

def path(value):
    parts = value.split('/')
    require(size(value) <= 512 and len(parts) <= 16, 'PATH_BOUNDS')
    require(all(size(p) <= 128 for p in parts), 'PATH_BOUNDS')
    require(unicodedata.normalize('NFC', value) == value, 'PATH_NORMALIZATION')
    reserved = {'CON','PRN','AUX','NUL','CONIN$','CONOUT$'} | {f'{p}{n}' for p in ('COM','LPT') for n in '123456789¹²³'}
    require(all(p and p not in ('.','..') and not p.endswith(('.', ' ')) and
                p.split('.')[0].rstrip(' ').upper() not in reserved and
                not any(c in '<>:"\\|?*' or ord(c) < 32 or ord(c)==127 for c in p)
                for p in parts), 'PATH_UNSAFE')
    return value.casefold()

def dataset_aliases(items):
    unique(items, lambda d:d['alias'], 'DATASET_ALIAS_DUPLICATE')

def submission(value, enabled_modes=None, enabled_capabilities=None):
    require(len(encoded(value)) <= 128*KIB, 'SUBMISSION_BYTES')
    parameters(value.get('parameters', {}))
    dataset_aliases(value.get('datasets', []))
    if enabled_modes is not None:
        require(value['mode'] in enabled_modes, 'MODE_UNAVAILABLE')
    if enabled_capabilities is not None:
        if value.get('parameters'):
            require('structured-parameters' in enabled_capabilities, 'CAPABILITY_UNAVAILABLE')
        if value.get('datasets'):
            require('dataset-inputs' in enabled_capabilities, 'CAPABILITY_UNAVAILABLE')

def resource_limits(limits):
    require(limits['maxArtifactFileBytes'] <= limits['maxArtifactBytes'] <= limits['writableBytes'], 'ARTIFACT_LIMIT_ORDER')
    require((limits['maxDatasetBytes']==0) == (limits['maxDatasetCount']==0), 'DATASET_LIMIT_CONSISTENCY')
    a = [limits[k] for k in ('maxArtifactBytes','maxArtifactFileBytes','maxArtifactCount')]
    require(all(a) or not any(a), 'ARTIFACT_LIMIT_CONSISTENCY')

def specification(value):
    source = value['source']; path(source['entryPointPath'])
    require(source['archiveSizeBytes'] <= 8*MIB, 'SOURCE_ARCHIVE_BYTES')
    parameters(value['parameters']); dataset_aliases(value['datasets'])
    limits = value['resources']['limits']; resource_limits(limits)
    caps = set(value['requiredCapabilities'])
    require(BASE <= caps, 'BASE_CAPABILITIES')
    if value['parameters']:
        require('structured-parameters' in caps, 'PARAMETER_CAPABILITY')
    if value['datasets']:
        require('dataset-inputs' in caps, 'DATASET_CAPABILITY')
    require(len(value['datasets']) <= limits['maxDatasetCount'], 'DATASET_COUNT')
    require(sum(d['sizeBytes'] for d in value['datasets']) <= limits['maxDatasetBytes'], 'DATASET_BYTES')
    require(('dataset-inputs' in caps) or limits['maxDatasetCount']==0, 'DATASET_POLICY_DISABLED')
    require(('file-artifacts' in caps) or limits['maxArtifactCount']==0, 'ARTIFACT_POLICY_DISABLED')
    managed={'MODEL':'managed-model','BACKTEST':'managed-backtest','SIMULATION':'managed-simulation'}
    if value['mode'] in managed:
        require(managed[value['mode']] in caps, 'MODE_CAPABILITY')

def dt(v):
    # The schema has already checked RFC 3339 UTC. Keep arbitrary fractional
    # precision rather than silently rounding timestamps to microseconds.
    from fractions import Fraction
    whole, _, frac = v[:-1].partition('.')
    stamp = datetime.fromisoformat(whole + '+00:00')
    delta = stamp - datetime(1970,1,1,tzinfo=stamp.tzinfo)
    return Fraction(delta.days*86400 + delta.seconds) + (Fraction(int(frac),10**len(frac)) if frac else 0)

def ordered(value, keys, code='TIMESTAMP_ORDER'):
    times = [dt(value[k]) for k in keys if k in value]
    require(all(a <= b for a,b in zip(times,times[1:])), code)

def job(value):
    specification(value['specification'])
    require(dt(value['dispatchedAt']) < dt(value['leaseExpiresAt']) <= dt(value['executionDeadlineAt']), 'JOB_LEASE_ORDER')
    require(dt(value['dispatchedAt']) < dt(value['preparationDeadlineAt']) <= dt(value['executionDeadlineAt']), 'JOB_DEADLINE_ORDER')

def status(value):
    ordered(value, ['submittedAt','startedAt','stateChangedAt','completedAt'])
    if 'completedAt' in value:
        require(dt(value['stateChangedAt']) == dt(value['completedAt']), 'TERMINAL_TIMESTAMP')
    if 'stopRequestedAt' in value:
        require(dt(value['submittedAt']) <= dt(value['stopRequestedAt']) <= dt(value['stateChangedAt']), 'STOP_TIMESTAMP')

def lease(value):
    require(dt(value['serverTime']) < dt(value['leaseExpiresAt']), 'LEASE_EXPIRY')
    if 'stopDirective' in value:
        require(dt(value['stopDirective']['requestedAt']) <= dt(value['serverTime']), 'STOP_TIMESTAMP')
    if 'finalizationDeadlineAt' in value:
        require(dt(value['serverTime']) < dt(value['finalizationDeadlineAt']), 'FINALIZATION_DEADLINE')

def error(value):
    require(size(value['message']) <= 1024, 'ERROR_MESSAGE_BYTES')
    if 'field' in value:
        require(size(value['field']) <= 256, 'ERROR_FIELD_BYTES')

def diagnostic(value):
    require(size(value['message']) <= 1024, 'DIAGNOSTIC_MESSAGE_BYTES')
    if 'location' in value: path(value['location']['path'])

def json_equal(a, b):
    # Do not confuse JSON booleans with numbers as Python equality does.
    if isinstance(a, bool) or isinstance(b, bool):
        return type(a) is type(b) and a == b
    if isinstance(a, dict) and isinstance(b, dict):
        return a.keys() == b.keys() and all(json_equal(a[k], b[k]) for k in a)
    if isinstance(a, list) and isinstance(b, list):
        return len(a) == len(b) and all(json_equal(x,y) for x,y in zip(a,b))
    return a == b

def event(value):
    require(len(encoded(value)) <= MIB, 'EVENT_BYTES')
    if value['type'] in ('STDOUT','STDERR'):
        require(size(value['payload']['text']) <= 16*KIB, 'LOG_CHUNK_BYTES')
    if value['type']=='DIAGNOSTIC': diagnostic(value['payload']['diagnostic'])

def event_page(value, after):
    require(len(encoded(value)) <= 2*MIB, 'PAGE_BYTES')
    earliest, latest = value['earliestAvailableSequence'], value['latestSequence']
    require(earliest <= latest+1, 'REPLAY_BOUNDS')
    require(earliest-1 <= after <= latest, 'REPLAY_CURSOR')
    events = value['events']
    for i,e in enumerate(events, after+1):
        event(e)
        require(e['executionId'] == value['executionId'], 'EVENT_EXECUTION_ID')
        require(e['eventSequence'] == i and i <= latest, 'EVENT_SEQUENCE')
    end = after + len(events)
    require(value['nextAfterSequence']==end, 'REPLAY_NEXT_CURSOR')
    require(value['hasMore']==(end<latest), 'REPLAY_HAS_MORE')
    require(events or end==latest, 'REPLAY_EMPTY_PAGE')

def descriptors(value):
    for kind,key in [('metrics','metricId'),('tables','tableId'),('charts','chartId')]:
        unique(value.get(kind,[]),lambda x:x[key],'DUPLICATE_'+key.upper())
    for metric in value.get('metrics',[]):
        if 'currency' in metric:
            require(metric['unit']==metric['currency'], 'CURRENCY_UNIT')
    for table in value.get('tables',[]):
        unique(table.get('columns',[]),lambda x:x['name'],'DUPLICATE_COLUMN')
        for column in table.get('columns',[]):
            if 'currency' in column:
                require(column.get('unit')==column['currency'], 'CURRENCY_UNIT')
    require(len(encoded(value)) <= 128*KIB, 'DESCRIPTOR_BYTES')

def user_results(value):
    bounded_tree(value,16)
    require(len(encoded(value)) <= 256*KIB, 'STRUCTURED_BYTES')
    descriptors(value)
    for d in value.get('tables',[])+value.get('charts',[]):
        path(d['relativePath'])

def artifacts(entries, limits):
    unique(entries,lambda e:path(e['relativePath']),'ARTIFACT_PATH_DUPLICATE')
    paths = {path(e['relativePath']) for e in entries}
    require(not any('/'.join(p.split('/')[:i]) in paths for p in paths for i in range(1,len(p.split('/')))), 'ARTIFACT_PATH_CONFLICT')
    require(not any(p=='quantdesk-results.json' for p in paths), 'RESERVED_ARTIFACT')
    require(len(entries)<=limits['maxArtifactCount'],'ARTIFACT_COUNT')
    require(all(e['sizeBytes']<=limits['maxArtifactFileBytes'] for e in entries),'ARTIFACT_FILE_BYTES')
    require(sum(e['sizeBytes'] for e in entries)<=limits['maxArtifactBytes'],'ARTIFACT_BYTES')

def output_budget(value, limits):
    require(sum(value[k]['capturedBytes'] for k in ('stdout','stderr')) <= limits['maxOutputBytes'], 'OUTPUT_BYTES')

def references(value, entries, key):
    by_id={a[key]:a for a in entries}
    for kind,allowed in [('tables',{'text/csv','application/vnd.apache.parquet'}),('charts',{'image/png'})]:
        for d in value.get(kind,[]):
            require(d[key] in by_id,'ARTIFACT_REFERENCE')
            require(by_id[d[key]]['mediaType'] in allowed,'ARTIFACT_MEDIA_TYPE')

def result(value, expected_specification=None):
    require(len(encoded(value))<=MIB,'RESULT_BYTES')
    r=value['reproducibility']; limits=r['resources']['limits']; resource_limits(limits)
    parameters(r['parameters']); dataset_aliases(r['datasets']); path(r['source']['entryPointPath'])
    ordered(value,['submittedAt','completedAt'])
    p=value['process']; ordered(p,['startedAt','exitedAt'])
    for k in ('startedAt','exitedAt'):
        if k in p:
            require(dt(value['submittedAt'])<=dt(p[k])<=dt(value['completedAt']),'PROCESS_TIMESTAMP')
    output_budget(value['output'],limits)
    entries=value['artifacts']['entries']; artifacts(entries,limits)
    unique(entries,lambda a:a['artifactId'],'ARTIFACT_ID_DUPLICATE')
    for a in entries:
        require(dt(value['submittedAt'])<=dt(a['createdAt'])<=dt(value['completedAt']),'ARTIFACT_TIMESTAMP')
    descriptors(value['structuredResults']); references(value['structuredResults'],entries,'artifactId')
    unique(value['diagnostics'],lambda d:d['diagnosticId'],'DIAGNOSTIC_ID_DUPLICATE')
    for d in value['diagnostics']: diagnostic(d)
    if 'error' in value: error(value['error'])
    if expected_specification is not None:
        s=expected_specification
        for k in ('mode','environment','resources','parameters'):
            require(json_equal(r[k],s[k]),'REPRODUCIBILITY_MISMATCH')
        require(r['source']=={k:v for k,v in s['source'].items() if k not in ('archiveRef','archiveSizeBytes')},'REPRODUCIBILITY_MISMATCH')
        require(r['datasets']==[{k:v for k,v in d.items() if k not in ('contentRef','sizeBytes')} for d in s['datasets']],'REPRODUCIBILITY_MISMATCH')
        caps=set(s['requiredCapabilities'])
        for field,cap in [('artifacts','file-artifacts'),('structuredResults','structured-results')]:
            require(cap in caps or value[field]['status']=='DISABLED','RESULT_CAPABILITY')

def terminal_report(value, expected_specification=None):
    require(len(encoded(value))<=MIB,'REPORT_BYTES')
    p=value['payload']; ordered(p['process'],['startedAt','exitedAt'])
    evidence=p['cleanupEvidence']; verified=dt(evidence['verifiedAt'])
    require(verified<=dt(value['observedAt']),'CLEANUP_TIMESTAMP')
    if 'exitedAt' in p['process']:
        require(dt(p['process']['exitedAt'])<=verified,'CLEANUP_TIMESTAMP')
    require(not(p['process']['launched'] and evidence['sandboxDisposition']=='NEVER_CREATED'),'CLEANUP_CONTRADICTION')
    if 'error' in p: error(p['error'])
    for d in p['diagnostics']: diagnostic(d)
    unique(p['diagnostics'],lambda d:d['diagnosticId'],'DIAGNOSTIC_ID_DUPLICATE')
    entries=p['artifacts']['entries']
    unique(entries,lambda a:path(a['relativePath']),'ARTIFACT_PATH_DUPLICATE')
    unique(entries,lambda a:a['storageRef'],'STORAGE_REF_DUPLICATE')
    doc=p['structuredResults'].get('document')
    if doc is not None:
        user_results(doc); references(doc,entries,'relativePath')
    if expected_specification is not None:
        limits=expected_specification['resources']['limits']; artifacts(entries,limits); output_budget(p['output'],limits)
        caps=set(expected_specification['requiredCapabilities'])
        for field,cap in [('artifacts','file-artifacts'),('structuredResults','structured-results')]:
            require(cap in caps or p[field]['status']=='DISABLED','RESULT_CAPABILITY')
