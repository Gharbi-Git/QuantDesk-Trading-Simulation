"""Pure Linux tests of sandbox-side exports. No Docker or database required."""
import base64
from contextlib import redirect_stdout
import io
import json
import os
from pathlib import Path
import runpy
import tempfile
import unittest

RUNTIME = Path(__file__).resolve().parents[1] / "src" / "runtime"
GATE = RUNTIME / "script_gate.py"
PUBLISH = runpy.run_path(str(GATE))["publish_generated_files"]
PREFIX = "@@QUANTDESK_FILE_V1@@ "


def collect(root):
    buffer = io.StringIO()
    with redirect_stdout(buffer):
        PUBLISH(str(root))
    return [json.loads(line[len(PREFIX):]) for line in buffer.getvalue().splitlines()
            if line.startswith(PREFIX)]


@unittest.skipUnless(os.name == "posix", "Linux descriptor-relative collector")
class GeneratedFileExportTests(unittest.TestCase):
    def test_exports_nested_exact_bytes(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root)
            (path / "reports").mkdir()
            data = b"day,value\r\n1,100\r\n"
            (path / "reports" / "result.csv").write_bytes(data)
            frames = collect(path)
            self.assertEqual(len(frames), 1)
            self.assertEqual(frames[0]["path"], "reports/result.csv")
            self.assertEqual(base64.b64decode(frames[0]["base64"], validate=True), data)

    def test_rejects_special_files_and_links(self):
        with tempfile.TemporaryDirectory() as root, tempfile.TemporaryDirectory() as outside:
            path = Path(root)
            secret = Path(outside) / "secret.csv"
            secret.write_text("secret")
            (path / "link.csv").symlink_to(secret)
            (path / "linked-directory").symlink_to(outside, target_is_directory=True)
            os.mkfifo(path / "pipe.csv")
            (path / "valid.csv").write_text("day,value\n1,2\n")
            os.link(path / "valid.csv", path / "hardlink.csv")
            (path / "other.csv").write_text("x\n1\n")
            self.assertEqual([x["path"] for x in collect(path)], ["other.csv"])

    def test_bounded_total_and_file_size(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root)
            (path / "oversized.csv").write_bytes(b"a" * 131073)
            for i in range(4):
                (path / f"{i}.csv").write_bytes(b"a" * 131072)
            frames = collect(path)
            self.assertEqual(len(frames), 2)
            self.assertEqual(sum(len(base64.b64decode(x["base64"])) for x in frames), 262144)

    def test_count_and_path_limits(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root)
            for i in range(10):
                (path / f"{i}.csv").write_text("x\n1\n")
            (path / "NUL.csv").write_text("invalid")
            (path / "not allowed.csv").write_text("invalid")
            frames = collect(path)
            self.assertEqual(len(frames), 8)
            self.assertTrue(all(x["path"][0].isdigit() for x in frames))

    def test_no_output_directory(self):
        with tempfile.TemporaryDirectory() as root:
            self.assertEqual(collect(Path(root) / "missing"), [])

    def test_embedded_launcher_fits_existing_command_ceiling(self):
        # Exact combined dependency gate source plus conservative bound for flags,
        # maximum workspace entry path, both SHA256 identity arguments and NULs.
        sources = [RUNTIME / name for name in ("dependency_integrity.py", "dependency_gate.py", "script_gate.py")]
        size = sum(len(p.read_text(encoding="utf-8").replace("\r\n", "\n").encode("utf-8")) for p in sources)
        self.assertLess(size + 2 + 1024, 16 * 1024)


if __name__ == "__main__":
    unittest.main()
