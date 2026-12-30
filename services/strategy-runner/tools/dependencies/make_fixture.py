"""Generate deterministic synthetic wheels for offline Phase D acceptance.
These are not NumPy, Pandas, SciPy, or production-approved third-party wheels.
"""
import argparse
import base64
import csv
import hashlib
import io
import json
from pathlib import Path
import zipfile


def wheel(root, distribution, version, files, requirements=()):
    normalized = distribution.replace('-', '_')
    dist = f'{normalized}-{version}.dist-info'
    content = dict(files)
    content[f'{dist}/METADATA'] = ('Metadata-Version: 2.1\n'
                                  f'Name: {distribution}\nVersion: {version}\n'
                                  'Requires-Python: >=3.10\n' + ''.join(f'Requires-Dist: {req}\n' for req in requirements) + '\n').encode()
    content[f'{dist}/WHEEL'] = b'Wheel-Version: 1.0\nGenerator: QuantDesk acceptance fixture\nRoot-Is-Purelib: true\nTag: py3-none-any\n'
    record = io.StringIO(newline='')
    writer = csv.writer(record, lineterminator='\n')
    for path, data in sorted(content.items()):
        writer.writerow((path, 'sha256=' + base64.urlsafe_b64encode(hashlib.sha256(data).digest()).decode().rstrip('='), len(data)))
    writer.writerow((f'{dist}/RECORD', '', ''))
    content[f'{dist}/RECORD'] = record.getvalue().encode()
    path = root / f'{normalized}-{version}-py3-none-any.whl'
    with zipfile.ZipFile(path, 'w', compression=zipfile.ZIP_STORED) as archive:
        for filename, data in sorted(content.items()):
            info = zipfile.ZipInfo(filename, date_time=(2020, 1, 1, 0, 0, 0))
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            archive.writestr(info, data)
    return {'filename': path.name, 'sha256': 'sha256:' + hashlib.sha256(path.read_bytes()).hexdigest(), 'status': 'approved'}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    root = args.directory
    root.mkdir(parents=True, exist_ok=False)
    wheels = root / 'wheels'
    wheels.mkdir()
    catalog = [wheel(wheels, 'qd-demo-math', version, {'qd_demo_math/__init__.py': b'def mean(values):\n    return sum(values) / len(values)\n'}) for version in ('1.0.0', '1.1.0')]
    catalog.append(wheel(wheels, 'qd-demo-data', '1.0.0', {
        'qd_demo_data/__init__.py': b'from importlib.resources import files\nfrom qd_demo_math import mean\ndef result():\n    return mean([int(x) for x in files(__package__).joinpath("data.txt").read_text().split()])\n',
        'qd_demo_data/data.txt': b'1 2 3 4\n'}, ('qd-demo-math>=1,<2',)))
    (root / 'catalog.json').write_text(json.dumps({'schema': 1, 'wheels': catalog}, indent=2), encoding='utf-8')
    (root / 'request.json').write_text(json.dumps({'requirements': ['qd-demo-data==1.0.0'], 'smokeImports': ['qd_demo_data', 'qd_demo_math']}), encoding='utf-8')
    (root / 'alternate.json').write_text(json.dumps({'requirements': ['qd-demo-data==1.0.0', 'qd-demo-math==1.0.0'], 'smokeImports': ['qd_demo_data', 'qd_demo_math']}), encoding='utf-8')
    (root / 'reordered.json').write_text(json.dumps({'requirements': ['qd-demo-math==1.0.0', 'qd-demo-data==1.0.0'], 'smokeImports': ['qd_demo_data', 'qd_demo_math']}), encoding='utf-8')
    (root / 'denied.json').write_text(json.dumps({'requirements': ['not-in-approved-wheelhouse==1.0.0']}), encoding='utf-8')
    print(root.resolve())


if __name__ == '__main__':
    main()
