import { describe, expect, it } from 'vitest'
import { classifyDeclaration, decodeLibraryCatalog } from '../types/researchLibraryCatalog'

const fixture = () => ({
  catalogVersion: '1.0',
  profiles: [{
    profileId: 'python-default', environmentId: 'python-core', version: '0.1.0',
    pythonVersion: '3.12.16', digest: 'sha256:' + 'a'.repeat(64),
    inventoryStatus: 'VERIFIED_LOCK', dispatchConfigured: true,
    packages: [{ name: 'numpy', version: '2.1.0' }],
  }],
})
describe('FE13 approved inventory', () => {
  it('matches exact pins, detects mismatched versions, and does not resolve unknown requirements', () => {
    const profile = decodeLibraryCatalog(fixture()).profiles[0]
    expect(classifyDeclaration('NumPy==2.1.0', profile)).toBe('Matches lock')
    expect(classifyDeclaration('numpy==3.0', profile)).toBe('Version differs')
    expect(classifyDeclaration('pandas', profile)).toBe('Not in lock')
    expect(classifyDeclaration('numpy>=2.0', profile)).toBe('Review manually')
    expect(classifyDeclaration('numpy')).toBe('Inventory unavailable')
  })
  it('rejects duplicated pins and false inventory claims', () => {
    const bad = fixture()
    bad.profiles[0].packages.push({ name: 'numpy', version: '3.0' })
    expect(() => decodeLibraryCatalog(bad)).toThrow()
    expect(() => decodeLibraryCatalog({ ...fixture(), profiles: [{ ...fixture().profiles[0], inventoryStatus: 'UNAVAILABLE' }] })).toThrow()
  })
})
