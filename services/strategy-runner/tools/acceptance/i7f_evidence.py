"""Collect local report markers, reject missing gates and explicitly retain production blockers.
This is a report inventory, not a cryptographic attestation of live behavior.
"""
import argparse
import json
from pathlib import Path
import sys

REQUIRED={
 'M05_I5_LIVE_AUTHORITY_OK','M05_I6_EXISTING_RECOVERY_OK','M05_I6_DELIVERY_REPLAY_OK','M05_I6_WORKER_CRASH_RECOVERY_OK',
 'M05_I7_LIVE_WARM_OK','M05_I7F_COLD_DEPLOYMENT_READY','M05_I7_ON_DEMAND_COLD_WARM_OK','M05_I7F_INTERRUPTION_ARMED',
 'M05_I7F_PREPARATION_INTERRUPTION_OK','M05_I7F_API_RESTART_OK','M05_I7F_SERIAL_CONTENTION_OK','M05_I7F_BENCHMARK_OK','M05_I7F_PRIVATE_AUTH_NEGATIVE_OK'
}
BLOCKERS=['Independent scoped recovery credentials and rotation','True simultaneous multi-worker/multi-researcher allocation and distributed preparation fencing','Abrupt in-helper interruption including stale administrator lock/helper reconciliation','Production deployment and full system acceptance (including frontend)']

def inventory(paths):
    found=set(); invalid=[]
    for path in paths:
        try:
            rows=[json.loads(line) for line in path.read_text(encoding='utf-8-sig').splitlines() if line.strip()]
            if not rows or not all(isinstance(row,dict) for row in rows):raise ValueError()
            marker=rows[-1].get('marker')
            if isinstance(marker,str) and marker in REQUIRED:found.add(marker)
        except (OSError,ValueError,UnicodeError):invalid.append(path.name)
    return {'markersPresent':sorted(found),'markersMissing':sorted(REQUIRED-found),'invalidReports':sorted(invalid),'productionBlockers':BLOCKERS}

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--report-dir',type=Path,required=True);cfg=p.parse_args()
    result=inventory(sorted(cfg.report_dir.glob('qd-i*.jsonl'))); print(json.dumps(result,indent=2))
    if result['markersMissing'] or result['invalidReports']:return 1
    print('M05_I7F_RESTRICTED_REPORT_INVENTORY_OK');return 0

if __name__=='__main__':sys.exit(main())
