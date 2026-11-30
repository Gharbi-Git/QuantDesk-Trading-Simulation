"""Offline QEC schema/fixture smoke tests; does not execute user code."""
from pathlib import Path
import json
import math
import sys
from jsonschema import Draft202012Validator, FormatChecker
from referencing import Registry, Resource

ROOT = Path(__file__).resolve().parents[2]
SCHEMAS = ROOT / 'contracts/json-schema'
FIXTURES = ROOT / 'contracts/fixtures/executions/research'

def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f'Duplicate JSON key: {key}')
        result[key] = value
    return result

def finite_float(value):
    number = float(value)
    if not math.isfinite(number):
        raise ValueError('Nonfinite JSON number')
    return number

def reject_constant(value):
    raise ValueError(f'Invalid JSON constant: {value}')

def read_json(path):
    return json.loads(path.read_text(encoding='utf-8'), object_pairs_hook=unique_object,
                      parse_float=finite_float, parse_constant=reject_constant)

def main():
    schemas = {}
    for path in sorted(SCHEMAS.glob('*/v1/research-execution-*.schema.json')):
        schema = read_json(path)
        Draft202012Validator.check_schema(schema)
        if schema['$id'] in schemas:
            raise ValueError(f'Duplicate schema ID: {schema["$id"]}')
        schemas[schema['$id']] = schema
    if not schemas:
        raise ValueError('No QEC schemas found')
    registry = Registry().with_resources((sid, Resource.from_contents(schema))
                                         for sid, schema in schemas.items())
    validators = {sid: Draft202012Validator(schema, registry=registry,
                                            format_checker=FormatChecker())
                  for sid, schema in schemas.items()}
    counts = {True: 0, False: 0}
    failures = []
    seen = set()
    for manifest in sorted(FIXTURES.glob('manifest-*.json')):
        for case in read_json(manifest):
            name = case['file']
            if name in seen:
                raise ValueError(f'Duplicate fixture: {name}')
            seen.add(name)
            path = (ROOT / name).resolve()
            if not path.is_relative_to(FIXTURES.resolve()):
                raise ValueError(f'Fixture outside expected directory: {name}')
            expected = case['valid']
            if type(expected) is not bool:
                raise ValueError(f'Invalid fixture expectation: {name}')
            data = read_json(path)
            errors = list(validators[case['schema']].iter_errors(data))
            if (not errors) != expected:
                failures.append(name)
                print(f'FAIL {name}: expected valid={expected}; '
                      f'{errors[0].message if errors else "unexpectedly accepted"}')
            else:
                counts[expected] += 1
                print(f'PASS {name}')
    if not seen:
        raise ValueError('No fixtures found')
    print(f'\n{len(schemas)} schemas checked; {counts[True]} valid + '
          f'{counts[False]} invalid fixtures passed; {len(failures)} failures.')
    return bool(failures)

if __name__ == '__main__':
    sys.exit(main())
