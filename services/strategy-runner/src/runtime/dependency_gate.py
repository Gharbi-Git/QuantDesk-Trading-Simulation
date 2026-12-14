# Appended to the stdlib-only dependency_integrity.py in the immutable command.
import signal
import sys
import time

_released = False


def _release(_sig, _frame):
    global _released
    _released = True


def _cancel(_sig, _frame):
    os._exit(143)


def _valid_path(path):
    if not path.startswith('/workspace/') or not path.lower().endswith('.py'):
        return False
    relative = path[len('/workspace/'):]
    parts = relative.split('/')
    return (len(relative.encode('utf-8')) <= 512 and len(parts) <= 16
            and all(p not in ('', '.', '..') and not p.endswith(('.', ' '))
                    and len(p.encode('utf-8')) <= 128
                    and not any(c in '<>:"\\|?*' or ord(c) < 32 or ord(c) == 127 for c in p)
                    for p in parts))


def _dependency_main():
    if len(sys.argv) != 4 or sys.argv[0] != '-c' or not _valid_path(sys.argv[1]):
        os._exit(125)
    entry, lock, manifest = sys.argv[1:]
    for value in (lock, manifest):
        if not value.startswith('sha256:') or len(value) != 71 or any(c not in '0123456789abcdef' for c in value[7:]):
            os._exit(125)
    deadline = time.monotonic() + 30
    signal.signal(signal.SIGTERM, _cancel)
    # SIGUSR1 remains unhandled until the full read-only environment is verified.
    # The Rust gate readiness check requires both handlers and the exact argv.
    try:
        verify_tree('/environment', lock, manifest)
    except (OSError, ValueError, TypeError, UnicodeError, RecursionError):
        os._exit(125)
    if time.monotonic() >= deadline:
        os._exit(124)
    signal.signal(signal.SIGUSR1, _release)
    while not _released:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            os._exit(124)
        time.sleep(min(0.01, remaining))
    if time.monotonic() >= deadline:
        os._exit(124)
    # The initial interpreter used -I -S. Package code and startup hooks have
    # never executed. Only the released interpreter receives this search path.
    env = dict(os.environ)
    env.update(PYTHONPATH='/environment/site-packages', OPENBLAS_NUM_THREADS='1',
               OMP_NUM_THREADS='1', MKL_NUM_THREADS='1', NUMEXPR_NUM_THREADS='1')
    try:
        os.execve('/usr/local/bin/python3', ['/usr/local/bin/python3', '-B', '-u', entry], env)
    except OSError:
        os._exit(125)


if __name__ == '__main__':
    _dependency_main()
