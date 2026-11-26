
import { useEffect, useState } from 'react'

import {
  initialEditorGroups,
  loadEditorGroups,
  saveEditorGroups,
} from '../types/editorGroups'

import {
  emptyTabState,
  loadEditorTabs,
} from '../types/editorTabs'

export function useEditorGroups(
  ownerId: string,
  projectId: string,
  fileIds: string[],
  legacyTabs: string[],
  legacyActiveFileId: string | null,
) {
  const [state, setState] = useState(() => {
    try {
      const legacyMeta = loadEditorTabs(
        localStorage,
        ownerId,
        projectId,
        fileIds,
        legacyTabs,
      )

      const fallback = initialEditorGroups(
        legacyTabs,
        legacyActiveFileId,
        legacyMeta,
      )

      return loadEditorGroups(
        localStorage,
        ownerId,
        projectId,
        fileIds,
        fallback,
      )
    } catch {
      return initialEditorGroups(
        legacyTabs,
        legacyActiveFileId,
        emptyTabState(),
      )
    }
  })

  const [saveFailed, setSaveFailed] =
    useState(false)

  useEffect(() => {
    try {
      setSaveFailed(
        !saveEditorGroups(
          localStorage,
          ownerId,
          projectId,
          state,
        ),
      )
    } catch {
      setSaveFailed(true)
    }
  }, [ownerId, projectId, state])

  return {
    state,
    setState,
    saveFailed,
  }
}
