# Embedded by the trusted administrator, not taken from researcher source.
import os
import subprocess
import sys

code = ('import importlib,sys; sys.path.insert(0,"/environment/site-packages"); '
        '[importlib.import_module(name) for name in sys.argv[1:]]')
env = dict(os.environ, OPENBLAS_NUM_THREADS='1', OMP_NUM_THREADS='1',
           MKL_NUM_THREADS='1', NUMEXPR_NUM_THREADS='1')
with open('/scratch/imports.log', 'wb') as output:
    result = subprocess.run([sys.executable, '-I', '-S', '-B', '-c', code, *sys.argv[1:]],
                            stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT,
                            timeout=30, env=env, check=False)
if result.returncode:
    raise SystemExit(1)
print('M05_D_SMOKE_IMPORTS_OK')
