"""Shared stdlib-only verifier. Also embedded in the trusted startup gate."""
import hashlib
import json
import os
import stat

MAX_ENV_BYTES = 512 * 1024 * 1024
MAX_ENV_ENTRIES = 24000
MAX_MANIFEST_BYTES = 8 * 1024 * 1024


def digest_bytes(data):
    return "sha256:" + hashlib.sha256(data).hexdigest()


def canonical_json(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode("ascii")


def load_json(data):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError("duplicate JSON property")
            result[key] = value
        return result
    return json.loads(data, object_pairs_hook=unique)


def file_digest(path, expected_size):
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW), "rb") as stream:
        info = os.fstat(stream.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_size != expected_size:
            raise ValueError("unexpected file identity")
        sha = hashlib.sha256()
        remaining = expected_size
        while remaining:
            chunk = stream.read(min(remaining, 1024 * 1024))
            if not chunk:
                raise ValueError("truncated file")
            sha.update(chunk)
            remaining -= len(chunk)
        if stream.read(1):
            raise ValueError("file grew")
    return "sha256:" + sha.hexdigest()


def check_mode(info, directory):
    if info.st_uid != 0 or info.st_gid != 0 or stat.S_IMODE(info.st_mode) != (0o555 if directory else 0o444):
        raise ValueError("unsealed environment entry")
    if directory and not stat.S_ISDIR(info.st_mode):
        raise ValueError("not a directory")
    if not directory and (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1):
        raise ValueError("not a private regular file")


def scan_tree(root, sealed=True):
    """Return deterministic, complete tree inventory. Do not follow symlinks."""
    entries = []
    total = 0
    def visit(directory, prefix):
        nonlocal total
        with os.scandir(directory) as iterator:
            for item in iterator:
                if len(entries) >= MAX_ENV_ENTRIES:
                    raise ValueError("environment entry budget exceeded")
                rel = prefix + item.name
                if len(rel.encode("utf-8")) > 1024 or rel.count("/") > 32:
                    raise ValueError("environment path budget exceeded")
                info = item.stat(follow_symlinks=False)
                if rel == "manifest.json":
                    if sealed:
                        check_mode(info, False)
                    continue
                if stat.S_ISDIR(info.st_mode):
                    if sealed:
                        check_mode(info, True)
                    entries.append({"path": rel, "type": "directory"})
                    visit(item.path, rel + "/")
                elif stat.S_ISREG(info.st_mode) and info.st_nlink == 1:
                    if sealed:
                        check_mode(info, False)
                    lower = item.name.lower()
                    if lower.endswith((".pth", ".egg-link", ".pyc", ".pyo")) or lower in ("sitecustomize.py", "usercustomize.py"):
                        raise ValueError("Python startup hook or bytecode prohibited")
                    total += info.st_size
                    if total > MAX_ENV_BYTES:
                        raise ValueError("environment byte budget exceeded")
                    entries.append({"path": rel, "type": "file", "size": info.st_size, "sha256": file_digest(item.path, info.st_size)})
                else:
                    raise ValueError("link or special environment entry")
    if sealed:
        check_mode(os.lstat(root), True)
    visit(root, "")
    return sorted(entries, key=lambda entry: entry["path"])


def verify_tree(root, lock_digest, manifest_digest, require_readonly=True):
    if require_readonly and not os.statvfs(root).f_flag & os.ST_RDONLY:
        raise ValueError("dependency volume is writable")
    check_mode(os.lstat(root), True)
    path = os.path.join(root, "manifest.json")
    check_mode(os.lstat(path), False)
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW), "rb") as stream:
        raw = stream.read(MAX_MANIFEST_BYTES + 1)
    if len(raw) > MAX_MANIFEST_BYTES or digest_bytes(raw) != manifest_digest:
        raise ValueError("dependency manifest mismatch")
    manifest = load_json(raw)
    if set(manifest) != {"lockDigest", "entries"} or manifest["lockDigest"] != lock_digest or canonical_json(manifest) != raw:
        raise ValueError("dependency lock mismatch")
    entries = scan_tree(root)
    if entries != manifest["entries"] or {e["path"] for e in entries if e["path"].count("/") == 0} != {"site-packages"}:
        raise ValueError("dependency tree mismatch")
    if not os.path.isdir(os.path.join(root, "site-packages")):
        raise ValueError("missing site-packages")
    return manifest
