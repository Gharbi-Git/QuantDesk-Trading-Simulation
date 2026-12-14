"""Cross-language QEC fixture round trips; test only, no application execution."""
from __future__ import annotations
import argparse
from decimal import Decimal
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from jsonschema import Draft202012Validator, FormatChecker
from referencing import Registry, Resource
from validate_qec import ROOT, SCHEMAS, FIXTURES, read_json, unique_object, reject_constant, finite_float

from qec_wire_policy import read_wire, WireError

LANGUAGES = ('python', 'typescript', 'rust', 'dotnet')
MAX_SAFE = 2**53 - 1
COMPAT = ROOT / 'tests/contracts/compatibility'


def strict(text: str, *, exact: bool = False):
    return json.loads(text, object_pairs_hook=unique_object,
                      parse_float=Decimal if exact else finite_float,
                      parse_int=Decimal if exact else int,
                      parse_constant=reject_constant)


def exact_equal(a, b):
    # Exact comparison of decimal JSON numbers, not lexical or binary identity.
    # Do not confuse booleans with numbers (True == 1 in Python).
    if type(a) is not type(b):
        return False
    if isinstance(a, dict):
        return a.keys() == b.keys() and all(exact_equal(a[k], b[k]) for k in a)
    if isinstance(a, list):
        return len(a) == len(b) and all(exact_equal(x, y) for x, y in zip(a, b))
    return a == b


def checked_dump(value):
    return json.dumps(value, ensure_ascii=True, allow_nan=False, separators=(',', ':'))


def kind(schema_id):
    return schema_id.rsplit('/', 1)[-1].removeprefix('research-execution-').removesuffix('.schema.json')


def load_cases():
    schemas = {s['$id']: s for p in sorted(SCHEMAS.glob('*/v1/research-execution-*.schema.json')) if (s := read_json(p))}
    registry = Registry().with_resources((sid, Resource.from_contents(s)) for sid, s in schemas.items())
    validators = {kind(sid): Draft202012Validator(s, registry=registry, format_checker=FormatChecker())
                  for sid, s in schemas.items() if 'properties' in s}
    cases = []
    for manifest in sorted(FIXTURES.glob('manifest-*.json')):
        for c in read_json(manifest):
            if c['valid'] is not True:
                continue
            p = (ROOT / c['file']).resolve()
            if not p.is_relative_to(FIXTURES.resolve()):
                raise ValueError(f'Fixture escapes root: {p}')
            cases.append({'name': p.stem, 'schema': kind(c['schema']), 'payload': p.read_text(encoding='utf-8')})
    if len(cases) != 60 or len(validators) != 20 or {c['schema'] for c in cases} != validators.keys():
        raise ValueError('Expected 3.7A-C baseline: 60 valid fixtures spanning 20 envelope schemas. Review any baseline changes.')
    by_name = {c['name']: c for c in cases}

    def add(base, name, mutate):
        c = by_name[base]
        data = strict(c['payload'])
        mutate(data)
        cases.append({'name': name, 'schema': c['schema'], 'payload': checked_dump(data)})

    def unknown_recovered(v):
        v.update(process={'launched': None, 'launchStatus': 'UNKNOWN'},
                 output={'status': 'UNAVAILABLE', 'reason': 'COLLECTION_FAILED',
                         'stdout': {'capturedBytes': 0}, 'stderr': {'capturedBytes': 0}},
                 resourceUsage={}, error={'code': 'INFRASTRUCTURE_FAILURE',
                     'message': 'Verified recovery; launch history unknown.', 'retryable': False})
    add('b-result-failed', 'edge-recovered-unknown-launch', unknown_recovered)
    add('status-queued', 'edge-max-safe-sequences', lambda v: v.update(stateRevision=MAX_SAFE, latestEventSequence=MAX_SAFE))
    add('b-event-stdout', 'edge-unicode-log', lambda v: v['payload'].update(text='café e\u0301 العربية 中文 🐍\n\t"\\'))
    add('b-event-stdout', 'edge-fractional-timestamp', lambda v: v.update(occurredAt='2026-11-30T17:00:04.123456789123456789Z'))
    add('job-script', 'edge-max-safe-fence', lambda v: v.update(fenceGeneration=MAX_SAFE))
    add('submission-dataset-parameters', 'edge-numeric-and-null-parameters', lambda v: v['parameters'].update({
        'safeMax': MAX_SAFE, 'safeMin': -MAX_SAFE, 'zero': 0, 'half': 0.5, 'tenth': 0.1,
        'small': 0.000001, 'nullable': None, 'boolean': False, 'decimal': '100000.00000000000001',
        'unicode': 'é 🐍', 'emptyArray': [], 'emptyObject': {}, 'negativeZero': -0.0}))
    add('b-user-results', 'edge-financial-decimal-string', lambda v: v['metrics'][0].update(value='12345678901234567890.123456789'))
    add('submission-minimal', 'edge-optional-empty', lambda v: v.update(parameters={}, datasets=[]))
    add('c-report-stdout', 'edge-report-max-sequence', lambda v: v.update(reportSequence=4096))
    add('submission-dataset-parameters', 'edge-numeric-policy-boundaries', lambda v: v['parameters'].update({
        'smallestSubnormal': 5e-324, 'small': 1.25e-6, 'preciseApproximation': 1.2345678901234567,
        'safeMax': MAX_SAFE, 'exactLarge': '9007199254740993'}))
    if len({c['name'] for c in cases}) != len(cases):
        raise ValueError('Duplicate case identity')
    for c in cases:
        validators[c['schema']].validate(strict(c['payload']))
        read_wire(c['payload'])
    return cases, validators


