
"""QuantDesk M05 Phase 6.2 runtime smoke test.

This test executes a fixed, trusted Python probe.

It does not accept researcher-authored programs.

Production execution, archive materialization,
watchdog supervision and durable execution records
are outside the scope of this checkpoint.
"""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import uuid


COMMAND_TIMEOUT_SECONDS = 30
EXECUTION_TIMEOUT_SECONDS = 60

IMAGE_ID_PATTERN = re.compile(
    r"sha256:[0-9a-f]{64}"
)


PROBE = r"""
import errno
import os
import platform
import socket
import stat
import sys

from pathlib import Path


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def passed(message):
    print(f"PASS {message}", flush=True)


def read_text(path):
    return Path(path).read_text(
        encoding="utf-8"
    ).strip()


def assert_read_only(path):
    flags = os.statvfs(path).f_flag

    require(
        bool(flags & os.ST_RDONLY),
        f"Filesystem is not read-only: {path}",
    )

    passed(f"read-only filesystem: {path}")


def assert_write_denied(directory):
    target = Path(directory) / ".m05-write-probe"

    try:
        with target.open("xb") as handle:
            handle.write(b"unexpected")

    except OSError as error:
        require(
            error.errno in {
                errno.EROFS,
                errno.EACCES,
                errno.EPERM,
            },
            f"Unexpected write failure: {error}",
        )

    else:
        target.unlink(missing_ok=True)

        raise RuntimeError(
            f"Unexpected writable path: {directory}"
        )

    passed(f"write denied: {directory}")


def assert_writable(directory):
    target = Path(directory) / ".m05-write-probe"

    try:
        target.write_bytes(b"quantdesk")

        require(
            target.read_bytes() == b"quantdesk",
            f"Writable path verification failed: {directory}",
        )

    finally:
        target.unlink(missing_ok=True)

    passed(f"bounded writable path: {directory}")


def assert_tmpfs_limits(
    directory,
    maximum_bytes,
    maximum_inodes,
):
    filesystem = os.statvfs(directory)

    actual_bytes = (
        filesystem.f_blocks
        * filesystem.f_frsize
    )

    require(
        0 < actual_bytes <= maximum_bytes,
        f"Invalid writable byte ceiling: "
        f"{directory}: {actual_bytes}",
    )

    require(
        0 < filesystem.f_files <= maximum_inodes,
        f"Invalid writable inode ceiling: "
        f"{directory}: {filesystem.f_files}",
    )

    mounts = {}

    for line in read_text(
        "/proc/self/mountinfo"
    ).splitlines():
        fields = line.split()

        separator = fields.index("-")

        mounts[fields[4]] = (
            fields[separator + 1],
            set(fields[5].split(",")),
        )

    require(
        directory in mounts,
        f"Missing dedicated mount: {directory}",
    )

    filesystem_type, options = mounts[directory]

    require(
        filesystem_type == "tmpfs",
        f"Unexpected filesystem: {directory}",
    )

    require(
        {"nosuid", "nodev", "noexec"}.issubset(
            options
        ),
        f"Unsafe mount options: {directory}",
    )

    passed(
        f"tmpfs limits: {directory}; "
        f"bytes={actual_bytes}; "
        f"inodes={filesystem.f_files}"
    )


def process_status():
    values = {}

    for line in read_text(
        "/proc/self/status"
    ).splitlines():
        key, separator, value = line.partition(":")

        if separator:
            values[key] = value.strip()

    return values


def verify_platform():
    require(
        platform.system() == "Linux",
        "Linux runtime required",
    )

    require(
        sys.version_info[:2] == (3, 12),
        "Python 3.12 required",
    )

    require(
        sys.executable == "/usr/local/bin/python3",
        "Unexpected Python interpreter",
    )

    require(
        Path.cwd() == Path("/workspace"),
        "Unexpected working directory",
    )

    passed(f"Linux / Python {platform.python_version()}")


def verify_identity():
    require(
        os.getuid() == 65532
        and os.geteuid() == 65532,
        "Unexpected execution UID",
    )

    require(
        os.getgid() == 65532
        and os.getegid() == 65532,
        "Unexpected execution GID",
    )

    require(
        0 not in os.getgroups(),
        "Unexpected root group membership",
    )

    passed("non-root execution identity")


def verify_privileges():
    status = process_status()

    require(
        int(status["CapEff"], 16) == 0,
        "Effective Linux capabilities remain",
    )

    require(
        int(status["CapPrm"], 16) == 0,
        "Permitted Linux capabilities remain",
    )

    require(
        int(status["CapBnd"], 16) == 0,
        "Capability bounding set is not empty",
    )

    require(
        status["NoNewPrivs"] == "1",
        "Privilege escalation restriction missing",
    )

    require(
        status["Seccomp"] == "2",
        "Seccomp filtering is not active",
    )

    passed("Linux capabilities dropped")
    passed("no-new-privileges enabled")
    passed("seccomp filtering active")


def verify_filesystem():
    for directory in (
        "/",
        "/workspace",
        "/inputs",
        "/datasets",
    ):
        assert_read_only(directory)
        assert_write_denied(directory)

    assert_write_denied("/tmp")

    for directory in (
        "/outputs",
        "/scratch",
    ):
        assert_writable(directory)

        mode = stat.S_IMODE(
            Path(directory).stat().st_mode
        )

        require(
            mode == 0o700,
            f"Unexpected permissions: {directory}",
        )

    assert_tmpfs_limits(
        "/outputs",
        64 * 1024 * 1024,
        256,
    )

    assert_tmpfs_limits(
        "/scratch",
        128 * 1024 * 1024,
        512,
    )

    require(
        not Path("/var/run/docker.sock").exists(),
        "Docker socket exposed",
    )

    require(
        not Path("/run/docker.sock").exists(),
        "Docker socket exposed",
    )

    passed("Docker management socket absent")


def verify_environment():
    expected = {
        "HOME": "/scratch",
        "TMPDIR": "/scratch",
        "PYTHONDONTWRITEBYTECODE": "1",
        "PYTHONUNBUFFERED": "1",
        "PYTHONNOUSERSITE": "1",
    }

    for key, value in expected.items():
        require(
            os.environ.get(key) == value,
            f"Unexpected environment: {key}",
        )

    forbidden_prefixes = (
        "QD_",
        "POSTGRES_",
        "KC_",
        "KEYCLOAK_",
        "CONNECTIONSTRINGS",
    )

    unexpected = [
        key
        for key in os.environ
        if key.upper().startswith(
            forbidden_prefixes
        )
    ]

    require(
        not unexpected,
        "Application environment variables exposed",
    )

    passed("approved runtime environment defaults")
    passed("application credential variables absent")


def verify_network():
    interfaces = {
        name
        for _, name in socket.if_nameindex()
    }

    require(
        interfaces == {"lo"},
        f"Unexpected network interfaces: {interfaces}",
    )

    routes = read_text(
        "/proc/net/route"
    ).splitlines()[1:]

    require(
        not routes,
        "Unexpected IPv4 routes",
    )

    passed("only private loopback interface exists")
    passed("no IPv4 network routes")


def verify_resources():
    cgroup = Path("/sys/fs/cgroup")

    require(
        (cgroup / "cgroup.controllers").exists(),
        "cgroup v2 is required",
    )

    cpu_quota, cpu_period = read_text(
        cgroup / "cpu.max"
    ).split()

    require(
        cpu_quota != "max",
        "CPU quota is unlimited",
    )

    require(
        int(cpu_quota) == int(cpu_period),
        "Expected a one-vCPU rate limit",
    )

    require(
        read_text(cgroup / "memory.max")
        == "1073741824",
        "Expected a 1 GiB memory limit",
    )

    require(
        read_text(cgroup / "memory.swap.max")
        == "0",
        "Additional swap is not disabled",
    )

    require(
        read_text(cgroup / "pids.max")
        == "32",
        "Expected a 32-process/thread limit",
    )

    passed("cgroup v2 resource accounting")
    passed("CPU rate limit: 1 vCPU")
    passed("memory limit: 1 GiB")
    passed("additional swap disabled")
    passed("process/thread limit: 32")


verify_platform()
verify_identity()
verify_privileges()
verify_filesystem()
verify_environment()
verify_network()
verify_resources()

print("M05_RUNTIME_PROBE_OK", flush=True)
"""


