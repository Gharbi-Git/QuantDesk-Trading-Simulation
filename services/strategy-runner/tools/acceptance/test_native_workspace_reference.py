"""No Docker required for these isolated reference tests. Never runs user scripts."""
import io
import os
from pathlib import Path
import tempfile
import unittest
import uuid
import zipfile
from concurrent.futures import ThreadPoolExecutor

from native_workspace_reference import (
    Snapshot, Node, WorkspaceError, RevisionConflict, ReferenceStore,
    make_snapshot, to_archive, from_archive, materialize, scan, validate_path,
    MAX_FILE, MAX_NODES,
)


class NativeReferenceTests(unittest.TestCase):
    def setUp(self):
        self.base = make_snapshot({"models": None, "models/main.py": b"print(1)\n",
                                   "models/empty": None, "data": None})
        self.execution = uuid.uuid4()

    def test_roundtrip(self):
        archive = to_archive(self.base)
        actual = from_archive(archive)
        self.assertEqual(self.base.entries, actual.entries)
        self.assertEqual(to_archive(actual), archive)

    def test_binary_and_empty_roundtrip(self):
        snapshot = make_snapshot({"data": None, "data/raw.bin": bytes(range(256)), "empty.csv": b""})
        restored = from_archive(to_archive(snapshot))
        self.assertEqual(snapshot.entries, restored.entries)

    @unittest.skipUnless(os.name == "posix", "POSIX descriptor scan")
    def test_real_csv_parquet_png_relative_paths_and_reuse(self):
        import pandas as pd
        import pyarrow.parquet as pq
        import matplotlib
        matplotlib.use("Agg")
        import matplotlib.pyplot as plt

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "workspace"
            materialize(self.base, root)
            # Mimic a script with working directory models/ without running arbitrary source.
            cwd = root / "models"
            (cwd / "data").mkdir()
            (cwd / "charts").mkdir()
            df = pd.DataFrame({"day": [1, 2, 3], "price": [100.0, 102.5, 101.75]})
            df.to_csv(cwd / "data/prices.csv", index=False)
            df.to_parquet(cwd / "data/prices.parquet", engine="pyarrow", index=False)
            fig, ax = plt.subplots(figsize=(3, 2))
            ax.plot(df["day"], df["price"])
            fig.savefig(cwd / "charts/prices.png")
            plt.close(fig)
            native = scan(root, self.base, execution_id=self.execution)
            store = ReferenceStore(self.base)
            old = store.current
            new = store.commit(old.id, self.execution, native, verified=True, state="SUCCEEDED")
            self.assertNotEqual(old.id, new.id)
            self.assertEqual(from_archive(old.archive).entries, self.base.entries)
            restored = from_archive(new.archive)
            self.assertEqual(restored.entries["models/main.py"].id, self.base.entries["models/main.py"].id)
            second = Path(tmp) / "next-run"
            materialize(restored, second)
            pd.testing.assert_frame_equal(pd.read_csv(second / "models/data/prices.csv"), df)
            pd.testing.assert_frame_equal(pq.read_table(second / "models/data/prices.parquet").to_pandas(), df)
            png = second / "models/charts/prices.png"
            self.assertEqual(png.read_bytes()[:8], b"\x89PNG\r\n\x1a\n")
            for name in ("data/prices.csv", "data/prices.parquet", "charts/prices.png"):
                self.assertEqual((second / "models" / name).read_bytes(), (cwd / name).read_bytes())
            with zipfile.ZipFile(io.BytesIO(new.archive)) as archive:
                self.assertIn("source/models/data/prices.parquet", archive.namelist())
                self.assertNotIn("source/prices.parquet.qdb64", archive.namelist())
                self.assertEqual(archive.read("source/models/data/prices.parquet"), (cwd / "data/prices.parquet").read_bytes())

    def test_modified_path_keeps_identity(self):
        snapshot = make_snapshot({"models": None, "models/main.py": b"print(2)"}, self.base)
        self.assertEqual(snapshot.entries["models/main.py"].id, self.base.entries["models/main.py"].id)

    def test_replaced_type_has_new_identity(self):
        snapshot = make_snapshot({"data": b"hello"}, self.base)
        self.assertNotEqual(snapshot.entries["data"].id, self.base.entries["data"].id)

    def test_delete_and_rename_not_inferred(self):
        snapshot = make_snapshot({"models": None, "models/new.py": b"print(1)\n"}, self.base)
        self.assertNotIn("models/main.py", snapshot.entries)
        self.assertNotEqual(snapshot.entries["models/new.py"].id, self.base.entries["models/main.py"].id)

    def test_strict_paths(self):
        for path in ("../escape", "/abs", "a//b", "C:/abc", "foo\\bar", "data/CON.txt",
                     "file.", " space", "x\x00y", "a/e\u0301.py", "x/" * 16 + "y"):
            with self.subTest(path=path), self.assertRaises(WorkspaceError):
                validate_path(path)

    def test_casefold_collision(self):
        with self.assertRaises(WorkspaceError):
            make_snapshot({"Straße.csv": b"x", "STRASSE.csv": b"y"})

    def test_missing_parent_rejected(self):
        with self.assertRaises(WorkspaceError):
            make_snapshot({"data/file.csv": b"x"})

    def test_file_as_parent_rejected(self):
        with self.assertRaises(WorkspaceError):
            make_snapshot({"data": b"x", "data/file.csv": b"y"})

    def test_duplicate_id_rejected(self):
        with self.assertRaises(WorkspaceError):
            Snapshot({"x": Node("same", b"x"), "y": Node("same", b"y")})

    def test_file_limit(self):
        with self.assertRaises(WorkspaceError):
            make_snapshot({"a": b"x" * (MAX_FILE + 1)})

    def test_node_limit(self):
        with self.assertRaises(WorkspaceError):
            make_snapshot({f"f{i}": b"" for i in range(MAX_NODES + 1)})

    def test_archive_limit(self):
        snapshot = make_snapshot({f"f{i}": b"x" * MAX_FILE for i in range(5)})
        with self.assertRaises(WorkspaceError):
            to_archive(snapshot)

    def test_archive_extra_entry(self):
        stream = io.BytesIO(to_archive(self.base))
        with zipfile.ZipFile(stream, "a") as archive:
            archive.writestr("source/unlisted.txt", b"unexpected")
        with self.assertRaises(WorkspaceError):
            from_archive(stream.getvalue())

    def test_idempotency_and_noop(self):
        store = ReferenceStore(self.base)
        old = store.current
        result = store.commit(old.id, self.execution, self.base, verified=True, state="SUCCEEDED")
        self.assertEqual(result, old)
        self.assertEqual(store.commit(old.id, self.execution, self.base, verified=True, state="SUCCEEDED"), result)

    def test_replay_with_different_bytes_rejected(self):
        store = ReferenceStore(self.base)
        old = store.current
        store.commit(old.id, self.execution, self.base, verified=True, state="SUCCEEDED")
        with self.assertRaises(WorkspaceError):
            store.commit(old.id, self.execution, make_snapshot({"a": b"x"}), verified=True, state="SUCCEEDED")

    def test_no_publish_on_failed_cancelled_or_unverified(self):
        for verified, state in [(True, "FAILED"), (True, "CANCELLED"), (True, "TIMED_OUT"), (False, "SUCCEEDED")]:
            store = ReferenceStore(self.base)
            old = store.current
            with self.assertRaises(WorkspaceError):
                store.commit(old.id, self.execution, make_snapshot({"a": b"x"}), verified=verified, state=state)
            self.assertEqual(store.current, old)

    def test_stale_revision_never_overwrites(self):
        store = ReferenceStore(self.base)
        old = store.current
        successor = store.commit(old.id, uuid.uuid4(), make_snapshot({"editor.py": b"edited"}),
                                 verified=True, state="SUCCEEDED")
        with self.assertRaises(RevisionConflict):
            store.commit(old.id, self.execution, make_snapshot({"old.py": b"output"}),
                         verified=True, state="SUCCEEDED")
        self.assertEqual(store.current, successor)

    def test_concurrent_publication_only_one_wins(self):
        store = ReferenceStore(self.base)
        old = store.current
        def publish(i):
            try:
                store.commit(old.id, uuid.uuid4(), make_snapshot({f"file{i}": b"x"}),
                             verified=True, state="SUCCEEDED")
                return True
            except RevisionConflict:
                return False
        with ThreadPoolExecutor(max_workers=2) as pool:
            self.assertCountEqual(pool.map(publish, [1, 2]), [True, False])

    @unittest.skipUnless(os.name == "posix", "POSIX descriptor scan")
    def test_link_and_fifo_rejected(self):
        for kind in ("symlink", "hardlink", "fifo"):
            with self.subTest(kind=kind), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp) / "workspace"
                root.mkdir()
                outside = Path(tmp) / "outside"
                outside.write_bytes(b"not workspace")
                if kind == "symlink":
                    (root / "bad").symlink_to(outside)
                elif kind == "hardlink":
                    os.link(outside, root / "bad")
                else:
                    os.mkfifo(root / "bad")
                with self.assertRaises(WorkspaceError):
                    scan(root, self.base, execution_id=self.execution)

    def test_archive_rejects_trailing_bytes(self):
        with self.assertRaises(WorkspaceError):
            from_archive(to_archive(self.base) + b"extra")


if __name__ == "__main__":
    unittest.main(verbosity=2)