def run(command):
    print('RUN', subprocess.list2cmdline([str(x) for x in command]), flush=True)
    subprocess.run([str(x) for x in command], cwd=ROOT, check=True)


def executable(name):
    path = shutil.which(name)
    if not path:
        raise RuntimeError(f'{name} not found on PATH; selected language cannot be verified')
    return path


def prepare(lang, temp, tsc):
    if lang == 'python':
        return None
    if lang == 'typescript':
        node = executable('node')
        tsc = Path(tsc).resolve() if tsc else ROOT / 'apps/web/node_modules/typescript/bin/tsc'
        if not tsc.is_file():
            raise RuntimeError('TypeScript compiler not found; run npm ci in apps/web or supply --tsc <typescript/bin/tsc>')
        target = temp / 'ts'
        run([node, tsc, '--strict', '--target', 'ES2022', '--lib', 'ES2022', '--module', 'commonjs',
             '--skipLibCheck', '--outDir', target, COMPAT / 'typescript/qec_compatibility.ts'])
        return [node, target / 'qec_compatibility.js']
    if lang == 'rust':
        return [executable('cargo'), 'run', '--locked', '--manifest-path', ROOT / 'services/strategy-runner/Cargo.toml',
                '--example', 'qec_compatibility', '--']
    if lang == 'dotnet':
        dotnet = executable('dotnet')
        project = COMPAT / 'dotnet/QecCompatibility.csproj'
        # All build products and restore assets stay in the temporary directory.
        target = temp / 'dotnet-out'
        obj = str(temp / 'dotnet-obj') + '/'
        run([dotnet, 'build', project, '--nologo', '--configuration', 'Release', '--output', target,
             f'-p:BaseIntermediateOutputPath={obj}'])
        return [dotnet, target / 'QecCompatibility.dll']
    raise ValueError(lang)


def verify(originals, outputs, validators, lang):
    if not isinstance(outputs, list) or len(outputs) != len(originals):
        raise ValueError(f'{lang}: wrong batch size')
    for original, output in zip(originals, outputs):
        name = original['name']
        if not isinstance(output, dict) or output.keys() != original.keys() or any(output[k] != original[k] for k in ('name','schema')):
            raise ValueError(f'{lang}: case identity changed: {name}')
        try:
            before = read_wire(original['payload'])
            after = read_wire(output['payload'])
            if not exact_equal(before, after):
                raise ValueError('JSON values changed (including number precision, types or omitted fields)')
            validators[original['schema']].validate(strict(output['payload']))
        except Exception as exc:
            raise ValueError(f'{lang}: {name}: {exc}') from exc
    print(f'PASS {lang}: {len(originals)} schema-valid, value-preserving round trips', flush=True)


def numeric_policy_probe(cases):
    base = next(c for c in cases if c['name'] == 'submission-minimal')
    obj = strict(base['payload'])
    for label, literal, expected in [('unsafe integer', '9007199254740993', 'NUMBER_RANGE'),
                                     ('over-precise fraction', '0.10000000000000001', 'NUMBER_PRECISION')]:
        obj['parameters'] = {'probe': '__QEC_NUMERIC_PROBE__'}
        raw = checked_dump(obj).replace('"__QEC_NUMERIC_PROBE__"', literal)
        try:
            read_wire(raw)
        except WireError as exc:
            if str(exc) != expected:
                raise
        else:
            raise ValueError(f'Numeric policy accepted {label}')
        print(f'PASS ingress policy rejects {label} before lossy decoding', flush=True)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--languages', nargs='+', choices=LANGUAGES, default=list(LANGUAGES), help='default: all four; selecting fewer is partial verification')
    p.add_argument('--tsc', help='path to the TypeScript compiler JS entry point (default apps/web/node_modules/typescript/bin/tsc)')
    args = p.parse_args()
    if len(set(args.languages)) != len(args.languages):
        p.error('duplicate language selection')
    cases, validators = load_cases()
    with tempfile.TemporaryDirectory(prefix='qec-compat-') as path:
        temp = Path(path)
        for lang in args.languages:
            command = prepare(lang, temp, args.tsc)
            source = temp / f'{lang}-in.json'; target = temp / f'{lang}-out.json'
            # Independently exercise original inputs; then verify outputs with Python's schema registry.
            source.write_text(checked_dump(cases), encoding='utf-8')
            if lang == 'python':
                rows = strict(source.read_text(encoding='utf-8'))
                for row in rows:
                    row['payload'] = checked_dump(strict(row['payload']))
                target.write_text(checked_dump(rows), encoding='utf-8')
            else:
                run([*command, source, target])
            verify(cases, strict(target.read_text(encoding='utf-8')), validators, lang)
        numeric_policy_probe(cases)
    print(f'{len(cases)} cases x {len(args.languages)} languages = {len(cases)*len(args.languages)} compatibility checks passed; 0 failures.')
    missing = [x for x in LANGUAGES if x not in args.languages]
    if missing:
        print('PARTIAL verification; not run: ' + ', '.join(missing))
    else:
        print('All four language adapters exercised. Numeric ingress regression probes passed.')
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except Exception as exc:
        print(f'FAIL: {exc}', file=sys.stderr)
        sys.exit(1)
