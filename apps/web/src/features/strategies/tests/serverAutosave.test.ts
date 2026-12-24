import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { shouldAutosave, startServerAutosave } from '../types/serverAutosave'
import type { ServerWorkspaceState } from '../hooks/useServerResearchWorkspace'

function fixture() {
  let state = {
    projectId: 'project',
    status: 'ready',
    baseline: { project: { id: 'project', name: 'Research', template: 'modular', blueprintVersion: '1.0', currentRevisionId: null, currentRevisionNumber: 0, version: 1, createdAtUtc: '2026-12-23T00:00:00Z', updatedAtUtc: '2026-12-23T00:00:00Z' }, revision: null, nodes: [] },
    dirty: true,
    requiresReload: false,
    error: null,
    nodes: [],
  } as ServerWorkspaceState
  const listeners = new Set<() => void>()
  const publish = (patch: Partial<ServerWorkspaceState>) => {
    state = { ...state, ...patch }
    listeners.forEach(fn => fn())
  }
  const save = vi.fn(() => { publish({ status: 'saving' }); return Promise.resolve(true) })
  const source = {
    getSnapshot: () => state,
    subscribe: (fn: () => void) => { listeners.add(fn); return () => { listeners.delete(fn) } },
    save,
  }
  return { publish, source, save }
}
describe('revision-aware server autosave', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())
  it('debounces edits and does not double-submit', () => {
    const f = fixture()
    const stop = startServerAutosave(f.source, 700, () => true)
    vi.advanceTimersByTime(500)
    f.publish({ dirty: true })
    vi.advanceTimersByTime(699)
    expect(f.save).not.toHaveBeenCalled()
    vi.advanceTimersByTime(1)
    expect(f.save).toHaveBeenCalledTimes(1)
    vi.advanceTimersByTime(5000)
    expect(f.save).toHaveBeenCalledTimes(1)
    stop()
  })
  it('schedules remaining dirty edits after a successful write', () => {
    const f = fixture()
    const stop = startServerAutosave(f.source, 700, () => true)
    vi.advanceTimersByTime(700)
    f.publish({ status: 'ready', dirty: true })
    vi.advanceTimersByTime(700)
    expect(f.save).toHaveBeenCalledTimes(2)
    stop()
  })
  it('does not retry a conflict or an explicit rejected save', () => {
    const f = fixture()
    const stop = startServerAutosave(f.source, 700, () => true)
    f.publish({ status: 'conflict', requiresReload: true })
    vi.advanceTimersByTime(5000)
    expect(f.save).not.toHaveBeenCalled()
    f.publish({ status: 'ready', requiresReload: false, error: { code: 'INVALID_WORKSPACE', message: 'Invalid', status: 400 } })
    vi.advanceTimersByTime(5000)
    expect(f.save).not.toHaveBeenCalled()
    stop()
  })
  it('waits when offline or a confirmation dialog is open', () => {
    const f = fixture()
    let available = false
    const stop = startServerAutosave(f.source, 700, () => available)
    vi.advanceTimersByTime(1400)
    expect(f.save).not.toHaveBeenCalled()
    available = true
    vi.advanceTimersByTime(700)
    expect(f.save).toHaveBeenCalledTimes(1)
    stop()
  })
  it('cancels timers on project switch or disable and ignores clean workspaces', () => {
    const f = fixture()
    const stop = startServerAutosave(f.source, 700, () => true)
    stop()
    vi.advanceTimersByTime(5000)
    expect(f.save).not.toHaveBeenCalled()
    f.publish({ dirty: false })
    expect(shouldAutosave(f.source.getSnapshot())).toBe(false)
  })
})
