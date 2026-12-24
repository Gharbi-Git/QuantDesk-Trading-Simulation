"""Executable FE18–FE24 reference, NOT a production worker or archive reader.

Only scan a private working copy after every process writing to it has stopped.
Never invoke user code from this host-side reference.
"""
from __future__ import annotations

from dataclasses import dataclass
from hashlib import sha256
from io import BytesIO
from pathlib import Path
from threading import Lock
from types import MappingProxyType
from typing import Mapping
import json
import os
import re
import stat
import unicodedata
import uuid
import zipfile

MAX_NODES = 511
MAX_FILE = 2 * 1024 * 1024
MAX_TOTAL = 32 * 1024 * 1024
MAX_ARCHIVE = 8 * 1024 * 1024
_IDENTIFIER = re.compile(r"[A-Za-z0-9_.:-]{1,128}\Z")
_RESERVED = {"CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"} | {
    p + d for p in ("COM", "LPT") for d in "123456789¹²³"
}


class WorkspaceError(ValueError):
    pass


class RevisionConflict(WorkspaceError):
    pass


def validate_path(path: str) -> None:
    if not isinstance(path, str) or not path:
        raise WorkspaceError("Empty path")
    parts = path.split("/")
    try:
        if len(path.encode("utf-8")) > 512 or len(parts) > 16:
            raise WorkspaceError("Path limit")
        for p in parts:
            if (not p or p != p.strip() or p in (".", "..")
                    or p.endswith(".") or len(p.encode("utf-16-le")) // 2 > 120
                    or len(p.encode("utf-8")) > 128
                    or unicodedata.normalize("NFC", p) != p
                    or any(ord(c) < 32 or ord(c) == 127 or c in '<>:"\\|?*' for c in p)
                    or p.split(".")[0].rstrip(" ").upper() in _RESERVED):
                raise WorkspaceError(f"Invalid portable name: {p!r}")
    except UnicodeError as exc:
        raise WorkspaceError("Invalid Unicode") from exc


def _load_case_table():
    path = Path(__file__).with_name("native_workspace_casefold.txt")
    lines = path.read_text(encoding="utf-8").splitlines()
    if lines[0] != "# CaseFolding-16.0.0.txt" or "# EOF" not in lines:
        raise WorkspaceError("Unexpected case-folding table")
    table = {}
    for line in lines:
        data = line.split("#", 1)[0].strip()
        if data:
            source, status, target, *_ = [part.strip() for part in data.split(";")]
            if status in ("C", "F"):
                table[int(source, 16)] = "".join(chr(int(c, 16)) for c in target.split())
    return table


_CASE_TABLE = _load_case_table()


def digest(data: bytes) -> str:
    return "sha256:" + sha256(data).hexdigest()


@dataclass(frozen=True)
class Node:
    id: str
    data: bytes | None  # None = directory, b"" = empty regular file


@dataclass(frozen=True)
class Snapshot:
    entries: Mapping[str, Node]

    def __post_init__(self):
        copied = dict(self.entries)
        if len(copied) > MAX_NODES:
            raise WorkspaceError("Node limit")
        ids, paths = set(), set()
        total = 0
        for path, node in copied.items():
            validate_path(path)
            folded = path.translate(_CASE_TABLE)
            if folded in paths or not _IDENTIFIER.fullmatch(node.id) or node.id in ids:
                raise WorkspaceError("Duplicate portable path or identity")
            paths.add(folded)
            ids.add(node.id)
            if "/" in path:
                parent = copied.get(path.rsplit("/", 1)[0])
                if parent is None or parent.data is not None:
                    raise WorkspaceError("Missing parent directory")
            if node.data is not None:
                if not isinstance(node.data, bytes) or len(node.data) > MAX_FILE:
                    raise WorkspaceError("File limit or invalid byte content")
                total += len(node.data)
        if total > MAX_TOTAL:
            raise WorkspaceError("Workspace byte limit")
        object.__setattr__(self, "entries", MappingProxyType(copied))


def make_snapshot(files: Mapping[str, bytes | None], previous: Snapshot | None = None,
                  *, namespace: uuid.UUID | None = None) -> Snapshot:
    """Preserve exact existing path identities; don't infer a rename from content."""
    ids = previous.entries if previous else {}
    namespace = namespace or uuid.uuid4()
    return Snapshot({
        path: Node(ids[path].id if path in ids and
                   (ids[path].data is None) == (data is None)
                   else str(uuid.uuid5(namespace, path)), data)
        for path, data in files.items()
    })


