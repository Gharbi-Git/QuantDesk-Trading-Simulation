"""Versioned CSV downloads and offline reads; no direct provider connectivity."""
from __future__ import annotations

import csv
import datetime as dt
import hashlib
import http.cookiejar
import io
import json
import re
from decimal import Decimal
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, build_opener, HTTPCookieProcessor, HTTPRedirectHandler, ProxyHandler
from urllib.parse import urlsplit

MAX_CSV = 64 * 1024 * 1024
MAX_NATIVE = 2 * 1024 * 1024
MAX_JSON = 4 * 1024 * 1024
MAX_NATIVE_MANIFEST = 64 * 1024
ID = re.compile(r"md-(?:xetr|xeur)-[a-z0-9]{12}\Z")
SHA = re.compile(r"[0-9a-f]{64}\Z")
ALIAS = re.compile(r"[a-z][a-z0-9_]{0,63}\Z")
HEADER = ("event_time_utc", "observed_at_utc", "provider", "trade_id",
          "operating_venue", "execution_venue", "isin", "currency", "price", "quantity")
OPERATIONS = {
    "MarketSearch": ("query MarketSearch($input: MarketSearchInput!) { marketSearch(input: $input) }", "marketSearch"),
    "MarketCoverage": ("query MarketCoverage($input: MarketCoverageInput!) { marketCoverage(input: $input) }", "marketCoverage"),
    "MarketDataset": ("query MarketDataset($input: MarketDatasetLookup!) { marketDataset(input: $input) }", "marketDataset"),
    "PrepareMarketDataset": ("mutation PrepareMarketDataset($input: PrepareMarketDatasetInput!) { prepareMarketDataset(input: $input) }", "prepareMarketDataset"),
}


class MarketError(RuntimeError):
    pass


def _sha(data: bytes, expected: str) -> None:
    if not isinstance(expected, str) or not SHA.fullmatch(expected) or hashlib.sha256(data).hexdigest() != expected:
        raise MarketError("CSV_SHA256_MISMATCH")


def _identifier(dataset_id: str, version: str) -> None:
    if not isinstance(dataset_id, str) or not ID.fullmatch(dataset_id) or not isinstance(version, str) or not SHA.fullmatch(version):
        raise MarketError("INVALID_DATASET_ID")


def _scope(venue: str, isin: str | None, symbol: str | None, start: str, end: str) -> dict:
    if venue not in ("XETR", "XEUR") or (isin is None) == (symbol is None):
        raise MarketError("SPECIFY_EXACTLY_ONE_INSTRUMENT")
    try:
        a, b = dt.date.fromisoformat(start), dt.date.fromisoformat(end)
    except (TypeError, ValueError) as ex:
        raise MarketError("INVALID_DATE_RANGE") from ex
    if a.isoformat() != start or b.isoformat() != end or not 0 <= (b-a).days <= 30:
        raise MarketError("INVALID_DATE_RANGE")
    if isin is not None and not re.fullmatch(r"[A-Z0-9]{12}", isin):
        raise MarketError("INVALID_ISIN")
    if symbol is not None and (not isinstance(symbol,str) or not 1 <= len(symbol) <= 64 or any(ord(c) < 32 for c in symbol)):
        raise MarketError("INVALID_SYMBOL")
    return {"venue":venue,"isin":isin,"symbol":symbol,"from":start,"to":end}


