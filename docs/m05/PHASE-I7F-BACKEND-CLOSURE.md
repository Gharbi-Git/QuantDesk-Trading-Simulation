# M05 I7F — restricted backend closure gates

Baseline: P9B.8 split authority, I5 live authority/containment, I6 known-launch recovery/delivery/crash, I7 offline reconstruction and post-reboot warm numerical acceptance. All tools in `services/strategy-runner/tools/acceptance` are exclusive, disposable local pilot tooling. No new production endpoint, schema, binary, approval or dispatch capability.

| Gate | Delivered behavior | Remaining boundary |
|---|---|---|
| I7F.1 | Start-I7FPilot.ps1: original services, API configuration, scoped cgroup bootstrap, existing worker/journal | Windows boot automation/production host unit not installed |
| I7F.2 | i7f_deploy.py + existing i67_native cold: verified daemon-visible paths, on-demand config and offline exact eviction | Live execution required |
| I7F.3 | i7f_maintenance.py + interrupt mode: unpublished-volume interruption, existing recoverUnpublished recovery | Abrupt running helper death and stale admin lock recovery not implemented |
| I7F.4 | API listener replacement while committed RUNNING, verified ordinary/recovered settlement | Live execution required |
| I7F.5 | Negative worker authorization probe | Independent scoped recovery credential rotation not implemented |
| I7F.6 | Two concurrent submissions, serial single-slot attempts, durable overlap check | True concurrent execution/multi-worker scheduling not implemented |
| I7F.7 | Warm numerical acceptance timings and throughput | Not production benchmark |
| I7F.8 | Offline tests, report inventory, final host audit and prior regression runbooks | Full system/production acceptance not established |

Keep private endpoint local and explicitly opt-in; no token/cookie in committed reports. Never manually release quarantined attempts or delete journals/unknown resources. All live gates fail closed. See the delivered I7F README for commands. The next production work must not assume report inventory equals full system acceptance.
