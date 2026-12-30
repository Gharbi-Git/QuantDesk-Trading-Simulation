import type { ServerWorkspaceState } from '../hooks/useServerResearchWorkspace'

export function shouldAutosave(state: ServerWorkspaceState): boolean {
  return state.status === 'ready' && state.baseline !== null &&
    state.dirty && !state.requiresReload && state.error === null
}

type Source = {
  getSnapshot: () => ServerWorkspaceState
  subscribe: (listener: () => void) => () => void
  save: () => boolean | Promise<boolean>
}

// Each real publication (edit or completed save) restarts the quiet period.
// Never retry a rejected/uncertain mutation automatically.
export function startServerAutosave(
  source: Source,
  delay: number,
  available: () => boolean,
): () => void {
  let timer: ReturnType<typeof setTimeout> | undefined
  let disposed = false
  function schedule() {
    clearTimeout(timer)
    timer = undefined
    if (disposed || !shouldAutosave(source.getSnapshot())) return
    timer = setTimeout(() => {
      if (disposed || !shouldAutosave(source.getSnapshot())) return
      if (!available()) { schedule(); return }
      // Controller publishes saving synchronously and owns the mutation.
      // No fallback write, no retry on failure, no client-side persistence.
      void Promise.resolve(source.save()).catch(() => undefined)
    }, delay)
  }
  const unsubscribe = source.subscribe(schedule)
  schedule()
  return () => { disposed = true; clearTimeout(timer); unsubscribe() }
}
