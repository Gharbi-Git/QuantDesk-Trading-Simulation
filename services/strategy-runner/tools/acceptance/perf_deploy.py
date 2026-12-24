"""Deploy the fixed-resource M05 worker on the exclusive offline pilot."""

import argparse
import subprocess
import sys
import uuid

import i7f_deploy as d
import i67_native as n
import p9b_native as q
import r6_deploy as r6


IMAGE_TAG = "quantdesk-strategy-runner:m05-perf-acceptance"


def main():
    parser = argparse.ArgumentParser(description=__doc__)

    parser.add_argument(
        "--confirm-exclusive-offline-pilot",
        action="store_true",
        required=True,
    )

    parser.parse_args()

    info = r6.idle()

    mounts = {
        mount["Destination"]: mount
        for mount in info["Mounts"]
    }

    q.require(
        len(mounts) == len(info["Mounts"]) == 9,
        "Unexpected worker mount inventory",
    )

    journal = mounts["/state"]

    q.require(
        journal["Type"] == "volume"
        and journal["Name"] == n.STATE_VOLUME
        and journal["RW"],
        "Unexpected journal volume",
    )

    bridge = mounts["/bridge.py"]

    q.require(
        bridge["Type"] == "bind"
        and not bridge["RW"]
        and bridge["Source"].endswith("/https_bridge.py"),
        "Normal worker bridge required",
    )

    control = d.mount(info["Mounts"], "/i7f", False)

    image = q.digest(
        n.docker(
            "image",
            "inspect",
            IMAGE_TAG,
            "--format",
            "{{.Id}}",
        )
    )

    q.require(
        image != info["Image"],
        "New worker image required",
    )

    probe = """
import json
import os

with open("/i7f/worker.json", encoding="utf-8") as f:
    cfg = json.load(f)

settings = cfg["settings"]
budget = settings["budget"]

assert settings["workerId"] == "quantdesk-worker-01"
assert settings["observedRunAcceptance"] is True

assert budget["slots"] == 1
assert budget["perResearcher"] == 1
assert budget["cpuMillicores"] == 4000
assert budget["memoryBytes"] == 4294967296
assert budget["writableBytes"] == 268435456
assert budget["processes"] == 32
assert budget["outputBytes"] == 1048576

assert os.access(
    "/opt/quantdesk/bin/quantdesk-strategy-runner",
    os.X_OK,
)

assert os.access("/usr/local/bin/docker", os.X_OK)

print("M05_PERF_CONFIGURATION_OK")
"""

    result = n.docker(
        "run",
        "--rm",
        "--pull=never",
        "--network",
        "none",
        "--read-only",
        "--user",
        "0:0",
        "--cap-drop",
        "ALL",
        *d.bind(control, "/i7f"),
        "--entrypoint",
        "/usr/bin/python3",
        image,
        "-c",
        probe,
    )

    q.require(
        result == "M05_PERF_CONFIGURATION_OK",
        "New resource configuration not verified",
    )

    mount_args = []

    for destination, mount in mounts.items():
        if mount["Type"] == "volume":
            q.require(
                destination == "/state",
                "Unexpected named volume",
            )

            mount_args += [
                "--mount",
                "type=volume,source="
                + n.STATE_VOLUME
                + ",target=/state",
            ]

        else:
            q.require(
                mount["Type"] == "bind",
                "Unsupported worker mount",
            )

            mount_args += d.bind(
                mount["Source"],
                destination,
                not mount["RW"],
            )

    suffix = uuid.uuid4().hex[:12]

    backup = d.WORKER + "-perf-preserved-" + suffix
    candidate = d.WORKER + "-perf-candidate-" + suffix

    n.docker(
        "create",
        "--pull=never",
        "--name",
        candidate,
        "--restart=no",
        "--stop-timeout",
        "200",
        "--user",
        "0:0",
        "--pid=host",
        "--cgroupns=host",
        "--network",
        "bridge",
        "--cap-drop",
        "ALL",
        "--cap-add",
        "SYS_PTRACE",
        "--cap-add",
        "DAC_OVERRIDE",
        "--security-opt",
        "no-new-privileges=true",
        *mount_args,
        "--entrypoint",
        "/opt/quantdesk/bin/quantdesk-strategy-runner",
        image,
        "--config",
        "/i7f/worker.json",
    )

    q.require(
        r6.idle()["Id"] == info["Id"],
        "Original worker changed during deployment",
    )

    n.docker("rename", d.WORKER, backup)
    n.docker("rename", candidate, d.WORKER)

    print("M05_PERF_WORKER_DEPLOYED", flush=True)
    print("Preserved worker: " + backup, flush=True)
    print("New image: " + image, flush=True)


if __name__ == "__main__":
    try:
        main()
    except (
        q.Failure,
        ValueError,
        KeyError,
        TypeError,
        OSError,
        subprocess.SubprocessError,
    ) as exc:
        print(
            str(exc)
            if isinstance(exc, q.Failure)
            else "Deployment stopped: " + type(exc).__name__,
            file=sys.stderr,
        )
        sys.exit(1)