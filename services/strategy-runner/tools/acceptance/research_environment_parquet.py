"""FE15B: trusted offline pilot environment expansion.

Never callable by researcher code. Candidate acquisition uses a networked,
wheel-only administrator helper; preparation and execution remain offline.
No image retag, database writes, cache eviction, or old lock mutation.
"""
import argparse
import copy
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import sys
import uuid
import zipfile

import i7f_deploy as pilot
import i67_native as native
import p9b_native as q
import r6_deploy as recovery

admin = pilot.admin
STATE = Path(os.environ.get("LOCALAPPDATA", ".")) / "QuantDesk" / "dependency-cache"
EXTENSION = "fe15b-parquet"
LIMIT = 512 * 1024 * 1024
MAX_FILES = 24000
TARGETS = ("pyarrow>=15",)
EXPECTED_BUDGET = {
    "slots": 1, "perResearcher": 1, "cpuMillicores": 4000,
    "memoryBytes": 4294967296, "writableBytes": 268435456,
    "processes": 32, "outputBytes": 1048576,
}
NAME = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*\Z")
VERSION = re.compile(r"[A-Za-z0-9][A-Za-z0-9.+!_-]{0,127}\Z")
WHEEL = re.compile(r"[A-Za-z0-9._+!\-]{1,236}\.whl\Z")
CORE_IMAGE = "sha256:4156bae3ab9f4eac7fa200890b367dcbb1c43416b98aaa9aefcaf4bcd59fec89"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def daemon_to_local(value):
    """Translate only actual Docker Desktop Windows bind sources."""
    p = pilot.daemon_path(value)
    require(len(p.parts) >= 7, "unexpected Docker Desktop mount")
    match = re.fullmatch(r"/run/desktop/mnt/host/([a-z])/(.+)", str(p))
    require(match is not None, "unsupported Docker Desktop bind path")
    return Path(match.group(1).upper() + ":/" + match.group(2))


def hash_file(path):
    import hashlib
    h = hashlib.sha256()
    require(path.is_file() and not path.is_symlink() and path.stat().st_size <= LIMIT,
            "invalid wheel file")
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return "sha256:" + h.hexdigest()


def read_json(path, limit=256 * 1024):
    return admin.load_json(admin.read(path, limit))


def create_json(path, document):
    with path.open("xb") as stream:
        stream.write(admin.canonical_json(document))


def validate_lock(raw, digest):
    require(admin.digest_bytes(raw) == q.digest(digest), "lock digest mismatch")
    lock = admin.load_json(raw)
    admin.validate_lock(raw, CORE_IMAGE, "3.12.16", lock["architecture"])
    previous = ""
    for wheel in lock["wheels"]:
        require(set(wheel) == {"name", "version", "filename", "sha256"}
                and NAME.fullmatch(wheel["name"]) and wheel["name"] > previous
                and VERSION.fullmatch(wheel["version"])
                and WHEEL.fullmatch(wheel["filename"])
                and admin.DIGEST.fullmatch(wheel["sha256"]), "invalid lock pin")
        previous = wheel["name"]
    return lock


def read_lock(digest):
    return validate_lock(admin.read(STATE / digest[7:] / "lock.json"), digest)


def pins(lock):
    return {wheel["name"]: wheel for wheel in lock["wheels"]}


def validate_expansion(base, candidate):
    require(all(candidate.get(name) == pin for name, pin in base.items()),
            "expanded resolved lock changed a previously approved wheel")
    require({"matplotlib", "scikit-learn", "pyarrow"} <= candidate.keys(),
            "required FE15B packages missing")


def profile_from_config(cfg, maintenance):
    require(cfg["settings"]["workerId"] == "quantdesk-worker-01"
            and cfg["settings"]["budget"] == EXPECTED_BUDGET
            and cfg["settings"]["observedRunAcceptance"] is True,
            "unexpected pilot worker/resource configuration")
    require(len(cfg["environments"]) == 1 and len(maintenance["prepare"]) == 1
            and maintenance["evict"] == [], "expected one reproducible pilot environment")
    env, entry = cfg["environments"][0], maintenance["prepare"][0]
    digest = q.digest(env["digest"])
    require(cfg["settings"]["environmentCoordinationDigest"] == digest
            and entry["digest"] == digest and env["imageId"] == entry["imageId"] == CORE_IMAGE
            and env["pythonVersion"] == "3.12.16",
            "worker/maintenance/runtime identity mismatch")
    state = PurePosixPath(maintenance["stateDir"])
    require(daemon_to_local(str(state)).resolve() == STATE.resolve(),
            "unexpected canonical cache directory")
    lock_path = str(state / digest[7:] / "lock.json")
    receipt_path = str(state / digest[7:] / "receipt.json")
    require(env["lockPath"] == entry["lock"] == lock_path
            and env["receiptPath"] == receipt_path, "unexpected lock/receipt mount")
    return digest, env, entry, state