def _records(data: bytes, expected_count: int, scope: dict) -> list[dict]:
    try:
        reader = csv.DictReader(io.StringIO(data.decode("utf-8"), newline=""))
        if tuple(reader.fieldnames or ()) != HEADER:
            raise MarketError("CSV_SCHEMA_MISMATCH")
        rows = []
        for row in reader:
            if None in row or any(v is None for v in row.values()) or len(rows) >= expected_count:
                raise MarketError("CSV_ROW_MISMATCH")
            if row["operating_venue"] != scope["venue"] or row["isin"] != scope["isin"] or not scope["from"] <= row["event_time_utc"][:10] <= scope["to"]:
                raise MarketError("CSV_SCOPE_MISMATCH")
            # Preserve decimal precision and original UTC timestamps, including 100-ns resolution.
            row["price"], row["quantity"] = Decimal(row["price"]), Decimal(row["quantity"])
            if not row["price"].is_finite() or not row["quantity"].is_finite() or row["price"] < 0 or row["quantity"] <= 0:
                raise MarketError("CSV_TRADE_INVALID")
            rows.append(row)
    except (UnicodeError, csv.Error, ArithmeticError) as ex:
        raise MarketError("CSV_INVALID") from ex
    if len(rows) != expected_count:
        raise MarketError("CSV_ROW_COUNT_MISMATCH")
    return rows


def _result(rows: list[dict], metadata: dict, as_records: bool):
    if as_records:
        return rows
    try:
        import pandas as pd
    except ImportError as ex:
        raise MarketError("PANDAS_NOT_APPROVED_IN_ENVIRONMENT: use as_records=True") from ex
    frame = pd.DataFrame(rows, columns=HEADER)
    # Keep Decimal columns (object dtype). Call astype(float) explicitly if desired.
    frame["event_time_utc"] = pd.to_datetime(frame["event_time_utc"], utc=True, format="ISO8601")
    frame["observed_at_utc"] = pd.to_datetime(frame["observed_at_utc"], utc=True, format="ISO8601")
    frame.attrs["quantdesk"] = metadata
    return frame


class _NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        raise MarketError("REDIRECT_OR_AUTHENTICATION_REQUIRED")


class Client:
    """Connected mode for trusted external applications, never for an isolated run.

    cookie_jar must be an already authenticated QuantDesk session; the SDK does
    not collect login credentials or exchange provider tokens. HTTPS is required
    except explicitly opted-in loopback development.
    """
    def __init__(self, base_url: str, cookie_jar: http.cookiejar.CookieJar, *, allow_loopback_http: bool = False):
        base = urlsplit(base_url)
        if (base.scheme != "https" and not (allow_loopback_http and base.scheme == "http" and base.hostname in {"127.0.0.1","localhost","::1"})) or not base.hostname or base.username or base.password or base.path not in ("", "/") or base.query or base.fragment:
            raise MarketError("INVALID_API_ORIGIN")
        self.origin = base_url.rstrip("/")
        self.opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(cookie_jar), _NoRedirect())
        self.market = ConnectedMarket(self)

    def _request(self, path: str, body: dict | None = None, csv_response: bool = False):
        if not path.startswith("/api/") or path.startswith("//"):
            raise MarketError("INVALID_INTERNAL_PATH")
        headers = {"Accept": "text/csv" if csv_response else "application/json"}
        payload = None
        if body is not None:
            token = self._request("/api/auth/csrf")[0].get("csrfToken")
            if not isinstance(token,str) or not token:
                raise MarketError("CSRF_UNAVAILABLE")
            headers.update({"Content-Type":"application/json","X-CSRF-TOKEN":token})
            payload = json.dumps(body,separators=(",",":")).encode()
        request = Request(self.origin + path, data=payload, headers=headers, method="GET" if body is None else "POST")
        try:
            with self.opener.open(request, timeout=130) as response:
                limit = MAX_CSV if csv_response else MAX_JSON
                data = response.read(limit + 1)
                if len(data) > limit:
                    raise MarketError("RESPONSE_LIMIT")
                if csv_response:
                    if response.headers.get_content_type() != "text/csv":
                        raise MarketError("CSV_CONTENT_TYPE")
                    return data, response.headers.get("X-QD-Dataset-Sha256")
                if response.headers.get_content_type() != "application/json":
                    raise MarketError("JSON_CONTENT_TYPE")
                return json.loads(data), None
        except HTTPError as ex:
            raise MarketError(f"QUANTDESK_HTTP_{ex.code}") from ex
        except (URLError,TimeoutError,OSError) as ex:
            raise MarketError("QUANTDESK_UNAVAILABLE") from ex

    def graphql(self, operation: str, input: dict):
        if operation not in OPERATIONS:
            raise MarketError("GRAPHQL_OPERATION_NOT_REGISTERED")
        query, field = OPERATIONS[operation]
        response, _ = self._request("/api/market/graphql", {"query":query,"operationName":operation,"variables":{"input":input}})
        if response.get("errors"):
            code = response["errors"][0].get("extensions",{}).get("code","GRAPHQL_ERROR")
            raise MarketError(code)
        try:
            return response["data"][field]
        except (KeyError,TypeError) as ex:
            raise MarketError("INVALID_GRAPHQL_RESPONSE") from ex


