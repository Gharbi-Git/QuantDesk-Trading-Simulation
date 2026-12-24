export type ApprovedPackage = { name: string; version: string }
export type LibraryEnvironment = {
  profileId: string
  environmentId: string
  version: string
  digest: string
  pythonVersion: string
  inventoryStatus: 'VERIFIED_LOCK' | 'UNAVAILABLE'
  dispatchConfigured: boolean
  packages: ApprovedPackage[]
}
export type LibraryCatalog = { catalogVersion: '1.0'; profiles: LibraryEnvironment[] }

const identifier = /^[a-zA-Z0-9_.:-]{1,128}$/
const name = /^[a-z0-9]+(?:-[a-z0-9]+)*$/
const version = /^[a-zA-Z0-9][a-zA-Z0-9.+!_-]{0,127}$/
function object(value: unknown): Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('Invalid library catalog')
  return value as Record<string, unknown>
}
function string(value: unknown, pattern: RegExp): string {
  if (typeof value !== 'string' || !pattern.test(value)) throw new Error('Invalid library catalog field')
  return value
}
export function decodeLibraryCatalog(value: unknown): LibraryCatalog {
  const root = object(value)
  if (root.catalogVersion !== '1.0' || !Array.isArray(root.profiles) || root.profiles.length > 64)
    throw new Error('Invalid library catalog version or size')
  const ids = new Set<string>()
  const profiles = root.profiles.map(raw => {
    const p = object(raw)
    const profileId = string(p.profileId, identifier)
    if (ids.has(profileId)) throw new Error('Duplicate environment profile')
    ids.add(profileId)
    const inventoryStatus = p.inventoryStatus
    if (inventoryStatus !== 'VERIFIED_LOCK' && inventoryStatus !== 'UNAVAILABLE') throw new Error('Invalid inventory state')
    if (typeof p.dispatchConfigured !== 'boolean' || !Array.isArray(p.packages) || p.packages.length > 64
      || (inventoryStatus === 'UNAVAILABLE' && p.packages.length !== 0)
      || (inventoryStatus === 'VERIFIED_LOCK' && p.packages.length === 0)) throw new Error('Invalid inventory')
    const names = new Set<string>()
    const packages = p.packages.map(rawPackage => {
      const item = object(rawPackage)
      const packageName = string(item.name, name)
      if (names.has(packageName)) throw new Error('Duplicate package')
      names.add(packageName)
      return { name: packageName, version: string(item.version, version) }
    })
    return { profileId, environmentId: string(p.environmentId, identifier), version: string(p.version, identifier),
      digest: string(p.digest, /^sha256:[a-f0-9]{64}$/), pythonVersion: string(p.pythonVersion, /^[0-9]+\.[0-9]+\.[0-9]+[a-zA-Z0-9.+-]*$/),
      inventoryStatus, dispatchConfigured: p.dispatchConfigured, packages } as LibraryEnvironment
  })
  return { catalogVersion: '1.0', profiles }
}

export function classifyDeclaration(text: string, environment?: LibraryEnvironment):
  'Matches lock' | 'Version differs' | 'Not in lock' | 'Review manually' | 'Inventory unavailable' {
  if (!environment || environment.inventoryStatus !== 'VERIFIED_LOCK') return 'Inventory unavailable'
  const match = /^([a-zA-Z0-9][a-zA-Z0-9._-]*)(?:\s*==\s*([a-zA-Z0-9][a-zA-Z0-9.+!_-]*))?$/.exec(text)
  if (!match) return 'Review manually'
  const normalized = match[1].toLowerCase().replace(/[-_.]+/g, '-')
  const p = environment.packages.find(item => item.name === normalized)
  if (!p) return 'Not in lock'
  return !match[2] || p.version === match[2] ? 'Matches lock' : 'Version differs'
}
