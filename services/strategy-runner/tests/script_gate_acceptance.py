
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

LAUNCHER_PATH = Path("/gate-runtime/script_gate.py")
if not LAUNCHER_PATH.is_file():
    LAUNCHER_PATH = Path(__file__).resolve().parents[1] / "src/runtime/script_gate.py"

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

    def start_gate(self, *entry_arguments, cwd=WORKSPACE):
        process = subprocess.Popen(
            [
                PYTHON_EXECUTABLE,
                *GATE_ARGUMENTS,
                launcher_source(),
                *entry_arguments,
            ],
            cwd=cwd,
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

    def await_ready(self, process, bootstrap=False):
        deadline = time.monotonic() + 5.0
        mask = ((1 << (signal.SIGUSR2 - 1)) | (1 << (signal.SIGTERM - 1))
                if bootstrap else REQUIRED_SIGNAL_MASK)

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
                & mask
            ) == mask

            unavailable = (
                fields["SigBlk"]
                | fields["SigIgn"]
                | fields["SigPnd"]
                | fields["ShdPnd"]
            ) & mask

            if handlers_installed and unavailable == 0:
                if bootstrap:
                    argv = Path(f"/proc/{process.pid}/cmdline").read_bytes().split(b"\0")
                    self.assertEqual(argv[:5], [PYTHON_EXECUTABLE.encode(), b"-B", b"-u", b"-P", b"-c"])
                    self.assertEqual(argv[5], launcher_source().encode("utf-8"))
                    self.assertEqual(argv[6], b"--qd-script-bootstrap-v1")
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

        process.send_signal(signal.SIGUSR1)
        self.await_ready(process, bootstrap=True)
        self.assertFalse(marker.exists(), "First release executed user source")
        process.send_signal(signal.SIGUSR2)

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

    def test_nested_script_can_import_project_root_package(self):
        # Unique trusted test fixture in the project root. The ordinary
        # script directory stays first in sys.path.
        with tempfile.NamedTemporaryFile(
            mode="w", prefix="qd_root_helper_", suffix=".py",
            dir=WORKSPACE, delete=False, encoding="utf-8",
        ) as module:
            module.write("VALUE = 73\n")
            module_path = Path(module.name)
        self.addCleanup(module_path.unlink, missing_ok=True)
        nested = self.root / "models"
        nested.mkdir()
        script = nested / "pipeline.py"
        script.write_text(f"from {module_path.stem} import VALUE\nprint(VALUE)\n", encoding="utf-8")
        process = self.start_gate(str(script))
        self.await_ready(process)
        process.send_signal(signal.SIGUSR1)
        self.await_ready(process, bootstrap=True)
        process.send_signal(signal.SIGUSR2)
        stdout, stderr = process.communicate(timeout=10)
        self.assertEqual(process.returncode, 0, stderr)
        self.assertEqual(stdout.strip(), "73")

    def test_native_working_directory_relative_write_and_import(self):
        cwd = self.root / "data"
        cwd.mkdir()
        scripts = self.root / "scripts"
        scripts.mkdir()
        (cwd / "local_helper.py").write_text("VALUE = 91\n", encoding="utf-8")
        script = scripts / "main.py"
        script.write_text(
            "from local_helper import VALUE\nfrom pathlib import Path\n"
            "Path('prices.csv').write_text(f'price\\n{VALUE}\\n')\nprint(VALUE)\n",
            encoding="utf-8",
        )
        process = self.start_gate(str(script), cwd=cwd)
        self.await_ready(process)
        process.send_signal(signal.SIGUSR1)
        self.await_ready(process, bootstrap=True)
        self.assertFalse((cwd / "prices.csv").exists())
        process.send_signal(signal.SIGUSR2)
        stdout, stderr = process.communicate(timeout=10)
        self.assertEqual(process.returncode, 0, stderr)
        self.assertEqual(stdout.strip(), "91")
        self.assertEqual((cwd / "prices.csv").read_text(), "price\n91\n")
        self.assertFalse((scripts / "prices.csv").exists())

    def test_fast_scripts_wait_for_second_release(self):
        for source, expected_code, expected_out in (
            ("", 0, ""),
            ("print(42)", 0, "42\n"),
            ("raise SystemExit(7)", 7, ""),
            ("raise RuntimeError('expected failure')", 1, ""),
        ):
            with self.subTest(source=source):
                script = self.root / "fast.py"
                script.write_text(source, encoding="utf-8")
                child = self.start_gate(str(script))
                self.await_ready(child)
                child.send_signal(signal.SIGUSR1)
                self.await_ready(child, bootstrap=True)
                # Prove readiness survives the old 50ms observation interval.
                time.sleep(0.2)
                self.assertIsNone(child.poll())
                child.send_signal(signal.SIGUSR2)
                stdout, stderr = child.communicate(timeout=5)
                self.assertEqual(child.returncode, expected_code, stderr)
                self.assertEqual(stdout, expected_out)

    def test_cancellation_between_stages_never_executes_source(self):
        script, marker = self.create_marker_script()
        child = self.start_gate(str(script))
        self.await_ready(child)
        child.send_signal(signal.SIGUSR1)
        self.await_ready(child, bootstrap=True)
        child.send_signal(signal.SIGTERM)
        stdout, stderr = child.communicate(timeout=5)
        self.assertEqual(child.returncode, 143, stderr)
        self.assertEqual(stdout, "")
        self.assertFalse(marker.exists())

    def test_unreleased_bootstrap_times_out(self):
        script, marker = self.create_marker_script()
        child = self.start_gate(str(script))
        self.await_ready(child)
        child.send_signal(signal.SIGUSR1)
        self.await_ready(child, bootstrap=True)
        stdout, stderr = child.communicate(timeout=35)
        self.assertEqual(child.returncode, 124, stderr)
        self.assertEqual(stdout, "")
        self.assertFalse(marker.exists())

    def test_spawn_process_pool_preserves_main_identity(self):
        script = self.root / "parallel.py"
        script.write_text(
            "import multiprocessing as mp\n"
            "from concurrent.futures import ProcessPoolExecutor\n"
            "def compute(x): return x * x\n"
            "if __name__ == '__main__':\n"
            "    with ProcessPoolExecutor(2, mp_context=mp.get_context('spawn')) as pool:\n"
            "        print(list(pool.map(compute, [2, 3])))\n",
            encoding="utf-8",
        )
        child = self.start_gate(str(script))
        self.await_ready(child)
        child.send_signal(signal.SIGUSR1)
        self.await_ready(child, bootstrap=True)
        child.send_signal(signal.SIGUSR2)
        stdout, stderr = child.communicate(timeout=10)
        self.assertEqual(child.returncode, 0, stderr)
        self.assertEqual(stdout, "[4, 9]\n")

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