class Context:
    def __init__(self):
        require(os.name == "nt" and Path(os.environ.get("LOCALAPPDATA", "")).is_absolute(),
                "run only on the Windows Docker Desktop pilot")
        self.info = recovery.idle()  # existing DB, API port, exclusive journal and native cgroup guards
        mounts = {m["Destination"]: m for m in self.info["Mounts"]}
        require(len(mounts) == len(self.info["Mounts"]) == 9, "unexpected worker mounts")
        control_src = pilot.mount(self.info["Mounts"], "/i7f", False)
        self.control = daemon_to_local(control_src)
        self.worker_path = self.control / "worker.json"
        self.maintenance_path = self.control / "maintenance.json"
        self.cfg = read_json(self.worker_path)
        self.maintenance = read_json(self.maintenance_path)
        self.digest, self.env, self.entry, self.state_daemon = profile_from_config(self.cfg, self.maintenance)
        original_stage = PurePosixPath(self.entry["wheelhouse"]).parent
        require(original_stage.name == "fe15a-research", "FE15B requires the active FE15A environment")
        phase = original_stage.parent
        require(phase.name == "phase-d", "unexpected Phase D directory")
        require(str(phase) in mounts and mounts[str(phase)]["Source"] == str(phase)
                and not mounts[str(phase)]["RW"], "Phase D mount is not the trusted original read-only bind")
        self.stage_daemon = phase / EXTENSION
        self.stage = daemon_to_local(str(self.stage_daemon))
        self.docker = admin.Docker(pilot.cycle.HOST)
        require(self.cfg["engineId"] == self.docker.engine(), "worker engine mismatch")

    def ensure_still_idle(self):
        now = recovery.idle()
        require(now["Id"] == self.info["Id"] and now["Image"] == self.info["Image"],
                "worker changed during operation")
        require(read_json(self.worker_path) == self.cfg
                and read_json(self.maintenance_path) == self.maintenance,
                "pilot configuration changed during operation")


def request_for(base):
    return {
        "requirements": [w["name"] + "==" + w["version"] for w in base["wheels"]] + list(TARGETS),
        # Keep compatibility with FE11R4's existing on-demand smoke helper.
        # A separate bounded nonroot smoke below verifies both NEW packages and PNG generation.
        "smokeImports": ["numpy", "pandas", "scipy"],
    }


