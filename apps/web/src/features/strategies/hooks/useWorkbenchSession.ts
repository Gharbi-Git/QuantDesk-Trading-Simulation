
import { useEffect, useState } from 'react'

import {
  defaultSession,
  loadSession,
  saveSession,
} from '../types/session'

import type {
  WorkbenchSession,
} from '../types/session'

import type {
  WorkspaceNode,
} from '../types/workspace'

export function useWorkbenchSession(
  ownerId: string,
  projectId: string,
  nodes: WorkspaceNode[],
) {
  const [initial] = useState(() => {
    try {
      return loadSession(
        localStorage,
        ownerId,
        projectId,
        nodes,
      )
    } catch {
      return defaultSession(nodes)
    }
  })

  const [openTabs, setOpenTabs] =
    useState(initial.openTabs)

  const [activeFileId, setActiveFileId] =
    useState(initial.activeFileId)

  const [activity, setActivity] =
    useState<WorkbenchSession['activity']>(
      initial.activity,
    )

  const [expanded, setExpanded] =
    useState<Set<string>>(
      () => new Set(initial.expandedFolderIds),
    )

  const [rootExpanded, setRootExpanded] =
    useState(initial.rootExpanded)

  const [sidebarVisible, setSidebarVisible] =
    useState(initial.sidebarVisible)

  const [outputVisible, setOutputVisible] =
    useState(initial.outputVisible)

  const [activeBottomPanel, setActiveBottomPanel] =
    useState(initial.activeBottomPanel)

  const [sidebarWidth, setSidebarWidth] =
    useState(initial.sidebarWidth)

  const [outputHeight, setOutputHeight] =
    useState(initial.outputHeight)

  const [sessionSaveFailed, setSessionSaveFailed] =
    useState(false)

  useEffect(() => {
    const session: WorkbenchSession = {
      openTabs,
      activeFileId,
      activity,
      expandedFolderIds: [...expanded],
      rootExpanded,
      sidebarVisible,
      outputVisible,
      activeBottomPanel,
      sidebarWidth,
      outputHeight,
    }

    try {
      const saved = saveSession(
        localStorage,
        ownerId,
        projectId,
        session,
      )

      setSessionSaveFailed(!saved)
    } catch {
      setSessionSaveFailed(true)
    }
  }, [
    ownerId,
    projectId,
    openTabs,
    activeFileId,
    activity,
    expanded,
    rootExpanded,
    sidebarVisible,
    outputVisible,
    activeBottomPanel,
    sidebarWidth,
    outputHeight,
  ])

  return {
    openTabs,
    setOpenTabs,
    activeFileId,
    setActiveFileId,
    activity,
    setActivity,
    expanded,
    setExpanded,
    rootExpanded,
    setRootExpanded,
    sidebarVisible,
    setSidebarVisible,
    outputVisible,
    setOutputVisible,
    activeBottomPanel,
    setActiveBottomPanel,
    sidebarWidth,
    setSidebarWidth,
    outputHeight,
    setOutputHeight,
    sessionSaveFailed,
  }
}
