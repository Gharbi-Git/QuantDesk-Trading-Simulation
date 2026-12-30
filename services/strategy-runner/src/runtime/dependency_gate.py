# Embedded after dependency_integrity.py and before script_gate.py.
# The initial -I -S interpreter verifies the immutable environment before
# either stage can release researcher source.
def verified_dependency_environment(lock, manifest):
    for value in (lock, manifest):
        if (not value.startswith("sha256:") or len(value) != 71
                or any(c not in "0123456789abcdef" for c in value[7:])):
            raise ValueError("invalid dependency identity")
    verify_tree("/environment", lock, manifest)
    env = dict(os.environ)
    env.update(PYTHONPATH="/environment/site-packages", OPENBLAS_NUM_THREADS="1",
               OMP_NUM_THREADS="1", MKL_NUM_THREADS="1", NUMEXPR_NUM_THREADS="1")
    return env