def acquire(ctx):
    require(not ctx.stage.exists(), "fresh staging directory required; preserve earlier evidence")
    base = read_lock(ctx.digest)
    require({"matplotlib", "scikit-learn"} <= pins(base).keys() and "pyarrow" not in pins(base), "expected FE15A base without PyArrow")
    original_catalog = read_json(daemon_to_local(ctx.entry["catalog"]))
    previous = {w["filename"]: w for w in original_catalog["wheels"]}
    wheelhouse = ctx.stage / "wheelhouse"
    wheelhouse.mkdir(parents=True, exist_ok=False)
    original = daemon_to_local(ctx.entry["wheelhouse"])
    for entry in base["wheels"]:
        name = entry["filename"]
        approval = previous.get(name)
        require(approval == {"filename": name, "sha256": entry["sha256"], "status": "approved"},
                "existing resolved wheel not approved in original catalog")
        require(hash_file(original / name) == entry["sha256"], "existing wheel bytes changed")
        shutil.copyfile(original / name, wheelhouse / name)
        require(hash_file(wheelhouse / name) == entry["sha256"], "copied wheel differs")
    request = request_for(base)
    create_json(ctx.stage / "request.json", request)
    create_json(ctx.stage / "base.json", {"digest": ctx.digest})
    (ctx.stage / "requirements.in").write_text("\n".join(request["requirements"]) + "\n", encoding="ascii")
    # This helper is explicitly a trusted package acquisition action, not researcher execution.
    # No Docker socket, journal, project source or credentials mounted.
    args = [
        "docker", "--host", pilot.cycle.HOST, "run", "--rm", "--pull=never",
        "--name", "quantdesk-fe15b-acquire-" + uuid.uuid4().hex[:12],
        "--network", "bridge", "--read-only", "--user", "0:0", "--cap-drop", "ALL",
        "--security-opt", "no-new-privileges=true", "--cpus", "2", "--memory", "2g",
        "--pids-limit", "64", "--tmpfs", "/tmp:rw,nosuid,nodev,noexec,size=1024m,mode=1777",
        "--env", "HOME=/tmp", "--env", "PIP_CONFIG_FILE=/dev/null",
        "--mount", "type=bind,source=" + str(ctx.stage) + ",target=/stage",
        "--entrypoint", "/usr/local/bin/python3", CORE_IMAGE, "-I", "-B", "-m", "pip", "--isolated",
        "--disable-pip-version-check", "--no-cache-dir", "download", "--index-url", "https://pypi.org/simple",
        "--only-binary=:all:", "--find-links", "/stage/wheelhouse", "--dest", "/stage/wheelhouse",
        "-r", "/stage/requirements.in",
    ]
    subprocess.run(args, check=True, timeout=900)
    original_pins = {w["filename"]: w["sha256"] for w in base["wheels"]}
    entries = []
    for path in sorted(wheelhouse.iterdir()):
        require(WHEEL.fullmatch(path.name), "unexpected acquisition file")
        sha = hash_file(path)
        entries.append({"filename": path.name, "sha256": sha,
                        "status": "approved" if original_pins.get(path.name) == sha else "revoked"})
    require(0 < len(entries) <= 256, "candidate wheel inventory exceeds limit")
    require(all(any(w["filename"] == name and w["sha256"] == digest for w in entries)
                for name, digest in original_pins.items()), "base wheel changed")
    create_json(ctx.stage / "catalog.json", {"schema": 1, "wheels": entries})
    print("FE15B_CANDIDATES_READY_REVIEW_REQUIRED")
    print("Review exact new wheel provenance, hashes, licenses, and advisories. New candidates are revoked.")
    print(ctx.stage / "catalog.json")


def approved_inputs(ctx):
    base = read_lock(ctx.digest)
    require(read_json(ctx.stage / "base.json") == {"digest": ctx.digest}, "candidate base changed")
    request = read_json(ctx.stage / "request.json")
    require(request == request_for(base), "candidate request changed")
    catalog = read_json(ctx.stage / "catalog.json")
    require(set(catalog) == {"schema", "wheels"} and catalog["schema"] == 1
            and 0 < len(catalog["wheels"]) <= 256, "invalid catalog")
    approved = {}
    size, unpacked, files = 0, 0, 0
    seen = set()
    for entry in catalog["wheels"]:
        require(set(entry) == {"filename", "sha256", "status"}
                and WHEEL.fullmatch(entry["filename"]) and admin.DIGEST.fullmatch(entry["sha256"])
                and entry["status"] in ("approved", "revoked") and entry["filename"] not in seen,
                "invalid catalog entry")
        seen.add(entry["filename"])
        if entry["status"] != "approved":
            continue
        wheel = ctx.stage / "wheelhouse" / entry["filename"]
        require(hash_file(wheel) == entry["sha256"], "approved wheel hash changed")
        approved[entry["filename"]] = entry["sha256"]
        size += wheel.stat().st_size
        # Conservative preflight; authoritative policy also verifies the installed tree.
        with zipfile.ZipFile(wheel) as archive:
            for item in archive.infolist():
                unpacked += item.file_size
                files += 1
                name = item.filename.rstrip("/").split("/")[-1].lower()
                require(not name.endswith((".pth", ".egg-link", ".pyc", ".pyo"))
                        and name not in ("sitecustomize.py", "usercustomize.py"),
                        "approved wheel contains a prohibited startup hook or bytecode")
                require(unpacked <= LIMIT and files <= MAX_FILES,
                        "approved wheels exceed existing 512 MiB / 24000-entry policy")
    require(size <= LIMIT and 0 < len(approved) <= 64, "approved wheel budget exceeded")
    require(all(approved.get(w["filename"]) == w["sha256"] for w in base["wheels"]),
            "base wheel revoked or changed")
    require(any(name.startswith("matplotlib-") for name in approved)
            and any(name.startswith("scikit_learn-") for name in approved)
            and any(name.startswith("pyarrow-") for name in approved),
            "Matplotlib, scikit-learn and PyArrow wheels must be reviewed and explicitly approved")
    print(f"Approved preflight: {len(approved)} wheels, {unpacked} expanded archive bytes, {files} archive entries")
    return base


