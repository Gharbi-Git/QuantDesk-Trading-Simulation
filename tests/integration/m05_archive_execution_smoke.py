
"""M05 Phase 6.3E archive-to-Python integration smoke test.

Controlled development demonstration only.

The harness executes a fixed embedded reference archive.
It is not a general-purpose researcher execution service.

Docker management remains outside the Python sandbox.
"""

from __future__ import annotations

import argparse
import json
import re
import uuid

from m05_runtime_smoke import (
    PROBE,
    docker,
    verify_docker,
    verify_image,
)


IMAGE_ID_PATTERN = re.compile(
    r"sha256:[0-9a-f]{64}"
)

RUN_LABEL = "io.quantdesk.demo"
PURPOSE_LABEL = "io.quantdesk.purpose"

PURPOSE = "m05-archive-execution"

REFERENCE_SUBPATH = (
    "attempt-reference/workspace"
)

EXPECTED_SOURCE_DIGEST = (
    "sha256:"
    "cf16c7aaa90d0722350d38da60ecb9f9f"
    "539b580ab7d59449ea946d2ce931c45"
)

EXPECTED_OUTPUT = "QuantDesk"

INITIALIZATION_SCRIPT = (
    'test -z "$(ls -A /staging)" '
    "&& chmod 0700 /staging "
    "&& chown 65532:65532 /staging"
)


WORKSPACE_PROBE = r"""

root = Path("/workspace")

expected_paths = {
    "empty.py",
    "main.py",
    "models",
    "models/analyse_\u00e9.py",
    "models/empty_folder",
    "requirements.txt",
}

actual_paths = {
    path.relative_to(root).as_posix()
    for path in root.rglob("*")
}

require(
    actual_paths == expected_paths,
    "Materialized workspace paths do not match",
)

passed("exact materialized workspace structure")

require(
    (root / "main.py").read_bytes()
    == b"print('QuantDesk')\n",
    "Reference main.py content mismatch",
)

require(
    (root / "requirements.txt").read_bytes()
    == b"numpy\n",
    "Reference requirements.txt content mismatch",
)

require(
    (root / "empty.py").read_bytes() == b"",
    "Empty source file was not preserved",
)

require(
    not list(
        (root / "models/empty_folder").iterdir()
    ),
    "Empty source directory was not preserved",
)

unicode_content = (
    "# Analyse financi\u00e8re "
    "\u2014 \u0394, \u03c3, \u20ac\r\n"
    "message = '\u4f60\u597d'\r\n"
).encode("utf-8")

require(
    (
        root / "models/analyse_\u00e9.py"
    ).read_bytes() == unicode_content,
    "Unicode source content mismatch",
)

passed("exact source bytes preserved")
passed("Unicode filename and CRLF preserved")

require(
    not (root / "manifest.json").exists(),
    "Infrastructure manifest exposed as source",
)

require(
    not Path("/staging").exists(),
    "Private staging root exposed",
)

passed("only source workspace is exposed")

for path in root.rglob("*"):
    require(
        not path.is_symlink(),
        f"Unexpected symbolic link: {path}",
    )

    if path.is_file():
        require(
            stat.S_IMODE(path.stat().st_mode)
            == 0o444,
            f"Unexpected file permissions: {path}",
        )

passed("materialized source permissions")


def expect_denied(operation, description):
    try:
        operation()

    except OSError as error:
        require(
            error.errno in {
                errno.EROFS,
                errno.EACCES,
                errno.EPERM,
            },
            f"Unexpected filesystem error: {error}",
        )

    else:
        raise RuntimeError(
            f"Unexpected permitted operation: "
            f"{description}"
        )

    passed(description)


main_file = root / "main.py"

expect_denied(
    lambda: main_file.write_bytes(
        b"unexpected mutation"
    ),
    "existing source modification denied",
)

expect_denied(
    lambda: (root / "injected.py").touch(),
    "new source file creation denied",
)

expect_denied(
    lambda: (root / "injected-folder").mkdir(),
    "new source directory creation denied",
)

expect_denied(
    lambda: main_file.rename(
        root / "renamed.py"
    ),
    "source rename denied",
)

expect_denied(
    lambda: main_file.unlink(),
    "source deletion denied",
)

expect_denied(
    lambda: main_file.chmod(0o644),
    "source permission modification denied",
)

require(
    main_file.read_bytes()
    == b"print('QuantDesk')\n",
    "Reference source was modified",
)

passed("source remains unchanged")

print(
    "M05_MOUNTED_WORKSPACE_PROBE_OK",
    flush=True,
)
"""


