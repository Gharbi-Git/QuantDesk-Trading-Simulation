"""Offline consumer for QuantDesk M01 dataset bundles (standard library only).
Use the version, CSV SHA and bundle SHA obtained from the authenticated API.
No network access, filesystem extraction, or arbitrary strategy execution.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import io
import json
import re
from datetime import datetime
from decimal import Decimal
from pathlib import Path
from zipfile import ZipFile

MAX_ENTRY = 64 * 1024 * 1024
MAX_BUNDLE = 130 * 1024 * 1024
MAX_ROWS = 500_000
FIELDS = ("event_time_utc", "observed_at_utc", "provider", "trade_id", "operating_venue",
          "execution_venue", "isin", "currency", "price", "quantity")


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _decode_json(data: bytes):
    def distinct(pairs):
        result = {}
        for k, v in pairs:
            if k in result:
                raise ValueError("Duplicate JSON property")
            result[k] = v
        return result
    def reject_constant(value):
        raise ValueError("Nonstandard JSON number: " + value)
    return json.loads(data, parse_float=Decimal, object_pairs_hook=distinct, parse_constant=reject_constant)


def _timestamp(text: str):
    dt = datetime.fromisoformat(text.replace("Z", "+00:00"))
    if dt.utcoffset() is None or dt.utcoffset().total_seconds() != 0:
        raise ValueError("UTC timestamp required")
    # Preserve the seventh fractional digit when comparing .NET timestamps;
    # ISO serialization can omit trailing fractional zeros.
    match = re.fullmatch(r"(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d{1,7}))?(?:Z|\+00:00)", text)
    if not match:
        raise ValueError("Canonical UTC timestamp required")
    return (match.group(1), (match.group(2) or "").ljust(7, "0"))


def load_bundle(path: Path, expected_version: str, expected_csv_sha: str, expected_bundle_sha: str):
    if path.stat().st_size > MAX_BUNDLE:
        raise ValueError("Bundle limit exceeded")
    content = path.read_bytes()
    if len(content) > MAX_BUNDLE or sha(content) != expected_bundle_sha:
        raise ValueError("Bundle digest mismatch")
    with ZipFile(io.BytesIO(content)) as archive:
        expected = {"descriptor.json", "trades.csv", "events.jsonl"}
        infos = archive.infolist()
        if len(infos) != 3 or {i.filename for i in infos} != expected:
            raise ValueError("Unexpected bundle entries")
        if any(i.file_size > MAX_ENTRY or i.is_dir() for i in infos):
            raise ValueError("Entry exceeds size limit")
        if archive.getinfo("descriptor.json").file_size > 1024 * 1024:
            raise ValueError("Descriptor limit exceeded")
        desc = _decode_json(archive.read("descriptor.json"))
        raw_csv = archive.read("trades.csv")
        raw_events = archive.read("events.jsonl")
    manifest = desc["manifest"]
    if manifest["schemaVersion"] != 1 or desc["datasetVersion"] != expected_version:
        raise ValueError("Unexpected dataset identity")
    if (sha(raw_csv) != expected_csv_sha or sha(raw_csv) != manifest["csvSha256"]
            or sha(raw_events) != manifest["eventsSha256"]
            or len(raw_csv) != manifest["csvBytes"] or len(raw_events) != manifest["eventsBytes"]):
        raise ValueError("Representation digest or length mismatch")
    total = manifest["tradeCount"]
    if not isinstance(total, int) or not 0 < total <= MAX_ROWS:
        raise ValueError("Trade count out of bounds")
    reader = csv.DictReader(io.StringIO(raw_csv.decode("utf-8"), newline=""))
    if tuple(reader.fieldnames or ()) != FIELDS:
        raise ValueError("Unexpected CSV schema")
    events = []
    previous = None
    for line in raw_events.splitlines():
        if len(line) > 16_384 or len(events) >= total:
            raise ValueError("Event bounds exceeded")
        event = _decode_json(line)
        when = _timestamp(event["eventTimeUtc"])
        observed = _timestamp(event["observedAtUtc"])
        # Compare exact canonical UTC fractional digits; do not round to Python microseconds.
        if (when > observed or event["isin"] != manifest["isin"]
                or event["operatingVenue"] != manifest["venue"]
                or event["price"] < 0 or event["quantity"] <= 0
                or (previous is not None and when < previous)):
            raise ValueError("Event scope, ordering or quantity mismatch")
        previous = when
        row = next(reader, None)
        if row is None or None in row or any(v is None for v in row.values()):
            raise ValueError("CSV row mismatch")
        if (_timestamp(row["event_time_utc"]) != when or
                _timestamp(row["observed_at_utc"]) != observed):
            raise ValueError("CSV/JSONL timestamp mismatch")
        mappings = {"provider":"provider", "trade_id":"tradeId", "operating_venue":"operatingVenue",
                    "execution_venue":"executionVenue", "isin":"isin", "currency":"currency"}
        if any(row[k] != event[v] for k, v in mappings.items()):
            raise ValueError("CSV/JSONL identity mismatch")
        if Decimal(row["price"]) != event["price"] or Decimal(row["quantity"]) != event["quantity"]:
            raise ValueError("CSV/JSONL numeric mismatch")
        events.append(event)
    if len(events) != total or next(reader, None) is not None:
        raise ValueError("Trade count mismatch")
    return desc, events


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("bundle", type=Path)
    parser.add_argument("--version", required=True)
    parser.add_argument("--csv-sha256", required=True)
    parser.add_argument("--bundle-sha256", required=True)
    args = parser.parse_args()
    desc, events = load_bundle(args.bundle, args.version, args.csv_sha256, args.bundle_sha256)
    print(json.dumps({"datasetId": desc["datasetId"], "datasetVersion": desc["datasetVersion"],
        "tradeCount": len(events), "firstEventUtc": events[0]["eventTimeUtc"],
        "lastEventUtc": events[-1]["eventTimeUtc"], "status": "VERIFIED"}, indent=2))

if __name__ == "__main__":
    main()
