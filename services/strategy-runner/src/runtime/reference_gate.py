
"""QuantDesk M05 trusted reference execution gate.

The launcher must be invoked using the approved interpreter
with isolated mode and site initialization disabled.

Researcher source must not execute before the worker
independently verifies runtime placement and releases the gate.
"""

import os
import signal
import sys
import time


PYTHON_EXECUTABLE = '/usr/local/bin/python3'
ENTRY_POINT = '/workspace/main.py'

GATE_TIMEOUT_SECONDS = 30.0
POLL_INTERVAL_SECONDS = 0.01

EXIT_GATE_TIMEOUT = 124
EXIT_GATE_FAILURE = 125
EXIT_GATE_CANCELLED = 143

released = False


def release_gate(_signum, _frame):
    global released
    released = True


def cancel_gate(_signum, _frame):
    os._exit(EXIT_GATE_CANCELLED)


def main():
    if sys.argv != ['-c']:
        os._exit(EXIT_GATE_FAILURE)

    deadline = time.monotonic() + GATE_TIMEOUT_SECONDS

    # Install cancellation before publishing release
    # readiness through the SIGUSR1 handler.
    signal.signal(signal.SIGTERM, cancel_gate)
    signal.signal(signal.SIGUSR1, release_gate)

    while not released:
        remaining = deadline - time.monotonic()

        if remaining <= 0:
            os._exit(EXIT_GATE_TIMEOUT)

        time.sleep(
            min(POLL_INTERVAL_SECONDS, remaining)
        )

    # A late release must never authorize execution.
    if time.monotonic() >= deadline:
        os._exit(EXIT_GATE_TIMEOUT)

    # Replace this process rather than spawning
    # another Python process.
    try:
        os.execv(
            PYTHON_EXECUTABLE,
            [
                PYTHON_EXECUTABLE,
                '-B',
                '-u',
                ENTRY_POINT,
            ],
        )
    except OSError:
        os._exit(EXIT_GATE_FAILURE)


if __name__ == '__main__':
    main()
