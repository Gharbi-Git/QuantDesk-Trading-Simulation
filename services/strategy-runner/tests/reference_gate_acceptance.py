
"""M05 trusted startup gate acceptance.

Run from the QuantDesk repository root.

Uses explicit subprocess argument lists to preserve the
exact multiline launcher source on Windows.

This is a trusted development acceptance harness,
not a production execution or cleanup mechanism.
"""

import json
import re
import shutil
import subprocess
import sys
import time
import uuid
from pathlib import Path


ROOT = Path(__file__).resolve().parents[3]

DOCKER = shutil.which("docker.exe") or shutil.which("docker")

DOCKER_HOST = "npipe:////./pipe/dockerDesktopLinuxEngine"

RUNTIME_IMAGE = "quantdesk-python-core:0.1.0"

GATE_EXECUTABLE = "/usr/local/bin/python3"

TEST_SELECTOR = None

READY_MARKER = "M05_TRUSTED_REFERENCE_GATE_READY"

LAUNCHER_PATH = (
    ROOT
    / "services"
    / "strategy-runner"
    / "src"
    / "runtime"
    / "reference_gate.py"
)

FIXTURE_PATH = (
    ROOT
    / "services"
    / "strategy-runner"
    / "tests"
    / "fixtures"
    / "reference_gate"
    / "main.py"
)


def docker(*arguments, timeout=20):
    result = subprocess.run(
        [DOCKER, "--host", DOCKER_HOST, *arguments],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
        shell=False,
        check=False,
    )

    if result.returncode != 0:
        raise RuntimeError(
            f"Docker command failed: {arguments[:2]}\n"
            f"Exit code: {result.returncode}\n"
            f"stdout: {result.stdout}\n"
            f"stderr: {result.stderr}"
        )

    return result.stdout.strip()


def inspect(container_id):
    document = docker(
        "container",
        "inspect",
        "--format",
        "{{json .}}",
        container_id,
    )

    return json.loads(document)


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def verify_identity(
    document,
    container_id,
    token,
    parent,
    launcher_arguments,
):
    require(
        document["Id"] == container_id,
        "Container identity mismatch",
    )

    require(
        document["Config"]["Labels"]["io.quantdesk.test"]
        == token,
        "Test ownership mismatch",
    )

    require(
        document["HostConfig"]["CgroupParent"] == parent,
        "Configured cgroup parent mismatch",
    )

    require(
        document["Path"] == GATE_EXECUTABLE,
        "Unexpected launcher executable",
    )

    require(
        document["Args"] == launcher_arguments,
        "Launcher arguments were modified",
    )

    require(
        document["RestartCount"] == 0,
        "Unexpected container restart",
    )


def print_diagnostics(container_id):
    print("\n--- FAILURE DIAGNOSTICS ---")

    try:
        document = inspect(container_id)

        print(
            json.dumps(
                {
                    "Id": document["Id"],
                    "Path": document["Path"],
                    "Args": document["Args"],
                    "State": document["State"],
                    "CgroupParent": (
                        document["HostConfig"]["CgroupParent"]
                    ),
                },
                indent=2,
            )
        )

        print("\nContainer logs:")

        logs = docker(
            "container",
            "logs",
            container_id,
        )

        print(logs or "(empty)")

    except Exception as error:
        print(f"Diagnostic failure: {error}")

    print("--- END DIAGNOSTICS ---\n")


def wait_for_exit(container_id, deadline):
    while time.monotonic() < deadline:
        document = inspect(container_id)

        if document["State"]["Status"] == "exited":
            return document

        time.sleep(0.1)

    raise RuntimeError(
        "Timed out waiting for container exit"
    )