SMOKE = r"""
import io, sys
sys.path.insert(0, '/environment/site-packages')
import numpy, pandas, scipy, sklearn, matplotlib, pyarrow
matplotlib.use('Agg')
from matplotlib import pyplot as plt
from sklearn.linear_model import LinearRegression
x = numpy.arange(10).reshape(-1, 1)
model = LinearRegression().fit(x, 2*x.ravel()+1)
assert abs(model.predict([[10]])[0]-21) < 1e-8
fig, ax = plt.subplots(figsize=(4,2), dpi=80)
ax.plot(x.ravel(), model.predict(x))
buffer = io.BytesIO()
fig.savefig(buffer, format='png')
plt.close(fig)
assert buffer.getvalue().startswith(b'\x89PNG\r\n\x1a\n')
assert len(buffer.getvalue()) < 384 * 1024
table = pandas.DataFrame({'day': [1, 2], 'price': [100.0, 102.0]})
parquet = io.BytesIO()
table.to_parquet(parquet, engine='pyarrow', index=False)
assert parquet.getvalue().startswith(b'PAR1') and parquet.getvalue().endswith(b'PAR1')
parquet.seek(0)
pandas.testing.assert_frame_equal(table, pandas.read_parquet(parquet, engine='pyarrow'))
print('FE15B_NUMERICAL_PNG_PARQUET_SMOKE_OK')
"""


def smoke(ctx, result):
    output = ctx.docker.run(
        "run", "--rm", "--pull=never", "--name", "quantdesk-m05-dependency-smoke-" + uuid.uuid4().hex,
        "--network=none", "--read-only", "--user=65532:65532", "--cap-drop=ALL",
        "--security-opt=no-new-privileges=true", "--ipc=private", "--cgroupns=private",
        "--restart=no", "--log-driver=none", "--cpus=1", "--memory=1g", "--memory-swap=1g",
        "--pids-limit=32", "--tmpfs", "/scratch:rw,nosuid,nodev,noexec,size=64m,nr_inodes=1024,mode=1777",
        "--env", "HOME=/scratch", "--env", "TMPDIR=/scratch", "--env", "MPLCONFIGDIR=/scratch/matplotlib",
        "--env", "OPENBLAS_NUM_THREADS=1", "--env", "OMP_NUM_THREADS=1", "--env", "MKL_NUM_THREADS=1",
        "--mount", "type=volume,source=" + result["volume"] + ",target=/environment,readonly,volume-nocopy",
        "--entrypoint", "/usr/local/bin/python3", CORE_IMAGE, "-I", "-S", "-B", "-u", "-c", SMOKE,
        timeout=120,
    ).strip()
    require(output == b"FE15B_NUMERICAL_PNG_PARQUET_SMOKE_OK", "native expanded package smoke failed")
    print(output.decode())


def prepare(ctx, exact_digest=None):
    base = approved_inputs(ctx)
    ctx.ensure_still_idle()
    args = argparse.Namespace(
        image=CORE_IMAGE, wheelhouse=ctx.stage / "wheelhouse",
        catalog=ctx.stage / "catalog.json", request=ctx.stage / "request.json",
        cache_slots=ctx.maintenance["cacheSlots"],
        lock=STATE / exact_digest[7:] / "lock.json" if exact_digest else None,
    )
    with admin.exclusive(STATE):
        result = admin.prepare(args, ctx.docker, STATE)
        digest = q.digest(result["digest"])
        require(digest != ctx.digest and (exact_digest is None or digest == exact_digest),
                "unexpected prepared environment digest")
        candidate = read_lock(digest)
        require(candidate["architecture"] == base["architecture"], "runtime architecture changed")
        validate_expansion(pins(base), pins(candidate))
        smoke(ctx, result)
    return digest


