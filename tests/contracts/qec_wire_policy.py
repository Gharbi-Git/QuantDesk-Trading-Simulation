"""Test-only QEC ingress and canonical submission reference; no runtime enforcement."""
import hashlib
import json
import math
from decimal import Decimal, InvalidOperation

MAX_SAFE = 2**53 - 1

class WireError(ValueError):
    pass


def number(token):
    if len(token) > 128:
        raise WireError('NUMBER_TOKEN_LIMIT')
    try:
        exact = Decimal(token)
        if not exact.is_finite():
            raise WireError('NONFINITE_NUMBER')
        if exact.copy_abs() > MAX_SAFE:
            raise WireError('NUMBER_RANGE')
        approximate = float(exact)
        if not math.isfinite(approximate) or Decimal(repr(approximate)) != exact:
            raise WireError('NUMBER_PRECISION')
        return exact
    except (InvalidOperation, OverflowError) as exc:
        raise WireError('NUMBER_INVALID') from exc


def reject_constant(_):
    raise WireError('NONFINITE_NUMBER')


def unique(pairs):
    out = {}
    for key, val in pairs:
        if key in out:
            raise WireError('DUPLICATE_KEY')
        out[key] = val
    return out


def validate_strings(value):
    stack = [value]
    while stack:
        v = stack.pop()
        if isinstance(v, str):
            try:
                v.encode('utf-8', errors='strict')
            except UnicodeError as exc:
                raise WireError('INVALID_UNICODE') from exc
        elif isinstance(v, dict):
            stack.extend(v.keys()); stack.extend(v.values())
        elif isinstance(v, list):
            stack.extend(v)


def read_wire(raw, max_bytes=2*1024*1024):
    """Apply BEFORE ordinary JSON parsing; caller supplies endpoint-specific bound."""
    try:
        if isinstance(raw, str):
            raw = raw.encode('utf-8', errors='strict')
        if len(raw) > max_bytes:
            raise WireError('WIRE_BYTES')
        text = raw.decode('utf-8', errors='strict')
        result = json.loads(text, parse_int=number, parse_float=number,
                            parse_constant=reject_constant, object_pairs_hook=unique)
        validate_strings(result)
        return result
    except (UnicodeError, json.JSONDecodeError, RecursionError) as exc:
        raise WireError('INVALID_JSON') from exc


def canonical_number(value):
    # Decimal.normalize uses the ambient precision; operate on exact digits instead.
    if value.is_zero():
        return '0'
    sign, digits, exp = value.as_tuple()
    digits = list(digits)
    while digits[-1] == 0:
        digits.pop(); exp += 1
    return ('-' if sign else '') + ''.join(map(str, digits)) + ('e'+str(exp) if exp else '')


def canonical(value):
    if value is None: return 'null'
    if value is True: return 'true'
    if value is False: return 'false'
    if isinstance(value, Decimal): return canonical_number(value)
    if isinstance(value, str): return json.dumps(value, ensure_ascii=False)
    if isinstance(value, list): return '[' + ','.join(map(canonical, value)) + ']'
    if isinstance(value, dict):
        return '{' + ','.join(canonical(k)+':'+canonical(value[k]) for k in sorted(value)) + '}'
    raise TypeError('Canonicalization requires exact parsed JSON values')


def canonical_submission(raw):
    """For already structurally validated submission; normalizes only defined defaults."""
    obj = read_wire(raw, 128*1024)
    if not isinstance(obj, dict):
        raise WireError('SUBMISSION_OBJECT')
    obj.setdefault('parameters', {})
    obj.setdefault('datasets', [])
    return canonical(obj).encode('utf-8')


def submission_digest(raw):
    return 'sha256:' + hashlib.sha256(b'QEC/1.0/submission\x00' + canonical_submission(raw)).hexdigest()


def parsed_submission_digest(obj):
    # Only for test model that receives previously validated parsed input.
    return submission_digest(json.dumps(obj, ensure_ascii=False, allow_nan=False, separators=(',', ':')))
