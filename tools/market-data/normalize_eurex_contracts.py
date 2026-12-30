#!/usr/bin/env python3
"""Convert an authorized, operator-exported Eurex CONTRACT result to QuantDesk JSON.
No network calls, no provider schema assumptions, no invented contract identifiers.
"""
import argparse
from datetime import date
from decimal import Decimal, InvalidOperation
import json
from pathlib import Path

FIELDS = (
    "venue", "isin", "listingId", "name", "symbol", "kind", "currency",
    "status", "productCode", "underlyingIsin", "expiry", "strike",
    "optionRight", "contractMultiplier",
)
REQUIRED = {"venue", "isin", "listingId", "name", "kind", "currency", "status", "productCode", "expiry"}
# These must come from the source row, never static placeholders.
SOURCE_ONLY = {"isin", "listingId", "productCode", "expiry", "strike", "underlyingIsin", "contractMultiplier", "optionRight"}


def get_path(obj, path):
    if not isinstance(path, str):
        raise ValueError("Mapping path must be a string")
    for key in path.split(".") if path else ():
        if not isinstance(obj, dict) or key not in obj:
            raise ValueError(f"Missing mapped field: {path}")
        obj = obj[key]
    return obj


def valid_isin(value):
    if not isinstance(value, str) or len(value) != 12 or not value.isascii():
        return False
    if not (value[:2].isalpha() and value[-1].isdigit() and value.isalnum() and value == value.upper()):
        return False
    expanded = "".join(c if c.isdigit() else str(ord(c) - 55) for c in value)
    return sum(sum(divmod(int(c) * (2 if i % 2 else 1), 10))
               for i, c in enumerate(reversed(expanded))) % 10 == 0


def extract(record, spec, field):
    if not isinstance(spec, dict) or set(spec) - {"path", "constant", "values"}:
        raise ValueError(f"Invalid mapping for {field}")
    if ("path" in spec) == ("constant" in spec):
        raise ValueError(f"Use either path or constant for {field}")
    if "constant" in spec and field in SOURCE_ONLY:
        raise ValueError(f"{field} must come from the contract source")
    value = get_path(record, spec["path"]) if "path" in spec else spec["constant"]
    if "values" in spec and value is not None:
        key = str(value)
        if key not in spec["values"]:
            raise ValueError(f"Unmapped source value for {field}: {key}")
        value = spec["values"][key]
    return value


def normalize(source, mapping, as_of, source_reference):
    if date.fromisoformat(as_of) > date.today():
        raise ValueError("Source date cannot be in the future")
    if not source_reference.strip() or len(source_reference) > 512:
        raise ValueError("Specify source reference/revision")
    if isinstance(source, dict) and source.get("errors"):
        raise ValueError("Source GraphQL response contains errors")
    rows = get_path(source, mapping.get("arrayPath", ""))
    fields = mapping["fields"]
    if not isinstance(rows, list) or not rows or len(rows) > 100000:
        raise ValueError("Source array must contain 1–100000 contract rows; export smaller pages if necessary")
    if not isinstance(fields, dict) or set(fields) - set(FIELDS) or REQUIRED - set(fields):
        raise ValueError("Missing required contract mappings or unknown canonical fields")
    result = []
    identities = set()
    for n, record in enumerate(rows, 1):
        try:
            r = {field: extract(record, spec, field) for field, spec in fields.items()}
            # Convert numeric identifiers to strings without converting price/strike through float.
            for k, v in list(r.items()):
                if v is not None and k not in {"strike", "contractMultiplier"}:
                    if not isinstance(v, (str, int)) or isinstance(v, bool):
                        raise ValueError(f"{k} must be text or an integer identifier")
                    r[k] = str(v).strip()
            if any(r.get(k) in (None, "") for k in REQUIRED):
                raise ValueError("Missing required contract value")
            if r["venue"] != "XEUR" or r["kind"] not in ("Option", "Future"):
                raise ValueError("Only XEUR options and futures are accepted")
            if not valid_isin(r["isin"]):
                raise ValueError("Invalid exact contract ISIN")
            if r.get("underlyingIsin") is not None and not valid_isin(r["underlyingIsin"]):
                raise ValueError("Invalid underlying ISIN")
            date.fromisoformat(r["expiry"])
            if r["kind"] == "Option" and (r.get("strike") is None or r.get("optionRight") not in ("Call", "Put")):
                raise ValueError("Option requires strike and right")
            if r["kind"] == "Future" and (r.get("strike") is not None or r.get("optionRight") is not None):
                raise ValueError("Future may not have option fields")
            for k in ("strike", "contractMultiplier"):
                if r.get(k) is not None:
                    val = Decimal(str(r[k]))
                    if not val.is_finite() or val < 0 or (k == "contractMultiplier" and val == 0):
                        raise ValueError(f"Invalid {k}")
                    # .NET web JSON binding accepts decimal strings. No float rounding.
                    r[k] = format(val, "f")
            key = (r["venue"], r["isin"], r["listingId"])
            if key in identities:
                raise ValueError("Duplicate contract listing; inspect source export")
            identities.add(key)
            result.append(r)
        except (ValueError, KeyError, TypeError, InvalidOperation) as e:
            raise ValueError(f"Contract row {n}: {e}") from e
    return {"sourceAsOf": as_of, "sourceReference": source_reference.strip(), "instruments": result}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("source", type=Path)
    p.add_argument("mapping", type=Path)
    p.add_argument("output", type=Path)
    p.add_argument("--as-of", required=True)
    p.add_argument("--source-reference", required=True)
    args = p.parse_args()
    source = json.loads(args.source.read_text(encoding="utf-8-sig"), parse_float=Decimal)
    mapping = json.loads(args.mapping.read_text(encoding="utf-8-sig"))
    normalized = normalize(source, mapping, args.as_of, args.source_reference)
    if args.output.resolve() in (args.source.resolve(), args.mapping.resolve()):
        raise ValueError("Output must not overwrite input files")
    with args.output.open("x", encoding="utf-8") as f:
        json.dump(normalized, f, ensure_ascii=False, indent=2)
    print(f"Wrote {len(normalized['instruments'])} normalized contract records")


if __name__ == "__main__":
    main()