def run_probe(
    mode,
    expected_exit,
    image_id,
    test_image,
    launcher,
):
    token = uuid.uuid4().hex

    digest = token + uuid.uuid4().hex

    parent = f"/quantdesk/m05/{digest}"

    name = f"quantdesk-m05-gate-{token}"

    launcher_arguments = [
        "-I",
        "-S",
        "-B",
        "-u",
        "-c",
        launcher,
    ]

    container_id = None

    print(f"\n=== GATE_MODE={mode} ===", flush=True)

    try:
        container_id = docker(
            "container",
            "create",

            "--name", name,

            "--label",
            f"io.quantdesk.test={token}",

            "--label",
            "io.quantdesk.purpose=m05-gate-test",

            "--pull=never",

            "--runtime=runc",

            "--cgroup-parent", parent,

            "--cgroupns=private",

            "--network=none",

            "--ipc=private",

            "--read-only",

            "--user", "65532:65532",

            "--workdir", "/workspace",

            "--cap-drop=ALL",

            "--security-opt=no-new-privileges=true",

            "--restart=no",

            "--init=false",

            "--no-healthcheck",

            # Bounded diagnostic logs are enabled
            # exclusively for this development test.
            "--log-driver=json-file",

            "--log-opt", "max-size=1m",

            "--log-opt", "max-file=1",

            "--stop-signal=SIGTERM",

            "--stop-timeout=2",

            "--cpus=1",

            "--memory=1g",

            "--memory-swap=1g",

            "--pids-limit=32",

            "--mount",
            (
                f"type=bind,source={FIXTURE_PATH},"
                "target=/workspace/main.py,readonly"
            ),

            "--entrypoint", GATE_EXECUTABLE,

            image_id,

            *launcher_arguments,
        )

        require(
            re.fullmatch(
                r"[a-f0-9]{64}",
                container_id,
            ) is not None,
            "Invalid container creation response",
        )

        print(f"CONTAINER_ID={container_id}")
        print(f"DOCKER_PARENT={parent}")

        # Verify the exact received command before
        # any launcher process is started.
        created = inspect(container_id)

        verify_identity(
            created,
            container_id,
            token,
            parent,
            launcher_arguments,
        )

        require(
            created["State"]["Status"] == "created",
            "Container is not in its initial state",
        )

        print(
            "PASS exact launcher arguments preserved",
            flush=True,
        )

        docker(
            "container",
            "start",
            container_id,
        )

        before = inspect(container_id)

        verify_identity(
            before,
            container_id,
            token,
            parent,
            launcher_arguments,
        )

        state = before["State"]

        print(
            f"INITIAL_STATE={state['Status']}",
            flush=True,
        )

        require(
            state["Running"] is True
            and state["Pid"] > 0,
            "Trusted launcher exited before readiness",
        )

        pid = state["Pid"]

        started_at = state["StartedAt"]

        print(f"CONTAINER_PID={pid}")

        # Independent native Linux membership and
        # launcher readiness observation.
        output = docker(
            "run",
            "--rm",

            "--pull=never",

            "--network=none",

            "--pid=host",

            "--cgroupns=host",

            "--cap-drop=ALL",

            "--security-opt=no-new-privileges=true",

            "--env",
            f"QUANTDESK_TEST_GATE_PID={pid}",

            "--env",
            f"QUANTDESK_TEST_GATE_CONTAINER={container_id}",

            "--env",
            f"QUANTDESK_TEST_GATE_PARENT={parent}",

            test_image,

            "cargo",
            "test",
            "--locked",
            "--offline",
            "--lib",
            "--",
            "--ignored",
            "--exact",
            TEST_SELECTOR,
            "--nocapture",
            timeout=20,
        )

        print(output, flush=True)

        require(
            READY_MARKER in output.splitlines(),
            "Native readiness marker missing",
        )

        require(
            "test result: ok. 1 passed;" in output,
            "Exactly one native readiness test must pass",
        )

        after = inspect(container_id)

        verify_identity(
            after,
            container_id,
            token,
            parent,
            launcher_arguments,
        )

        require(
            after["State"]["Running"] is True
            and after["State"]["Pid"] == pid
            and after["State"]["StartedAt"] == started_at,
            "Launcher identity changed during observation",
        )

        print("PASS stable launch identity")

        if mode == "release":
            response = docker(
                "container",
                "kill",
                "--signal=SIGUSR1",
                container_id,
            )

            require(
                response == container_id,
                "Unexpected release response",
            )

            print("PASS release signal delivered")

        elif mode == "cancel":
            response = docker(
                "container",
                "stop",
                "--timeout=2",
                container_id,
            )

            require(
                response == container_id,
                "Unexpected cancellation response",
            )

            print("PASS cancellation requested")

        elif mode == "timeout":
            print("PASS withholding authorization")

        else:
            raise RuntimeError("Unsupported gate mode")

        final = wait_for_exit(
            container_id,
            time.monotonic() + 40,
        )

        verify_identity(
            final,
            container_id,
            token,
            parent,
            launcher_arguments,
        )

        final_state = final["State"]

        require(
            final_state["Status"] == "exited"
            and final_state["Running"] is False
            and final_state["Pid"] == 0
            and final_state["OOMKilled"] is False
            and final_state["StartedAt"] == started_at,
            "Unexpected terminal container state",
        )

        require(
            final_state["ExitCode"] == expected_exit,
            (
                f"Expected exit code {expected_exit}, "
                f"received {final_state['ExitCode']}"
            ),
        )

        print(f"EXIT_CODE={final_state['ExitCode']}")
        print(f"PASS gate outcome: {mode}")

        # Only remove successfully verified test
        # containers. Never use forced removal.
        removed = docker(
            "container",
            "rm",
            container_id,
        )

        require(
            removed == container_id,
            "Unexpected container removal response",
        )

        remaining = docker(
            "ps",
            "-a",
            "--quiet",
            "--no-trunc",
            "--filter",
            f"label=io.quantdesk.test={token}",
        )

        require(
            not remaining,
            "Temporary test container still exists",
        )

        print("PASS temporary gate container removed")

    except Exception:
        if container_id and re.fullmatch(
            r"[a-f0-9]{64}",
            container_id,
        ):
            print_diagnostics(container_id)

            try:
                current = inspect(container_id)

                if (
                    current["Id"] == container_id
                    and current["Config"]["Labels"].get(
                        "io.quantdesk.test"
                    ) == token
                    and current["State"]["Running"]
                ):
                    docker(
                        "container",
                        "stop",
                        "--timeout=2",
                        container_id,
                    )

                    print(
                        "PASS failed test container stopped"
                    )

            except Exception as error:
                print(f"Cleanup uncertainty: {error}")

            print(
                f"PRESERVED_TEST_CONTAINER={container_id}"
            )

        else:
            print(f"PLANNED_TEST_CONTAINER={name}")

        raise

