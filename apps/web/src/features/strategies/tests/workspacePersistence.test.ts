import { describe, expect, it } from 'vitest'

import {
  createProject,
  loadProjects,
  removeProjectFromCatalog,
  workspaceKey,
  LEGACY_PROJECT_ID,
} from '../types/projects'

import {
  loadWorkspaceSnapshot,
  saveWorkspaceSnapshot,
} from '../types/workspacePersistence'

function fixture() {
  const data = new Map<string, string>()

  const storage = {
    getItem: (key: string) => data.get(key) ?? null,
    setItem: (key: string, value: string) => {
      data.set(key, value)
    },
    removeItem: (key: string) => {
      data.delete(key)
    },
  }

  const owner = 'owner'

  const projects = createProject(
    storage,
    owner,
    loadProjects(storage, owner),
    'Test',
    'blank',
  )

  const id = projects[projects.length - 1].id
  const key = workspaceKey(owner, id)

  const load = () =>
    loadWorkspaceSnapshot(storage, owner, id)

  const save = (
    base: ReturnType<typeof load>,
    content: string,
  ) =>
    saveWorkspaceSnapshot(
      storage,
      owner,
      id,
      base,
      [
        {
          id: 'main',
          kind: 'file',
          name: 'main.py',
          parentId: null,
          content,
        },
      ],
    )

  return { storage, owner, id, key, load, save }
}

describe('Workspace persistence safeguards', () => {
  it('supports successive saves with updated baselines', () => {
    const f = fixture()

    expect(f.save(f.load(), 'first').ok).toBe(true)
    expect(f.save(f.load(), 'second').ok).toBe(true)

    expect(f.load().nodes[0]).toMatchObject({
      content: 'second',
    })
  })

  it('rejects stale snapshots and preserves newer data', () => {
    const f = fixture()
    const stale = f.load()

    expect(f.save(stale, 'newer').ok).toBe(true)

    const raw = f.storage.getItem(f.key)

    expect(f.save(stale, 'stale').ok).toBe(false)
    expect(f.storage.getItem(f.key)).toBe(raw)
  })

  it('rejects saves after project deletion', () => {
    const f = fixture()
    const base = f.load()

    removeProjectFromCatalog(
      f.storage,
      f.owner,
      f.id,
    )

    expect(f.save(base, 'stale').ok).toBe(false)

    expect(
      f.storage.getItem(f.key),
    ).toBe(base.raw)
  })

  it('does not recreate an externally deleted workspace', () => {
    const f = fixture()
    const base = f.load()

    f.storage.removeItem(f.key)

    expect(f.save(base, 'stale').ok).toBe(false)

    expect(
      f.storage.getItem(f.key),
    ).toBeNull()
  })

  it('blocks writes after corrupted workspace restoration', () => {
    const f = fixture()

    f.storage.setItem(f.key, '{invalid')

    const base = f.load()

    expect(base.nodes).toEqual([])
    expect(f.save(base, 'replacement').ok).toBe(false)

    expect(
      f.storage.getItem(f.key),
    ).toBe('{invalid')
  })

  it('blocks writes when a non-legacy workspace is missing at open', () => {
    const f = fixture()

    f.storage.removeItem(f.key)

    expect(
      f.save(f.load(), 'replacement').ok,
    ).toBe(false)

    expect(
      f.storage.getItem(f.key),
    ).toBeNull()
  })

  it('allows first save of the legacy sample workspace', () => {
    const f = fixture()

    const base = loadWorkspaceSnapshot(
      f.storage,
      f.owner,
      LEGACY_PROJECT_ID,
    )

    expect(base.error).toBeNull()

    expect(
      saveWorkspaceSnapshot(
        f.storage,
        f.owner,
        LEGACY_PROJECT_ID,
        base,
        base.nodes,
      ).ok,
    ).toBe(true)
  })

  it('rejects invalid source trees without changing storage', () => {
    const f = fixture()
    const base = f.load()

    expect(
      saveWorkspaceSnapshot(
        f.storage,
        f.owner,
        f.id,
        base,
        [
          {
            id: 'bad',
            kind: 'folder',
            name: 'bad',
            parentId: 'missing',
          },
        ],
      ).ok,
    ).toBe(false)

    expect(
      f.storage.getItem(f.key),
    ).toBe(base.raw)
  })

  it('reports storage failures without replacing the saved version', () => {
    const f = fixture()
    const base = f.load()

    const blocked = {
      ...f.storage,
      setItem: () => {
        throw Error('Quota exceeded')
      },
    }

    expect(
      saveWorkspaceSnapshot(
        blocked,
        f.owner,
        f.id,
        base,
        base.nodes,
      ).ok,
    ).toBe(false)

    expect(
      f.storage.getItem(f.key),
    ).toBe(base.raw)
  })
})
