"""Deploy the M01 native market-data worker on the exclusive offline pilot."""

import argparse
import shutil
import uuid
from pathlib import Path

import i7f_deploy as d
import i67_native as n
import p9b_native as q
import r6_deploy as r6
import research_environment_parquet as env


OLD_DIGEST = (
    "sha256:61cfddb01a2f90a425ea43dcc6ccf88a"
    "19c03818fbaddfd3fee5aca296bcf883"
)

NEW_DIGEST = (
    "sha256:cb7861b455a505a132c6bbd15bb51a5"
    "f905dfe09c9c9f966d1924f89c5e10b4d"
)

OLD_WORKER_IMAGE = (
    "sha256:95c10542e80c10c4f6a4ea0630367ef"
    "dd6c14c18b981761b9c6bc9a0704aa0f4"
)

WORKER_IMAGE = (
    "sha256:0ea308ddf186c3b9321628befc34f933"
    "c16e3c5942532334ea3d67c937ec3303"
)

PROVISIONER_IMAGE = (
    "sha256:65d6c3986d6fe84f05102600e4ec286"
    "fc8ad02086de6b01dad1222961f3a6c23"
)

SDK_HASH = (
    "sha256:a819fa79bd858f38b1ab06b442cc1c1"
    "c4bb1dd9b82310a5a1471bffd33d94726"
)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--confirm-exclusive-offline-pilot",
        action="store_true",
        required=True,
    )
    parser.parse_args()

    info = r6.idle()

    q.require(
        info["Image"] == OLD_WORKER_IMAGE,
        "Unexpected original worker image",
    )

    mounts = {
        m["Destination"]: m for m in info["Mounts"]
    }

    q.require(
        len(mounts) == len(info["Mounts"]) == 9,
        "Unexpected mount inventory",
    )

    old_control = d.daemon_path(
        d.mount(info["Mounts"], "/i7f", False)
    )

    old_control_local = env.daemon_to_local(
        str(old_control)
    )

    q.require(
        d.mount(info["Mounts"], "/i7f-control", True)
        == str(old_control / "control"),
        "Unexpected original control mount",
    )

    cfg = env.read_json(
        old_control_local / "worker.json"
    )

    maintenance = env.read_json(
        old_control_local / "maintenance.json"
    )

    digest, selected, plan, state = (
        env.profile_from_config(cfg, maintenance)
    )

    q.require(
        digest == OLD_DIGEST,
        "Unexpected original environment",
    )

    old_lock = env.read_lock(OLD_DIGEST)
    new_lock = env.read_lock(NEW_DIGEST)

    old_pins = env.pins(old_lock)
    new_pins = env.pins(new_lock)

    env.validate_expansion(old_pins, new_pins)

    q.require(
        len(old_pins) == 20
        and len(new_pins) == 21
        and set(new_pins) - set(old_pins)
        == {"quantdesk-strategy-sdk"},
        "Unexpected environment expansion",
    )

    sdk = new_pins["quantdesk-strategy-sdk"]

    q.require(
        sdk["version"] == "0.1.0"
        and sdk["sha256"] == SDK_HASH,
        "SDK identity mismatch",
    )

    docker = d.admin.Docker(d.cycle.HOST)

    q.require(
        cfg["engineId"] == docker.engine(),
        "Docker engine identity mismatch",
    )

    for tag, expected in (
        (
            "quantdesk-strategy-runner:m01-native-acceptance",
            WORKER_IMAGE,
        ),
        (
            "quantdesk-source-provisioner:m01-native",
            PROVISIONER_IMAGE,
        ),
    ):
        actual = n.docker(
            "image", "inspect", tag,
            "--format", "{{.Id}}",
        )

        q.require(
            actual == expected,
            "Approved image identity mismatch",
        )

    root = state / NEW_DIGEST[7:]

    receipt = env.read_json(
        env.STATE / NEW_DIGEST[7:] / "receipt.json"
    )

    volume = "quantdesk-m05-env-" + NEW_DIGEST[7:]

    q.require(
        receipt["lockDigest"] == NEW_DIGEST
        and receipt["engineId"] == docker.engine()
        and receipt["volume"] == volume,
        "Environment receipt mismatch",
    )

    d.admin.assert_volume(
        docker.volume(volume),
        volume,
        d.admin.labels(
            NEW_DIGEST,
            selected["imageId"],
            docker.engine(),
        ),
    )

    q.require(
        not docker.consumers(volume),
        "New environment already has consumers",
    )

    stage = d.daemon_path(
        "/run/desktop/mnt/host/c/QuantDesk/phase-d/m01-sdk"
    )

    phase = str(stage.parent)

    q.require(
        d.mount(info["Mounts"], phase, False) == phase,
        "Approved wheel directory mount mismatch",
    )

    cfg["provisionerImageId"] = PROVISIONER_IMAGE

    cfg["settings"]["environmentCoordinationDigest"] = (
        NEW_DIGEST
    )

    selected.update(
        digest=NEW_DIGEST,
        lockPath=str(root / "lock.json"),
        receiptPath=str(root / "receipt.json"),
    )

    plan.update(
        digest=NEW_DIGEST,
        lock=str(root / "lock.json"),
        wheelhouse=str(stage / "wheelhouse"),
        catalog=str(stage / "catalog.json"),
        request=str(stage / "request.json"),
    )

    env.profile_from_config(cfg, maintenance)

    suffix = uuid.uuid4().hex[:12]

    new_control = (
        old_control.parent / ("m01-native-" + suffix)
    )

    new_control_local = env.daemon_to_local(
        str(new_control)
    )

    new_control_local.mkdir(exist_ok=False)
    (new_control_local / "control").mkdir()

    d.write_json(
        new_control_local / "worker.json", cfg
    )

    d.write_json(
        new_control_local / "maintenance.json",
        maintenance,
    )

    shutil.copyfile(
        old_control_local / "i7f_maintenance.py",
        new_control_local / "i7f_maintenance.py",
    )

    args = []

    for destination, mount in mounts.items():

        if destination == "/i7f":
            args += d.bind(
                new_control, destination, True
            )

        elif destination == "/i7f-control":
            args += d.bind(
                new_control / "control",
                destination,
                False,
            )

        elif mount["Type"] == "volume":
            q.require(
                destination == "/state"
                and mount["Name"] == n.STATE_VOLUME,
                "Unexpected named volume",
            )

            args += [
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

            args += d.bind(
                mount["Source"],
                destination,
                not mount["RW"],
            )

    candidate = d.WORKER + "-m01-candidate-" + suffix
    backup = d.WORKER + "-m01-preserved-" + suffix

    n.docker(
        "create",
        "--pull=never",
        "--name", candidate,
        "--restart=no",
        "--stop-timeout", "200",
        "--user", "0:0",
        "--pid=host",
        "--cgroupns=host",
        "--network", "bridge",
        "--cap-drop", "ALL",
        "--cap-add", "SYS_PTRACE",
        "--cap-add", "DAC_OVERRIDE",
        "--security-opt",
        "no-new-privileges=true",
        *args,
        "--entrypoint",
        "/opt/quantdesk/bin/quantdesk-strategy-runner",
        WORKER_IMAGE,
        "--config",
        "/i7f/worker.json",
    )

    created = d.inspect(candidate)

    q.require(
        created["Image"] == WORKER_IMAGE
        and created["State"]["Status"] == "created"
        and len(created["Mounts"]) == 9,
        "Candidate worker verification failed",
    )

    q.require(
        d.mount(created["Mounts"], "/i7f", False)
        == str(new_control),
        "Candidate control mount mismatch",
    )

    q.require(
        r6.idle()["Id"] == info["Id"],
        "Original worker changed during deployment",
    )

    n.docker("rename", d.WORKER, backup)
    n.docker("rename", candidate, d.WORKER)

    print("Preserved worker:", backup)
    print("New control directory:", new_control_local)
    print("Worker image:", WORKER_IMAGE)
    print("Provisioner image:", PROVISIONER_IMAGE)
    print("Environment:", NEW_DIGEST)
    print("M01_NATIVE_WORKER_DEPLOYED_OK")


if __name__ == "__main__":
    main()