def discover_test_selector(test_image):
    output = docker(
        "run",
        "--rm",
        "--pull=never",
        "--network=none",
        test_image,
        "cargo",
        "test",
        "--locked",
        "--offline",
        "--lib",
        "--",
        "--list",
        timeout=30,
    )

    suffix = "::observes_live_reference_gate: test"

    matches = [
        line.removesuffix(": test")
        for line in output.splitlines()
        if line.endswith(suffix)
        and line.startswith("runtime::reference_gate::")
    ]

    require(
        len(matches) == 1,
        (
            "Expected exactly one registered native gate test. "
            f"Found: {matches}"
        ),
    )

    print(
        f"TEST_SELECTOR={matches[0]}",
        flush=True,
    )

    return matches[0]
def main():
    global TEST_SELECTOR
    require(
        DOCKER is not None,
        "Docker executable unavailable",
    )

    require(
        len(sys.argv) == 2,
        "Usage: reference_gate_acceptance.py TEST_IMAGE",
    )

    test_image = sys.argv[1]

    require(
        FIXTURE_PATH.is_file(),
        "Trusted fixture unavailable",
    )

    launcher = (
        LAUNCHER_PATH
        .read_text(encoding="utf-8")
        .rstrip("\r\n")
    )

    # Verify Python syntax locally without executing
    # the launcher.
    compile(
        launcher,
        str(LAUNCHER_PATH),
        "exec",
    )

    require(
        docker(
            "info",
            "--format",
            "{{.CgroupDriver}}",
        ) == "cgroupfs",
        "Expected cgroupfs driver",
    )

    require(
        docker(
            "info",
            "--format",
            "{{.CgroupVersion}}",
        ) == "2",
        "Expected cgroup v2",
    )

    image_id = docker(
        "image",
        "inspect",
        RUNTIME_IMAGE,
        "--format",
        "{{.Id}}",
    )

    require(
        re.fullmatch(
            r"sha256:[a-f0-9]{64}",
            image_id,
        ) is not None,
        "Invalid runtime image identity",
    )

    test_image_id = docker(
        "image",
        "inspect",
        test_image,
        "--format",
        "{{.Id}}",
    )

    require(
        re.fullmatch(
            r"sha256:[a-f0-9]{64}",
            test_image_id,
        ) is not None,
        "Invalid observer image identity",
    )
    TEST_SELECTOR = discover_test_selector(test_image_id)

    run_probe(
        "release",
        42,
        image_id,
        test_image_id,
        launcher,
    )

    run_probe(
        "cancel",
        143,
        image_id,
        test_image_id,
        launcher,
    )

    run_probe(
        "timeout",
        124,
        image_id,
        test_image_id,
        launcher,
    )
    

    print("\nM05_TRUSTED_GATE_ACCEPTANCE_OK")


if __name__ == "__main__":
    main()