def inspect_image(image_id: str) -> dict:
    if IMAGE_ID_PATTERN.fullmatch(image_id) is None:
        raise ValueError(
            "A complete immutable image ID is required."
        )

    result = docker(
        "image",
        "inspect",
        image_id,
    )

    image = json.loads(result.stdout)[0]

    if image["Id"] != image_id:
        raise RuntimeError(
            "Image identity mismatch."
        )

    if image["Os"] != "linux":
        raise RuntimeError(
            "Linux image required."
        )

    return image


def verify_stager_image(image_id: str) -> None:
    image = inspect_image(image_id)

    if image["Config"]["User"] != "65532:65532":
        raise RuntimeError(
            "Stager image must declare UID/GID 65532."
        )

    print(
        f"PASS trusted staging image: {image_id}"
    )


class Demonstration:
    def __init__(
        self,
        stager_image: str,
        python_image: str,
    ) -> None:
        self.stager_image = stager_image
        self.python_image = python_image

        self.run_id = uuid.uuid4().hex

        self.volume_name = (
            "quantdesk-m05-source-"
            + self.run_id
        )

    @property
    def label(self) -> str:
        return f"{RUN_LABEL}={self.run_id}"

    def create_volume(self) -> None:
        docker(
            "volume",
            "create",
            "--driver",
            "local",
            "--label",
            self.label,
            "--label",
            f"{PURPOSE_LABEL}={PURPOSE}",
            self.volume_name,
        )

        volume = json.loads(
            docker(
                "volume",
                "inspect",
                self.volume_name,
            ).stdout
        )[0]

        labels = volume.get("Labels") or {}

        if labels.get(RUN_LABEL) != self.run_id:
            raise RuntimeError(
                "Volume ownership label mismatch."
            )

        if volume["Driver"] != "local":
            raise RuntimeError(
                "Unexpected staging volume driver."
            )

        if volume.get("Options"):
            raise RuntimeError(
                "Unexpected staging volume options."
            )

        print(
            "PASS dedicated temporary Linux volume created"
        )

    def staging_mount(self) -> str:
        return (
            "type=volume,"
            f"source={self.volume_name},"
            "target=/staging,"
            "volume-nocopy"
        )

    def workspace_mount(self) -> str:
        return (
            "type=volume,"
            f"source={self.volume_name},"
            "target=/workspace,"
            f"volume-subpath={REFERENCE_SUBPATH},"
            "readonly,"
            "volume-nocopy"
        )

    def run_container(
        self,
        suffix: str,
        image: str,
        options: list[str],
        arguments: list[str],
        *,
        timeout: int,
        verify_workspace: bool = False,
    ) -> str:
        name = (
            f"quantdesk-m05-{self.run_id}-{suffix}"
        )

        creation = docker(
            "container",
            "create",
            "--name",
            name,
            "--label",
            self.label,
            "--label",
            f"{PURPOSE_LABEL}={PURPOSE}",
            "--pull=never",
            "--network=none",
            "--restart=no",
            *options,
            image,
            *arguments,
        )

        container_id = creation.stdout.strip()

        if re.fullmatch(
            r"[0-9a-f]{64}",
            container_id,
        ) is None:
            raise RuntimeError(
                "Docker returned an invalid container ID."
            )

        inspection = self.inspect_container(
            container_id
        )

        labels = (
            inspection["Config"].get("Labels")
            or {}
        )

        if labels.get(RUN_LABEL) != self.run_id:
            raise RuntimeError(
                "Container ownership label mismatch."
            )

        if inspection["Image"] != image:
            raise RuntimeError(
                "Container image identity mismatch."
            )

        if verify_workspace:
            self.verify_workspace_mount(
                inspection
            )

        result = docker(
            "container",
            "start",
            "--attach",
            container_id,
            timeout=timeout,
            check=False,
        )

        inspection = self.inspect_container(
            container_id
        )

        state = inspection["State"]

        if result.stdout:
            print(result.stdout, end="")

        if result.stderr:
            print(result.stderr, end="")

        if (
            result.returncode != 0
            or state["Status"] != "exited"
            or state["Running"]
            or state["ExitCode"] != 0
            or state["OOMKilled"]
        ):
            raise RuntimeError(
                f"Container {suffix} failed: "
                f"{state}"
            )

        # All containers are removed before the next
        # demonstration step begins. In particular,
        # no writable staging container remains alive
        # while the Python sandbox is executing.

        docker(
            "container",
            "rm",
            container_id,
        )

        remaining = self.container_ids()

        if container_id in remaining:
            raise RuntimeError(
                "Container cleanup was not verified."
            )

        print(
            f"PASS {suffix} container removed"
        )

        return result.stdout

    @staticmethod
    def inspect_container(
        container_id: str,
    ) -> dict:
        return json.loads(
            docker(
                "container",
                "inspect",
                container_id,
            ).stdout
        )[0]

    def verify_workspace_mount(
        self,
        inspection: dict,
    ) -> None:
        mounts = [
            mount
            for mount in inspection["Mounts"]
            if mount["Destination"] == "/workspace"
        ]

        if len(mounts) != 1:
            raise RuntimeError(
                "Exactly one source workspace mount is required."
            )

        mount = mounts[0]

        if (
            mount["Type"] != "volume"
            or mount.get("Name") != self.volume_name
            or mount["RW"] is not False
        ):
            raise RuntimeError(
                "Workspace mount is not the expected read-only volume."
            )

        configured_mounts = [
            mount_config
            for mount_config in inspection[
                "HostConfig"
            ].get("Mounts", [])
            if mount_config.get("Target")
            == "/workspace"
        ]

        if len(configured_mounts) != 1:
            raise RuntimeError(
                "Workspace mount configuration is unavailable."
            )

        configured = configured_mounts[0]

        volume_options = (
            configured.get("VolumeOptions")
            or {}
        )

        if (
            configured.get("ReadOnly") is not True
            or volume_options.get("Subpath")
            != REFERENCE_SUBPATH
        ):
            raise RuntimeError(
                "Workspace subdirectory policy mismatch."
            )

        if not inspection["HostConfig"][
            "ReadonlyRootfs"
        ]:
            raise RuntimeError(
                "Python root filesystem is not read-only."
            )

        if inspection["HostConfig"]["Privileged"]:
            raise RuntimeError(
                "Privileged Python execution is prohibited."
            )

        if inspection["Config"]["User"] != (
            "65532:65532"
        ):
            raise RuntimeError(
                "Unexpected Python execution identity."
            )

        print(
            "PASS Docker read-only workspace mount verified"
        )

    def initialize_volume(self) -> None:
        self.run_container(
            "initialize",
            self.python_image,
            [
                "--user=0:0",
                "--read-only",
                "--cap-drop=ALL",
                "--cap-add=CHOWN",
                "--security-opt=no-new-privileges=true",
                "--mount",
                self.staging_mount(),
                "--entrypoint",
                "/bin/sh",
            ],
            [
                "-eu",
                "-c",
                INITIALIZATION_SCRIPT,
            ],
            timeout=30,
        )

        print(
            "PASS private staging ownership initialized"
        )

    def stage_reference_workspace(self) -> None:
        output = self.run_container(
            "stage",
            self.stager_image,
            [
                "--user=65532:65532",
                "--cap-drop=ALL",
                "--security-opt=no-new-privileges=true",
                "--mount",
                self.staging_mount(),
                "--entrypoint",
                "/usr/local/cargo/bin/cargo",
            ],
            [
                "run",
                "--quiet",
                "--locked",
                "--offline",
                "--example",
                "stage_reference_workspace",
            ],
            timeout=120,
        )

        lines = output.splitlines()

        if (
            "M05_REFERENCE_WORKSPACE_READY"
            not in lines
        ):
            raise RuntimeError(
                "Reference staging marker missing."
            )

        if (
            f"SOURCE_DIGEST={EXPECTED_SOURCE_DIGEST}"
            not in lines
        ):
            raise RuntimeError(
                "Unexpected reference archive digest."
            )

        if "ENTRY_POINT=main.py" not in lines:
            raise RuntimeError(
                "Unexpected reference entry point."
            )

        print(
            "PASS trusted Rust source staging completed"
        )

    def python_options(self) -> list[str]:
        return [
            "--user=65532:65532",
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
            "--mount",
            self.workspace_mount(),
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
        ]

    def verify_source_workspace(
        self,
        suffix: str,
    ) -> None:
        output = self.run_container(
            suffix,
            self.python_image,
            self.python_options(),
            [
                "-c",
                PROBE + "\n" + WORKSPACE_PROBE,
            ],
            timeout=60,
            verify_workspace=True,
        )

        lines = output.splitlines()

        if "M05_RUNTIME_PROBE_OK" not in lines:
            raise RuntimeError(
                "Existing runtime security probe failed."
            )

        if (
            "M05_MOUNTED_WORKSPACE_PROBE_OK"
            not in lines
        ):
            raise RuntimeError(
                "Mounted workspace probe failed."
            )

        print(
            "PASS mounted workspace and runtime controls"
        )

    def execute_reference(self) -> None:
        output = self.run_container(
            "execute",
            self.python_image,
            self.python_options(),
            [
                "/workspace/main.py",
            ],
            timeout=60,
            verify_workspace=True,
        )

        if output.splitlines() != [
            EXPECTED_OUTPUT
        ]:
            raise RuntimeError(
                "Unexpected reference Python output."
            )

        print(
            "PASS actual reference Python execution"
        )

    def container_ids(self) -> list[str]:
        return docker(
            "container",
            "ls",
            "--all",
            "--quiet",
            "--no-trunc",
            "--filter",
            f"label={self.label}",
        ).stdout.splitlines()

    def volume_names(self) -> list[str]:
        return docker(
            "volume",
            "ls",
            "--quiet",
            "--filter",
            f"label={self.label}",
        ).stdout.splitlines()

    def cleanup(self) -> None:
        # Remove only resources carrying this run's
        # unique trusted ownership label.

        for container_id in self.container_ids():
            docker(
                "container",
                "rm",
                "--force",
                container_id,
            )

        if self.container_ids():
            raise RuntimeError(
                "Container cleanup remains uncertain."
            )

        # Never remove the source volume before
        # verifying that all demonstration containers
        # have been removed.

        volumes = self.volume_names()

        if any(
            name != self.volume_name
            for name in volumes
        ):
            raise RuntimeError(
                "Unexpected volume associated with this run."
            )

        if self.volume_name in volumes:
            docker(
                "volume",
                "rm",
                self.volume_name,
            )

        remaining_volumes = docker(
            "volume",
            "ls",
            "--quiet",
        ).stdout.splitlines()

        if self.volume_name in remaining_volumes:
            raise RuntimeError(
                "Volume cleanup remains uncertain."
            )

        print(
            "PASS all demonstration containers removed"
        )

        print(
            "PASS temporary source volume removed"
        )

    def run(self) -> None:
        print(f"Demonstration ID: {self.run_id}")

        try:
            self.create_volume()

            self.initialize_volume()

            self.stage_reference_workspace()

            self.verify_source_workspace(
                "verify-before"
            )

            self.execute_reference()

            # Verify the exact source again after
            # the reference program has executed.

            self.verify_source_workspace(
                "verify-after"
            )

        finally:
            self.cleanup()


def main() -> int:
    parser = argparse.ArgumentParser(
        description=(
            "M05 Phase 6.3E controlled archive "
            "execution smoke test"
        ),
    )

    parser.add_argument(
        "--stager-image",
        required=True,
        help="Immutable local Rust test image ID",
    )

    parser.add_argument(
        "--python-image",
        required=True,
        help="Immutable local Python runtime image ID",
    )

    arguments = parser.parse_args()

    verify_docker()

    verify_stager_image(
        arguments.stager_image
    )

    verify_image(
        arguments.python_image
    )

    demonstration = Demonstration(
        arguments.stager_image,
        arguments.python_image,
    )

    demonstration.run()

    print()
    print(
        "M05 PHASE 6.3E "
        "ARCHIVE EXECUTION SMOKE TEST PASSED"
    )

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