def to_archive(snapshot: Snapshot) -> bytes:
    """Reference native v2 ZIP: raw bytes, deterministic order, explicit IDs."""
    nodes = []
    for path, node in sorted(snapshot.entries.items()):
        parent, _, name = path.rpartition("/")
        nodes.append({
            "id": node.id, "parentId": snapshot.entries[parent].id if parent else None,
            "name": name, "kind": "folder" if node.data is None else "file",
            "sha256": None if node.data is None else digest(node.data),
            "sizeBytes": None if node.data is None else len(node.data),
        })
    manifest = json.dumps({"formatVersion": "2.0", "nodes": nodes},
                          ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    total = len(manifest) + sum(len(n.data or b"") for n in snapshot.entries.values())
    if total > MAX_TOTAL:
        raise WorkspaceError("Expanded archive limit")
    stream = BytesIO()
    # Stored entries intentionally cap expansion to 1:1; production can choose bounded DEFLATE.
    with zipfile.ZipFile(stream, "w", compression=zipfile.ZIP_STORED) as archive:
        archive.writestr(zipfile.ZipInfo("manifest.json"), manifest)
        for path, node in sorted(snapshot.entries.items()):
            info = zipfile.ZipInfo("source/" + path + ("/" if node.data is None else ""))
            archive.writestr(info, node.data or b"")
    content = stream.getvalue()
    if len(content) > MAX_ARCHIVE:
        raise WorkspaceError("Compressed archive limit")
    return content


def _object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise WorkspaceError("Duplicate JSON property")
        result[key] = value
    return result


def from_archive(content: bytes) -> Snapshot:
    """Reference validator for canonical v2 produced by to_archive (not v1 reader)."""
    if not isinstance(content, bytes) or len(content) > MAX_ARCHIVE:
        raise WorkspaceError("Archive limit")
    try:
        with zipfile.ZipFile(BytesIO(content)) as archive:
            infos = archive.infolist()
            if not 1 <= len(infos) <= MAX_NODES + 1:
                raise WorkspaceError("Archive entry limit")
            by_name = {i.filename: i for i in infos}
            if len(by_name) != len(infos) or "manifest.json" not in by_name:
                raise WorkspaceError("Repeated entries or missing manifest")
            if sum(i.file_size for i in infos) > MAX_TOTAL:
                raise WorkspaceError("Expanded archive limit")
            for i in infos:
                if (i.flag_bits & 1 or i.compress_type != zipfile.ZIP_STORED
                        or i.file_size != i.compress_size or i.file_size > MAX_FILE
                        or stat.S_IFMT(i.external_attr >> 16) not in (0, stat.S_IFREG, stat.S_IFDIR)):
                    raise WorkspaceError("Unsupported archive entry")
            manifest = json.loads(archive.read("manifest.json").decode("utf-8"), object_pairs_hook=_object)
            if (not isinstance(manifest, dict) or set(manifest) != {"formatVersion", "nodes"}
                    or manifest["formatVersion"] != "2.0" or not isinstance(manifest["nodes"], list)):
                raise WorkspaceError("Invalid v2 manifest")
            raw = {}
            for node in manifest["nodes"]:
                if (not isinstance(node, dict) or set(node) !=
                        {"id", "parentId", "name", "kind", "sha256", "sizeBytes"}
                        or not isinstance(node["id"], str) or node["id"] in raw
                        or not isinstance(node["name"], str) or "/" in node["name"]
                        or node["parentId"] is not None and not isinstance(node["parentId"], str)
                        or node["kind"] not in ("folder", "file")):
                    raise WorkspaceError("Invalid manifest node")
                validate_path(node["name"])
                raw[node["id"]] = node
            def resolve(node_id: str) -> str:
                parts, seen = [], set()
                while node_id is not None:
                    if node_id in seen or node_id not in raw or len(parts) >= 16:
                        raise WorkspaceError("Invalid manifest parent chain")
                    seen.add(node_id)
                    node = raw[node_id]
                    parts.append(node["name"])
                    node_id = node["parentId"]
                return "/".join(reversed(parts))
            entries, expected = {}, {"manifest.json"}
            for node_id, node in raw.items():
                path = resolve(node_id)
                folder = node["kind"] == "folder"
                name = "source/" + path + ("/" if folder else "")
                if path in entries or name not in by_name:
                    raise WorkspaceError("Duplicate path or missing archive entry")
                expected.add(name)
                data = archive.read(name)
                if folder:
                    if data or node["sizeBytes"] is not None or node["sha256"] is not None:
                        raise WorkspaceError("Invalid folder content")
                    data = None
                elif type(node["sizeBytes"]) is not int or node["sizeBytes"] != len(data) or node["sha256"] != digest(data):
                    raise WorkspaceError("File digest or size mismatch")
                entries[path] = Node(node_id, data)
            if set(by_name) != expected:
                raise WorkspaceError("Unexpected archive entries")
        snapshot = Snapshot(entries)
        if to_archive(snapshot) != content:
            raise WorkspaceError("Noncanonical archive")
        return snapshot
    except (zipfile.BadZipFile, json.JSONDecodeError, UnicodeError, TypeError, KeyError, RuntimeError) as exc:
        raise WorkspaceError("Invalid native archive") from exc


def materialize(snapshot: Snapshot, target: Path) -> None:
    """Create a NEW private directory. Caller owns its trusted parent."""
    target.mkdir(mode=0o700, parents=False, exist_ok=False)
    for path, node in sorted(snapshot.entries.items(), key=lambda item: (item[0].count("/"), item[0])):
        dst = target.joinpath(*path.split("/"))
        if node.data is None:
            dst.mkdir(mode=0o700)
        else:
            with dst.open("xb") as stream:
                stream.write(node.data)


def scan(root: Path, previous: Snapshot, *, execution_id: uuid.UUID) -> Snapshot:
    """Linux/POSIX descriptor-based reader. Reject links/special nodes and bound all reads.

    Must receive an isolated, quiescent root; this is not a substitute for verified cleanup,
    no-mount authority, or the production worker's archive structure validator.
    """
    if not all(hasattr(os, flag) for flag in ("O_NOFOLLOW", "O_DIRECTORY", "O_NONBLOCK")) or not os.supports_fd:
        raise WorkspaceError("POSIX descriptor scanning required")
    flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
    fd = os.open(root, flags)
    files: dict[str, bytes | None] = {}
    total = 0
    root_dev = os.fstat(fd).st_dev

    def walk(directory: int, prefix: str):
        nonlocal total
        for name in sorted(os.listdir(directory)):
            path = prefix + name
            validate_path(path)
            if len(files) >= MAX_NODES:
                raise WorkspaceError("Node limit")
            before = os.stat(name, dir_fd=directory, follow_symlinks=False)
            if before.st_dev != root_dev:
                raise WorkspaceError("Cross-device node")
            if stat.S_ISDIR(before.st_mode):
                child = os.open(name, flags, dir_fd=directory)
                try:
                    opened = os.fstat(child)
                    if (opened.st_dev, opened.st_ino) != (before.st_dev, before.st_ino):
                        raise WorkspaceError("Directory changed during scan")
                    files[path] = None
                    walk(child, path + "/")
                finally:
                    os.close(child)
            elif stat.S_ISREG(before.st_mode):
                if before.st_nlink != 1 or before.st_size > MAX_FILE or total + before.st_size > MAX_TOTAL:
                    raise WorkspaceError("File limit or hardlink")
                child = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory)
                try:
                    opened = os.fstat(child)
                    if (not stat.S_ISREG(opened.st_mode) or opened.st_nlink != 1
                            or (opened.st_dev, opened.st_ino) != (before.st_dev, before.st_ino)):
                        raise WorkspaceError("File changed during scan")
                    chunks = bytearray()
                    while True:
                        data = os.read(child, min(65536, MAX_FILE + 1 - len(chunks)))
                        if not data:
                            break
                        chunks.extend(data)
                        if len(chunks) > MAX_FILE or total + len(chunks) > MAX_TOTAL:
                            raise WorkspaceError("File or workspace byte limit")
                    after = os.fstat(child)
                    if ((opened.st_size, opened.st_mtime_ns, opened.st_ctime_ns)
                            != (after.st_size, after.st_mtime_ns, after.st_ctime_ns)
                            or len(chunks) != after.st_size):
                        raise WorkspaceError("File changed during scan")
                    total += len(chunks)
                    files[path] = bytes(chunks)
                finally:
                    os.close(child)
            else:
                raise WorkspaceError("Symlink or special file")
    try:
        walk(fd, "")
        return make_snapshot(files, previous, namespace=execution_id)
    finally:
        os.close(fd)


@dataclass(frozen=True)
class Revision:
    id: uuid.UUID
    archive: bytes


class ReferenceStore:
    """In-memory contract model, NOT durable PostgreSQL or authorization."""
    def __init__(self, original: Snapshot):
        self._lock = Lock()
        self._current = Revision(uuid.uuid4(), to_archive(original))
        self._published: dict[uuid.UUID, tuple[uuid.UUID, str, Revision]] = {}

    @property
    def current(self):
        with self._lock:
            return self._current

    def commit(self, expected: uuid.UUID, execution: uuid.UUID, snapshot: Snapshot,
               *, verified: bool, state: str) -> Revision:
        if not verified or state != "SUCCEEDED":
            raise WorkspaceError("Unverified or unsuccessful run cannot publish")
        archive = to_archive(snapshot)
        with self._lock:
            replay = self._published.get(execution)
            if replay is not None:
                if replay[:2] != (expected, digest(archive)):
                    raise WorkspaceError("Conflicting replay")
                return replay[2]
            if expected != self._current.id:
                raise RevisionConflict("Workspace changed since this run started")
            revision = self._current if archive == self._current.archive else Revision(uuid.uuid4(), archive)
            self._current = revision
            self._published[execution] = (expected, digest(archive), revision)
            return revision