def docker(
    *arguments: str,
    timeout: int = COMMAND_TIMEOUT_SECONDS,
    check: bool = True,
) -> subprocess.CompletedProcess[str]:
    result = subprocess.run(
        ["docker", *arguments],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
        check=False,
    )

    if check and result.returncode != 0:
        raise RuntimeError(
            f"Docker command failed: {arguments[0]}\n"
            f"Exit code: {result.returncode}\n"
            f"{result.stdout}\n"
            f"{result.stderr}"
        )

    return result


def verify_docker() -> None:
    operating_system = docker(
        "info",
        "--format",
        "{{.OSType}}",
    ).stdout.strip()

    if operating_system != "linux":
        raise RuntimeError(
            "Docker must use Linux containers."
        )

    cgroup_version = docker(
        "info",
        "--format",
        "{{.CgroupVersion}}",
    ).stdout.strip()

    if cgroup_version != "2":
        raise RuntimeError(
            "Docker must use cgroup v2."
        )

    print("PASS Docker Linux engine")
    print("PASS Docker cgroup v2")


def verify_image(image_id: str) -> None:
    if IMAGE_ID_PATTERN.fullmatch(image_id) is None:
        raise ValueError(
            "A complete sha256 local image ID is required."
        )

    result = docker(
        "image",
        "inspect",
        image_id,
    )

    image = json.loads(result.stdout)[0]

    if image["Id"] != image_id:
        raise RuntimeError(
            "Runtime image identity mismatch."
        )

    if image["Os"] != "linux":
        raise RuntimeError(
            "Runtime image must target Linux."
        )

    if image["Config"]["User"] != "65532:65532":
        raise RuntimeError(
            "Runtime image must declare a non-root user."
        )

    labels = image["Config"].get("Labels") or {}

    if labels.get(
        "io.quantdesk.environment.id"
    ) != "python-core":
        raise RuntimeError(
            "Unexpected runtime environment identity."
        )

    if labels.get(
        "io.quantdesk.environment.version"
    ) != "0.1.0":
        raise RuntimeError(
            "Unexpected runtime environment version."
        )

    base_reference = labels.get(
        "io.quantdesk.base.reference",
        "",
    )

    if re.search(
        r"@sha256:[0-9a-f]{64}$",
        base_reference,
    ) is None:
        raise RuntimeError(
            "Runtime base image is not digest-pinned."
        )

    print(f"PASS runtime image identity: {image_id}")


