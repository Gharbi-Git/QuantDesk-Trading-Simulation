"""Pure unit tests for the startup maintenance plan; no Docker mutations."""
import contextlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import cache_maintenance as maintenance


class PlanTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.image = 'sha256:' + '1' * 64
        self.lock = self.root / 'approved-lock.json'
        self.lock.write_bytes(maintenance.admin.canonical_json({'imageId': self.image}))
        self.digest = maintenance.admin.digest_bytes(self.lock.read_bytes())
        self.cfg = {'stateDir': str(self.root / 'state'), 'cacheSlots': 8, 'evict': [], 'prepare': [{
            'digest': self.digest, 'imageId': self.image, 'wheelhouse': str(self.root / 'wheels'),
            'catalog': str(self.root / 'catalog.json'), 'request': str(self.root / 'request.json'),
            'lock': str(self.lock), 'recoverUnpublished': False}]}

    def test_exact_lock_and_registered_environment(self):
        _, entries, evictions = maintenance.plan(self.cfg, {self.digest})
        self.assertEqual(entries[0][0], self.digest)
        self.assertFalse(entries[0][1])
        self.assertEqual(entries[0][2].image, self.image)
        self.assertEqual(evictions, [])
        with self.assertRaises(ValueError):
            maintenance.plan(self.cfg, set())
        self.lock.write_text(json.dumps({'imageId': self.image}), encoding='utf-8')
        with self.assertRaises(ValueError):
            maintenance.plan(self.cfg, {self.digest})

    def test_registered_eviction_rejected(self):
        self.cfg['evict'] = [self.digest]
        with self.assertRaises(ValueError):
            maintenance.plan(self.cfg, {self.digest})

    def test_dynamic_selection_and_reconstructible_eviction(self):
        other = self.root / 'other.json'
        other.write_bytes(maintenance.admin.canonical_json({'imageId': self.image, 'fixture': 2}))
        digest2 = maintenance.admin.digest_bytes(other.read_bytes())
        entry = dict(self.cfg['prepare'][0], digest=digest2, lock=str(other))
        self.cfg['prepare'].append(entry)
        self.cfg['cacheSlots'] = 1
        self.cfg['evict'] = [self.digest, digest2]
        registered={self.digest,digest2}
        _, entries, evictions=maintenance.plan(self.cfg,registered,self.digest)
        self.assertEqual([e[0] for e in entries],[self.digest])
        self.assertEqual(evictions,[digest2])
        _, entries, evictions=maintenance.plan(self.cfg,registered,digest2)
        self.assertEqual([e[0] for e in entries],[digest2])
        self.assertEqual(evictions,[self.digest])
        with self.assertRaises(ValueError): maintenance.plan(self.cfg,registered,'sha256:'+'a'*64)

    def test_dynamic_rejects_unreconstructible_registered_eviction(self):
        other='sha256:'+'a'*64
        self.cfg['evict']=[other]
        with self.assertRaises(ValueError): maintenance.plan(self.cfg,{self.digest,other},self.digest)

    def test_idle_verification_before_cache_mutation(self):
        state,entries,evictions=maintenance.plan(self.cfg,{self.digest},self.digest)
        class FakeDocker:
            def engine(self): return 'fixture-engine'
        with patch.object(maintenance.admin,'exclusive',return_value=contextlib.nullcontext()), \
                patch.object(maintenance,'verify_idle',side_effect=ValueError('busy')), \
                patch.object(maintenance.admin,'prepare') as prepare, \
                patch.object(maintenance.admin,'evict') as evict:
            with self.assertRaises(ValueError): maintenance.maintain(FakeDocker(),state,entries,evictions,'fixture-engine')
            prepare.assert_not_called();evict.assert_not_called()

    def test_unpublished_recovery_requires_explicit_authorization(self):
        state, entries, evictions = maintenance.plan(self.cfg, {self.digest})
        class FakeDocker:
            def engine(self): return 'fixture-engine'
            def volume(self, _name): return {'Name': 'fixture'}
        docker = FakeDocker()
        with patch.object(maintenance.admin, 'exclusive', return_value=contextlib.nullcontext()), \
                patch.object(maintenance, 'verify_idle'), \
                patch.object(maintenance.admin, 'evict') as evict, \
                patch.object(maintenance.admin, 'prepare', return_value={'digest': self.digest}) as prepare:
            with self.assertRaises(ValueError):
                maintenance.maintain(docker, state, entries, evictions, 'fixture-engine')
            evict.assert_not_called()
            prepare.assert_not_called()
            self.cfg['prepare'][0]['recoverUnpublished'] = True
            state, entries, evictions = maintenance.plan(self.cfg, {self.digest})
            maintenance.maintain(docker, state, entries, evictions, 'fixture-engine')
            evict.assert_called_once()
            prepare.assert_called_once()
            self.assertEqual(evict.call_args.args[0].digest, self.digest)


if __name__ == '__main__':
    unittest.main()