def activate(ctx):
    prepared = read_json(ctx.stage / "prepared.json")
    require(prepared["baseDigest"] == ctx.digest, "prepared environment has different base")
    digest = q.digest(prepared["digest"])
    require(prepare(ctx, digest) == digest, "prepared environment revalidation failed")
    ctx.ensure_still_idle()
    cfg = copy.deepcopy(ctx.cfg)
    maintenance = copy.deepcopy(ctx.maintenance)
    root = ctx.state_daemon / digest[7:]
    cfg["settings"]["environmentCoordinationDigest"] = digest
    cfg["environments"][0].update(digest=digest, lockPath=str(root / "lock.json"),
                                  receiptPath=str(root / "receipt.json"))
    maintenance["prepare"][0].update(
        digest=digest, lock=str(root / "lock.json"),
        wheelhouse=str(ctx.stage_daemon / "wheelhouse"), catalog=str(ctx.stage_daemon / "catalog.json"),
        request=str(ctx.stage_daemon / "request.json"),
    )
    profile_from_config(cfg, maintenance)
    backup = ctx.stage / ("backup-" + uuid.uuid4().hex)
    backup.mkdir()
    create_json(backup / "worker.json", ctx.cfg)
    create_json(backup / "maintenance.json", ctx.maintenance)
    create_json(backup / "switch.json", {"fromDigest": ctx.digest, "toDigest": digest,
                                        "workerId": ctx.info["Id"]})
    print("Rollback backup:", backup, flush=True)
    # Both are only read by the stopped worker. Startup verifies agreement before API launch.
    # Keep backup and partial evidence if filesystem writes fail.
    try:
        admin.atomic(ctx.maintenance_path, admin.canonical_json(maintenance))
        admin.atomic(ctx.worker_path, admin.canonical_json(cfg))
        require(read_json(ctx.worker_path) == cfg and read_json(ctx.maintenance_path) == maintenance,
                "config write verification failed")
    except BaseException:
        admin.atomic(ctx.worker_path, admin.canonical_json(ctx.cfg))
        admin.atomic(ctx.maintenance_path, admin.canonical_json(ctx.maintenance))
        raise
    print("FE15B_PROFILE_ACTIVATED_OFFLINE")
    print("Old environment retained:", ctx.digest)
    print("New environment:", digest)


def rollback(backup):
    # Recovery accepts the original mounted control directory even if its two files
    # differ after a crash. Never start a worker before the offline audit succeeds.
    info = recovery.idle()
    control = daemon_to_local(pilot.mount(info["Mounts"], "/i7f", False))
    cfg = read_json(backup / "worker.json")
    maintenance = read_json(backup / "maintenance.json")
    switch = read_json(backup / "switch.json")
    digest, _, entry, _ = profile_from_config(cfg, maintenance)
    require(switch["workerId"] == info["Id"] and switch["fromDigest"] == digest,
            "rollback does not belong to this preserved worker")
    stage = daemon_to_local(str(PurePosixPath(entry["wheelhouse"]).parent.parent / EXTENSION))
    require(backup.resolve().parent == stage.resolve() and backup.name.startswith("backup-"),
            "rollback backup must be from the trusted FE15B stage")
    lock = read_lock(digest)
    receipt = read_json(STATE / digest[7:] / "receipt.json", 4096)
    docker = admin.Docker(pilot.cycle.HOST)
    require(receipt["lockDigest"] == digest and receipt["engineId"] == docker.engine(),
            "original prepared receipt unavailable")
    admin.assert_volume(docker.volume(receipt["volume"]), "quantdesk-m05-env-" + digest[7:],
                        admin.labels(digest, lock["imageId"], docker.engine()))
    require(recovery.idle()["Id"] == info["Id"], "worker changed during rollback")
    admin.atomic(control / "maintenance.json", admin.canonical_json(maintenance))
    admin.atomic(control / "worker.json", admin.canonical_json(cfg))
    print("FE15B_ORIGINAL_PROFILE_RESTORED", digest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=("acquire", "prepare", "activate", "rollback"))
    parser.add_argument("--confirm-exclusive-offline-pilot", action="store_true", required=True)
    parser.add_argument("--backup", type=Path)
    args = parser.parse_args()
    if args.operation == "rollback":
        require(args.backup is not None, "--backup is required for rollback")
        rollback(args.backup)
        return
    require(args.backup is None, "--backup is only for rollback")
    ctx = Context()
    if args.operation == "acquire":
        acquire(ctx)
    elif args.operation == "prepare":
        require(not (ctx.stage / "prepared.json").exists(), "prepared record already exists; use activate")
        digest = prepare(ctx)
        create_json(ctx.stage / "prepared.json", {"baseDigest": ctx.digest, "digest": digest})
        print("FE15B_APPROVED_ENVIRONMENT_PREPARED", digest)
    else:
        activate(ctx)


if __name__ == "__main__":
    try:
        main()
    except (q.Failure, ValueError, OSError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        print("FE15B_STOPPED:", str(exc)[:1500], file=sys.stderr)
        sys.exit(1)
