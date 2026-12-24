
"""QuantDesk M05 trusted general Python execution gate.

The launcher receives exactly one validated absolute
workspace entry point as a separate process argument.

Researcher source is not imported, opened or executed
before the trusted worker authorizes execution.

This launcher is not an independent sandbox or an
authorization mechanism. The worker must establish
all mandatory isolation and native binding evidence.
"""

import base64
import json
import re
import stat
import os
import signal
import sys
import time


PYTHON_EXECUTABLE = "/usr/local/bin/python3"

WORKSPACE_PREFIX = "/workspace/"

MAX_RELATIVE_PATH_BYTES = 512

MAX_SEGMENT_BYTES = 128

MAX_PATH_DEPTH = 16

GATE_TIMEOUT_SECONDS = 30.0

POLL_INTERVAL_SECONDS = 0.01

EXIT_GATE_TIMEOUT = 124

EXIT_GATE_FAILURE = 125

EXIT_GATE_CANCELLED = 143

FORBIDDEN_CHARACTERS = '<>:"\\|?*'

BOOTSTRAP_MARKER = "--qd-script-bootstrap-v1"

released = False


def release_gate(_signum, _frame):
    global released
    released = True


def cancel_gate(_signum, _frame):
    os._exit(EXIT_GATE_CANCELLED)


def valid_entry_point(path):
    """Defense-in-depth validation of the launcher argument.

    The authoritative workspace validation remains in Rust.

    This function does not resolve filesystem paths or
    establish archive membership, file ownership, Unicode
    normalization or source authorization.
    """

    if not isinstance(path, str):
        return False

    if not path.startswith(WORKSPACE_PREFIX):
        return False

    relative = path[len(WORKSPACE_PREFIX):]

    if not relative:
        return False

    try:
        if len(relative.encode("utf-8")) > MAX_RELATIVE_PATH_BYTES:
            return False

        segments = relative.split("/")

        if len(segments) > MAX_PATH_DEPTH:
            return False

        for segment in segments:
            if segment in ("", ".", ".."):
                return False

            if segment.endswith((".", " ")):
                return False

            if len(segment.encode("utf-8")) > MAX_SEGMENT_BYTES:
                return False

            if any(
                character in FORBIDDEN_CHARACTERS
                or ord(character) < 32
                or ord(character) == 127
                for character in segment
            ):
                return False

    except UnicodeError:
        return False

    return segments[-1][-3:].lower() == ".py"


def wait_for_release(deadline, release_signal):
    signal.signal(signal.SIGTERM, cancel_gate)
    signal.signal(release_signal, release_gate)
    while not released:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            os._exit(EXIT_GATE_TIMEOUT)
        time.sleep(min(POLL_INTERVAL_SECONDS, remaining))
    if time.monotonic() >= deadline:
        os._exit(EXIT_GATE_TIMEOUT)


def publish_generated_files(root="/outputs"):
    """Best-effort unprivileged stdout export, not native cleanup evidence."""
    total = count = visited = omitted = 0
    reserved = re.compile(r"(?i)^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)")
    def scan(fd, prefix, depth):
        nonlocal total, count, visited, omitted
        with os.scandir(fd) as entries:
            for entry in entries:
                visited += 1
                if visited > 256 or count >= 8:
                    omitted += 1
                    return
                name = entry.name
                if (not re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}", name)
                        or name.endswith(".") or reserved.match(name)):
                    omitted += 1
                    continue
                path = prefix + name
                try:
                    if entry.is_dir(follow_symlinks=False):
                        if depth >= 2:
                            omitted += 1
                            continue
                        child = os.open(name, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
                        try:
                            scan(child, path + "/", depth + 1)
                        finally:
                            os.close(child)
                        continue
                    if os.path.splitext(name)[1].lower() not in (".csv", ".parquet", ".pqt", ".png"):
                        continue
                    limit = min(131072, 262144 - total)
                    if not entry.is_file(follow_symlinks=False) or limit <= 0:
                        omitted += 1
                        continue
                    with os.fdopen(os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=fd), "rb") as stream:
                        before = os.fstat(stream.fileno())
                        if not stat.S_ISREG(before.st_mode) or before.st_nlink != 1 or not 0 < before.st_size <= limit:
                            omitted += 1
                            continue
                        data = stream.read(limit + 1)
                        after = os.fstat(stream.fileno())
                        if (len(data) != before.st_size or after.st_size != before.st_size
                                or after.st_mtime_ns != before.st_mtime_ns or after.st_ctime_ns != before.st_ctime_ns):
                            omitted += 1
                            continue
                    frame = {"path": path, "base64": base64.b64encode(data).decode("ascii")}
                    print("\n@@QUANTDESK_FILE_V1@@ " + json.dumps(frame), flush=True)
                    total += len(data)
                    count += 1
                except (OSError, ValueError):
                    omitted += 1
    try:
        fd = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            scan(fd, "", 0)
        finally:
            os.close(fd)
        if omitted:
            print("QuantDesk file export: some items omitted (path or size limit).", flush=True)
    except (OSError, ValueError):
        pass


