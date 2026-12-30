# I6/I7 restricted recovery and dependency lifecycle

This additive checkpoint builds on P9B.8 and I5. It introduces `i67_native.py`, `i6_delivery_bridge.py`, `Start-I6DeliveryWorker.ps1`, `i7_cache_cycle.py` and negative tooling tests. It uses existing P9B.6 recovery authority and Phase D cache administration; production service, schemas, migrations and ports are unchanged.

Required order: existing I5 fault recovery -> clean host -> restore normal worker -> separate output and terminal acknowledgment-loss tests -> clean host/restore -> intentional local worker crash and authorized restart -> clean host -> offline cache eviction/reconstruction -> live numerical warm reuse. On-demand cold readiness must additionally be tested on an explicitly approved writable canonical cache deployment. Unresolved evidence blocks progression; never force release or delete a journal. See the delivered `README_I6_I7.md` for exact commands and known limitations.

Markers: `M05_I6_EXISTING_RECOVERY_OK`, `M05_I6_DELIVERY_REPLAY_OK`, `M05_I6_WORKER_CRASH_RECOVERY_OK`, `M05_I7_EVICTION_VERIFIED`, `M05_I7_OFFLINE_CACHE_CYCLE_OK`, `M05_I7_LIVE_WARM_OK`, conditional `M05_I7_ON_DEMAND_COLD_WARM_OK`. Each marker is bounded to its own gate. The full 72-case system acceptance is not implied.