class _Options:
    def __init__(self, market):
        self.market = market
    def chain(self, *, underlying_isin: str, expiry: str | None = None, offset: int = 0, limit: int = 100):
        return self.market.search(venue="XEUR",kind="Option",underlyingIsin=underlying_isin,expiry=expiry,offset=offset,limit=limit)


class ConnectedMarket:
    def __init__(self, client: Client):
        self.client = client
        self.options = _Options(self)
    def search(self, **filters):
        return self.client.graphql("MarketSearch", filters)
    def coverage(self, *, venue: str, isin: str, start: str, end: str):
        return self.client.graphql("MarketCoverage",{"venue":venue,"isin":isin,"from":start,"to":end})
    def prepare(self, *, venue: str, start: str, end: str, isin: str|None=None, symbol: str|None=None,
                acquire_missing: bool=True, allow_partial: bool=False, allow_missing: bool=False):
        request=_scope(venue,isin,symbol,start,end)
        request.update(acquireMissing=acquire_missing,allowPartial=allow_partial,allowMissing=allow_missing)
        return self.client.graphql("PrepareMarketDataset",request)
    def download(self, *, dataset_id: str, version: str, as_records: bool=False):
        _identifier(dataset_id,version)
        desc=self.client.graphql("MarketDataset",{"datasetId":dataset_id,"version":version})
        if desc.get("datasetId") != dataset_id or desc.get("datasetVersion") != version:
            raise MarketError("DATASET_VERSION_MISMATCH")
        manifest=desc["manifest"]
        data, sha=self.client._request(f"/api/market/datasets/{dataset_id}/{version}/csv",csv_response=True)
        if manifest["csvBytes"]!=len(data) or sha!=manifest["csvSha256"]:
            raise MarketError("CSV_METADATA_MISMATCH")
        _sha(data,manifest["csvSha256"])
        return _result(_records(data,manifest["tradeCount"],manifest),desc,as_records)
    def trades(self, *, as_records: bool=False, **request):
        d=self.prepare(**request)
        return self.download(dataset_id=d["datasetId"],version=d["datasetVersion"],as_records=as_records)
    def ohlcv(self, *, interval: str, **request):
        d=self.prepare(**request)
        _identifier(d["datasetId"],d["datasetVersion"])
        seconds=_interval(interval)
        return self.client._request(f"/api/market/datasets/{d['datasetId']}/{d['datasetVersion']}/bars?seconds={seconds}&limit=1000")[0]


def _interval(interval: str) -> int:
    seconds={"1min":60,"5min":300,"15min":900,"1h":3600,"1d":86400}.get(interval)
    if seconds is None:
        raise MarketError("UNSUPPORTED_BAR_INTERVAL")
    return seconds