def bootstrap(entry_point):
    if not sys.flags.safe_path or sys.flags.isolated or sys.flags.no_site:
        os._exit(EXIT_GATE_FAILURE)
    wait_for_release(time.monotonic() + GATE_TIMEOUT_SECONDS, signal.SIGUSR2)

    import importlib.machinery
    import types

    sys.argv[:] = [entry_point]
    sys.orig_argv[:] = [PYTHON_EXECUTABLE, "-B", "-u", entry_point]
    # Resolve sibling modules first, then project-root packages.
    sys.path.insert(0, os.path.dirname(entry_point))
    project_root = WORKSPACE_PREFIX.rstrip("/")
    if project_root not in sys.path:
        sys.path.insert(1, project_root)
    cwd = os.getcwd()
    if (cwd == project_root or cwd.startswith(WORKSPACE_PREFIX)) and cwd not in sys.path:
        sys.path.insert(2, cwd)
    module = types.ModuleType("__main__")
    module.__file__ = entry_point
    module.__package__ = None
    module.__spec__ = None
    module.__cached__ = None
    module.__loader__ = importlib.machinery.SourceFileLoader("__main__", entry_point)
    sys.modules["__main__"] = module

    signal.signal(signal.SIGUSR2, signal.SIG_DFL)
    signal.signal(signal.SIGTERM, signal.SIG_DFL)
    with open(entry_point, "rb") as source:
        code = compile(source.read(), entry_point, "exec", dont_inherit=True)
    def export_on_success():
        try:
            if not os.access(WORKSPACE_PREFIX.rstrip("/"), os.W_OK):
                publish_generated_files()
        except Exception:
            # User code may have modified interpreter modules or stdout. Export
            # is only a convenience, not part of authoritative process status.
            pass
    try:
        exec(code, module.__dict__)
    except SystemExit as exc:
        if exc.code is None or exc.code == 0:
            export_on_success()
        raise
    else:
        export_on_success()


def main():
    if not sys.argv or sys.argv[0] != "-c":
        os._exit(EXIT_GATE_FAILURE)

    if len(sys.argv) == 3 and sys.argv[1] == BOOTSTRAP_MARKER:
        if not valid_entry_point(sys.argv[2]):
            os._exit(EXIT_GATE_FAILURE)
        bootstrap(sys.argv[2])
        return

    if not sys.flags.isolated or not sys.flags.no_site:
        os._exit(EXIT_GATE_FAILURE)
    if len(sys.argv) not in (2, 4):
        os._exit(EXIT_GATE_FAILURE)
    entry_point = sys.argv[1]
    if not valid_entry_point(entry_point):
        os._exit(EXIT_GATE_FAILURE)

    deadline = time.monotonic() + GATE_TIMEOUT_SECONDS
    env = dict(os.environ)
    signal.signal(signal.SIGTERM, cancel_gate)
    if len(sys.argv) == 4:
        try:
            env = verified_dependency_environment(sys.argv[2], sys.argv[3])
        except (NameError, OSError, ValueError, TypeError, UnicodeError, RecursionError):
            os._exit(EXIT_GATE_FAILURE)
    if time.monotonic() >= deadline:
        os._exit(EXIT_GATE_TIMEOUT)

    wait_for_release(deadline, signal.SIGUSR1)

    original = sys.orig_argv
    if len(original) < 9 or original[7] != "-c":
        os._exit(EXIT_GATE_FAILURE)
    try:
        os.execve(
            PYTHON_EXECUTABLE,
            [PYTHON_EXECUTABLE, "-B", "-u", "-P", "-c", original[8],
             BOOTSTRAP_MARKER, entry_point],
            env,
        )
    except OSError:
        os._exit(EXIT_GATE_FAILURE)


if __name__ == "__main__":
    main()
