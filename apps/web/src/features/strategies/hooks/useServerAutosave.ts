import { useEffect } from 'react'
import { hasResearchDialog } from '../components/feedback/researchDialogs'
import { startServerAutosave } from '../types/serverAutosave'
import type { FilesPreferences } from '../types/filesPreferences'
import type { ServerWorkspaceState } from './useServerResearchWorkspace'

export function useServerAutosave(
  getSnapshot: (() => ServerWorkspaceState) | undefined,
  subscribe: ((listener: () => void) => () => void) | undefined,
  save: () => boolean | Promise<boolean>,
  preferences: FilesPreferences,
  paused: boolean,
): void {
  useEffect(() => {
    if (!getSnapshot || !subscribe || !preferences.enabled || paused) return
    return startServerAutosave(
      { getSnapshot, subscribe, save },
      preferences.delayMs,
      () => navigator.onLine && !hasResearchDialog(),
    )
  }, [getSnapshot, subscribe, save, preferences.enabled, preferences.delayMs, paused])
}