def create_container(
    name: str,
    image_id: str,
) -> None:
    docker(
        "container",
        "create",
        "--name",
        name,
        "--pull=never",
        "--restart=no",
        "--label",
        "io.quantdesk.purpose=m05-runtime-smoke",
        "--network=none",
        "--ipc=private",
        "--cgroupns=private",
        "--read-only",
        "--cap-drop=ALL",
        "--security-opt=no-new-privileges=true",
        "--cpus=1.0",
        "--memory=1073741824",
        "--memory-swap=1073741824",
        "--pids-limit=32",
        "--shm-size=1m",
        "--log-driver=none",
        "--tmpfs",
        (
            "/outputs:rw,nosuid,nodev,noexec,"
            "size=64m,nr_inodes=256,"
            "uid=65532,gid=65532,mode=0700"
        ),
        "--tmpfs",
        (
            "/scratch:rw,nosuid,nodev,noexec,"
            "size=128m,nr_inodes=512,"
            "uid=65532,gid=65532,mode=0700"
        ),
        image_id,
        "-c",
        PROBE,
    )

    print("PASS temporary sandbox created")


def execute_probe(name: str) -> None:
    result = docker(
        "container",
        "start",
        "--attach",
        name,
        timeout=EXECUTION_TIMEOUT_SECONDS,
        check=False,
    )

    if result.stdout:
        print(result.stdout, end="")

    if result.stderr:
        print(result.stderr, end="")

    inspection = docker(
        "container",
        "inspect",
        name,
    )

    state = json.loads(
        inspection.stdout
    )[0]["State"]

    if state["Running"]:
        raise RuntimeError(
            "Probe container is still running."
        )

    if state["Status"] != "exited":
        raise RuntimeError(
            f"Unexpected container status: "
            f"{state['Status']}"
        )

    if state["ExitCode"] != 0:
        raise RuntimeError(
            f"Probe exited with code "
            f"{state['ExitCode']}."
        )

    if state["OOMKilled"]:
        raise RuntimeError(
            "Probe exceeded its memory budget."
        )

    if result.returncode != 0:
        raise RuntimeError(
            "Docker attach operation failed."
        )

    if "M05_RUNTIME_PROBE_OK" not in (
        result.stdout.splitlines()
    ):
        raise RuntimeError(
            "Runtime verification marker missing."
        )

    print("PASS trusted probe exit status")


def cleanup_container(name: str) -> None:
    removal = docker(
        "container",
        "rm",
        "--force",
        name,
        check=False,
    )

    if removal.returncode != 0:
        if "No such container" not in removal.stderr:
            raise RuntimeError(
                f"Container removal failed: "
                f"{removal.stderr}"
            )

    remaining = docker(
        "container",
        "ls",
        "--all",
        "--format",
        "{{.Names}}",
    ).stdout.splitlines()

    if name in remaining:
        raise RuntimeError(
            f"Sandbox cleanup is unverified: {name}"
        )

    print("PASS temporary sandbox removed")


def main() -> int:
    parser = argparse.ArgumentParser(
        description=(
            "QuantDesk M05 Phase 6.2 "
            "trusted runtime smoke test"
        ),
    )

    parser.add_argument(
        "--image",
        required=True,
        help="Immutable local Docker image ID",
    )

    arguments = parser.parse_args()

    name = (
        "quantdesk-m05-smoke-"
        + uuid.uuid4().hex
    )

    verify_docker()
    verify_image(arguments.image)

    try:
        create_container(
            name,
            arguments.image,
        )

        execute_probe(name)

    finally:
        cleanup_container(name)

    print()
    print("M05 PHASE 6.2 RUNTIME SMOKE TEST PASSED")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
