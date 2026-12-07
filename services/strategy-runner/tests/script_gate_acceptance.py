
"""M05 E5.1 general Python gate acceptance.

Runs inside the approved Linux Python Core image.

Exercises the actual embedded launcher using trusted
temporary test scripts and real Linux process signals.

This is not the production execution supervisor.

The writable workspace is exclusively a temporary
acceptance fixture. Researcher workspace mounts remain
read-only under the production sandbox policy.
"""

import os
import signal
import subprocess
import sys
import tempfile
import time
import unittest

from pathlib import Path


PYTHON_EXECUTABLE = "/usr/local/bin/python3"

LAUNCHER_PATH = Path(
    "/gate-runtime/script_gate.py"
)

WORKSPACE = Path("/workspace")

GATE_ARGUMENTS = [
    "-I",
    "-S",
    "-B",
    "-u",
    "-X",
    "utf8",
    "-c",
]

REQUIRED_SIGNAL_MASK = (
    (1 << (signal.SIGUSR1 - 1))
    | (1 << (signal.SIGTERM - 1))
)


def launcher_source():
    return (
        LAUNCHER_PATH.read_text(
            encoding="utf-8"
        )
        .replace("\r\n", "\n")
        .rstrip("\r\n")
    )


def stop_test_process(process):
    """Disposes only the subprocess created by this test."""

    if process.poll() is None:
        process.kill()

    process.communicate(timeout=5)


def signal_status(pid):
    """Reads readiness evidence for the trusted test child."""

    document = Path(
        f"/proc/{pid}/status"
    ).read_text(
        encoding="utf-8"
    )

    fields = {}

    for line in document.splitlines():
        if ":" not in line:
            continue

        key, value = line.split(":", 1)

        if key in (
            "SigCgt",
            "SigBlk",
            "SigIgn",
            "SigPnd",
            "ShdPnd",
        ):
            fields[key] = int(
                value.strip(),
                16,
            )

    return fields


class ScriptGateAcceptance(unittest.TestCase):

    def setUp(self):
        directory = tempfile.TemporaryDirectory(
            prefix="e5-gate-",
            dir=WORKSPACE,
        )

        self.addCleanup(
            directory.cleanup
        )

        self.root = Path(
            directory.name
        )

    def start_gate(self, *entry_arguments):
        process = subprocess.Popen(
            [
                PYTHON_EXECUTABLE,
                *GATE_ARGUMENTS,
                launcher_source(),
                *entry_arguments,
            ],
            cwd=WORKSPACE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            shell=False,
        )

        self.addCleanup(
            stop_test_process,
            process,
        )

        return process

    def await_ready(self, process):
        deadline = time.monotonic() + 5.0

        while time.monotonic() < deadline:
            self.assertIsNone(
                process.poll(),
                "Trusted gate exited before readiness",
            )

            fields = signal_status(
                process.pid
            )

            handlers_installed = (
                fields["SigCgt"]
                & REQUIRED_SIGNAL_MASK
            ) == REQUIRED_SIGNAL_MASK

            unavailable = (
                fields["SigBlk"]
                | fields["SigIgn"]
                | fields["SigPnd"]
                | fields["ShdPnd"]
            ) & REQUIRED_SIGNAL_MASK

            if handlers_installed and unavailable == 0:
                return

            time.sleep(0.01)

        self.fail(
            "Trusted gate did not become ready"
        )

    def create_marker_script(self):
        marker = self.root / "executed"

        script = self.root / "main.py"

        script.write_text(
            "from pathlib import Path\n"
            "Path(__file__).with_name("
            "'executed').write_text('yes')\n"
            "print('EXECUTED')\n",
            encoding="utf-8",
        )

        return script, marker

    def test_rejects_invalid_argument_configuration(self):
        invalid_arguments = [
            (),

            ("main.py",),

            ("/etc/example.py",),

            ("/workspace/../example.py",),

            ("/workspace/models/../main.py",),

            ("/workspace//main.py",),

            ("/workspace/requirements.txt",),

            ("/workspace/main.py", "extra"),
        ]

        for arguments in invalid_arguments:
            with self.subTest(arguments=arguments):
                process = self.start_gate(
                    *arguments
                )

                stdout, _stderr = process.communicate(
                    timeout=5
                )

                self.assertEqual(
                    process.returncode,
                    125,
                )

                self.assertEqual(
                    stdout,
                    "",
                )

        print(
            "PASS invalid launcher arguments rejected"
        )

    def test_releases_nested_unicode_script_with_sibling_import(self):
        nested = self.root / "models"

        nested.mkdir()

        helper = nested / "helper.py"

        helper.write_text(
            "VALUE = 42\n",
            encoding="utf-8",
        )

        script = nested / "-analyse é.PY"

        marker = nested / "executed"

        script.write_text(
            "import sys\n"
            "from pathlib import Path\n"
            "from helper import VALUE\n"
            "assert len(sys.argv) == 1\n"
            "Path(__file__).with_name("
            "'executed').write_text('yes')\n"
            "print(VALUE)\n",
            encoding="utf-8",
        )

        process = self.start_gate(
            str(script)
        )

        self.await_ready(process)

        self.assertFalse(
            marker.exists(),
            "Selected script executed before release",
        )

        self.assertIsNone(
            process.poll()
        )

        print(
            "PASS researcher source remains unexecuted before release"
        )

        process.send_signal(
            signal.SIGUSR1
        )

        stdout, stderr = process.communicate(
            timeout=10
        )

        self.assertEqual(
            process.returncode,
            0,
            stderr,
        )

        self.assertEqual(
            stdout.strip(),
            "42",
        )

        self.assertEqual(
            marker.read_text(
                encoding="utf-8"
            ),
            "yes",
        )

        print(
            "PASS nested Unicode script executed after release"
        )

        print(
            "PASS ordinary sibling module import"
        )

    def test_cancellation_before_release_never_executes_source(self):
        script, marker = (
            self.create_marker_script()
        )

        process = self.start_gate(
            str(script)
        )

        self.await_ready(process)

        self.assertFalse(
            marker.exists()
        )

        process.send_signal(
            signal.SIGTERM
        )

        stdout, _stderr = process.communicate(
            timeout=5
        )

        self.assertEqual(
            process.returncode,
            143,
        )

        self.assertEqual(
            stdout,
            "",
        )

        self.assertFalse(
            marker.exists(),
            "Cancelled script unexpectedly executed",
        )

        print(
            "PASS gate cancellation prevents source execution"
        )

    def test_gate_timeout_never_executes_source(self):
        script, marker = (
            self.create_marker_script()
        )

        process = self.start_gate(
            str(script)
        )

        self.await_ready(process)

        # Deliberately withhold authorization.
        #
        # The trusted launcher must terminate on its
        # own gate deadline without executing source.
        stdout, _stderr = process.communicate(
            timeout=35
        )

        self.assertEqual(
            process.returncode,
            124,
        )

        self.assertEqual(
            stdout,
            "",
        )

        self.assertFalse(
            marker.exists(),
            "Timed-out script unexpectedly executed",
        )

        print(
            "PASS gate timeout prevents source execution"
        )


if __name__ == "__main__":
    suite = (
        unittest.defaultTestLoader
        .loadTestsFromTestCase(
            ScriptGateAcceptance
        )
    )

    result = unittest.TextTestRunner(
        verbosity=2
    ).run(suite)

    if not result.wasSuccessful():
        sys.exit(1)

    print(
        "M05_GENERAL_SCRIPT_GATE_ACCEPTANCE_OK"
    )
