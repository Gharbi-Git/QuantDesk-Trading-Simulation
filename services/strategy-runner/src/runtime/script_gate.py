
"""QuantDesk M05 trusted general Python execution gate.

The launcher receives exactly one validated absolute
workspace entry point as a separate process argument.

Researcher source is not imported, opened or executed
before the trusted worker authorizes execution.

This launcher is not an independent sandbox or an
authorization mechanism. The worker must establish
all mandatory isolation and native binding evidence.
"""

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


def main():
    # Python invoked with -c exposes "-c" as argv[0].
    #
    # Exactly one additional argument is authorized:
    # the absolute validated workspace entry point.
    #
    # No researcher parameters are supported here.
    if len(sys.argv) != 2 or sys.argv[0] != "-c":
        os._exit(EXIT_GATE_FAILURE)

    entry_point = sys.argv[1]

    if not valid_entry_point(entry_point):
        os._exit(EXIT_GATE_FAILURE)

    deadline = time.monotonic() + GATE_TIMEOUT_SECONDS

    # Install cancellation before establishing
    # release-handler readiness.
    signal.signal(signal.SIGTERM, cancel_gate)

    signal.signal(signal.SIGUSR1, release_gate)

    while not released:
        remaining = deadline - time.monotonic()

        if remaining <= 0:
            os._exit(EXIT_GATE_TIMEOUT)

        time.sleep(
            min(POLL_INTERVAL_SECONDS, remaining)
        )

    # Authorization arriving after the gate deadline
    # must never launch researcher source.
    if time.monotonic() >= deadline:
        os._exit(EXIT_GATE_TIMEOUT)

    # Replace the trusted gate process.
    #
    # No shell, subprocess command string, dynamic
    # source interpolation or eval operation is used.
    #
    # The absolute script path prevents a filename
    # beginning with "-" becoming an interpreter flag.
    try:
        os.execv(
            PYTHON_EXECUTABLE,
            [
                PYTHON_EXECUTABLE,
                "-B",
                "-u",
                entry_point,
            ],
        )
    except OSError:
        os._exit(EXIT_GATE_FAILURE)


if __name__ == "__main__":
    main()