class OfflineMarket:
    """Only reads the verified, bounded /datasets mount. No network fallback."""
    def __init__(self, root: str|Path="/datasets"):
        self.root=Path(root)
    def _manifest(self):
        try:
            with (self.root/"manifest.json").open("rb") as handle:
                raw=handle.read(MAX_NATIVE_MANIFEST+1)
            if len(raw)>MAX_NATIVE_MANIFEST: raise MarketError("NATIVE_MANIFEST_LIMIT")
            manifest=json.loads(raw)
        except FileNotFoundError as ex:
            raise MarketError("NO_BOUND_DATASETS: prepare and select an exact dataset before Run") from ex
        except (OSError,ValueError) as ex:
            raise MarketError("NATIVE_MANIFEST_INVALID") from ex
        if manifest.get("schemaVersion")!=1 or not isinstance(manifest.get("datasets"),list) or not 1<=len(manifest["datasets"])<=4:
            raise MarketError("NATIVE_MANIFEST_INVALID")
        aliases=set(); total=0
        for item in manifest["datasets"]:
            b,s=item["binding"],item["scope"]
            _identifier(b["datasetId"],b["version"])
            alias=b["alias"]
            if not isinstance(alias,str) or not ALIAS.fullmatch(alias) or alias in aliases or b["format"]!="csv" or b["schemaRef"]!="quantdesk-market-csv-v1":
                raise MarketError("INVALID_NATIVE_BINDING")
            aliases.add(alias)
            _scope(s["venue"],s["isin"],None,s["from"],s["to"])
            if b["datasetId"]!=f"md-{s['venue'].lower()}-{s['isin'].lower()}" or b["provenanceRef"]!=b["version"] or b["contentRef"]!=b["datasetId"]:
                raise MarketError("NATIVE_SCOPE_MISMATCH")
            if not isinstance(b["sizeBytes"],int) or not 0<b["sizeBytes"]<=MAX_NATIVE or not isinstance(s["tradeCount"],int) or not 0<s["tradeCount"]<=500_000:
                raise MarketError("NATIVE_DATASET_LIMIT")
            total+=b["sizeBytes"]
        if total>MAX_NATIVE: raise MarketError("NATIVE_DATASET_LIMIT")
        return manifest["datasets"]
    def datasets(self):
        return self._manifest()
    def trades(self, *, alias: str|None=None, venue: str|None=None, isin: str|None=None,
               start: str|None=None,end: str|None=None,as_records: bool=False):
        items=self._manifest()
        if alias is not None:
            if not ALIAS.fullmatch(alias): raise MarketError("INVALID_DATASET_ALIAS")
            items=[i for i in items if i["binding"]["alias"]==alias]
        else:
            if None in (venue,isin,start,end): raise MarketError("USE_ALIAS_OR_EXACT_DECLARED_SCOPE")
        items=[i for i in items if all(v is None or i["scope"][k]==v for k,v in
               (("venue",venue),("isin",isin),("from",start),("to",end)))]
        if len(items)!=1: raise MarketError("DATASET_SCOPE_NOT_BOUND_OR_AMBIGUOUS")
        item=items[0];b,s=item["binding"],item["scope"]
        with (self.root/(b["alias"]+".csv")).open("rb") as handle:
            data=handle.read(b["sizeBytes"]+1)
        if len(data)!=b["sizeBytes"] or not b["contentDigest"].startswith("sha256:"):
            raise MarketError("CSV_METADATA_MISMATCH")
        _sha(data,b["contentDigest"][7:])
        return _result(_records(data,s["tradeCount"],s),item,as_records)
    def ohlcv(self, *, interval: str, **selection):
        rows=self.trades(as_records=True,**selection)
        seconds=_interval(interval);bars={}
        # All input timestamps are UTC. Bucket calculation only needs whole seconds;
        # preserve source order within each bucket for open/close.
        for row in rows:
            stamp=dt.datetime.fromisoformat(row["event_time_utc"][:19]+"+00:00")
            start=int(stamp.timestamp())//seconds*seconds
            key=(start,row["currency"])
            price=row["price"];qty=row["quantity"]
            if key not in bars:
                if len(bars)>=1000:raise MarketError("BAR_LIMIT")
                bars[key]={"startUtc":dt.datetime.fromtimestamp(start,dt.timezone.utc).isoformat(),"currency":key[1],
                           "open":price,"high":price,"low":price,"close":price,"volume":qty,"tradeCount":1}
            else:
                b=bars[key];b["high"]=max(b["high"],price);b["low"]=min(b["low"],price);b["close"]=price;b["volume"]+=qty;b["tradeCount"]+=1
        return [bars[key] for key in sorted(bars)]
