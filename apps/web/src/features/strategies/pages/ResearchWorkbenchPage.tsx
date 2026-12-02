import {
  resolveConfiguredShortcut,
  getShortcutLabel,
  isConfigurableAction,
} from '../types/shortcutPreferences'


import {
  Fragment,
  useCallback,
  useEffect,
  useRef,
  useState,
} from 'react'
import {
  hasResearchDialog,
  requestResearchDecision,
} from '../components/feedback/researchDialogs'

import {
  registerResearchLeaveGuard,
  requestResearchLeave,
} from '../types/researchNavigation'
import {
  ArrowLeft,
  Columns2,
  Command,
  CircleDashed,
  Package,
  Files,
  FolderOpen,
  Maximize2,
  Minimize2,
  PanelBottom,
  PanelLeft,
  Rows2,
  Save,
  Search,
  X,
} from 'lucide-react'

import { CommandPalette } from '../components/commands/CommandPalette'
import { EditorTabMenu } from '../components/workbench/EditorTabMenu'
import { GoToLineDialog } from '../components/workbench/GoToLineDialog'

import { EditorGroupPane } from '../components/groups/EditorGroupPane'

import type {
  GroupTabMenu,
  TabDrag,
} from '../components/groups/EditorGroupPane'

import { GroupDivider } from '../components/groups/GroupDivider'

import {
  WorkspaceExplorer,
  WorkspaceFileIcon,
} from '../components/explorer/WorkspaceExplorer'

import { LibraryManager } from '../components/workbench/LibraryManager'
import { unavailableEnvironment } from '../types/libraryManager'
import type { WorkbenchActivity } from '../types/libraryManager'
import { ExecutionControls } from '../components/workbench/ExecutionControls'
import { RunConfigurationsDialog } from '../components/workbench/RunConfigurationsDialog'
import { normalizeRunSettings } from '../types/runConfigurations'
import type { ProjectExecutionSettings } from '../types/runConfigurations'
import { saveProjectRunSettings } from '../types/projects'
import { describeExecutionAction, isRunnablePythonFile } from '../types/executionActions'
import type { ExecutionAction } from '../types/executionActions'
import { ExecutionBottomPanel } from '../components/workbench/ExecutionBottomPanel'
import { ResizeHandle } from '../components/workbench/ResizeHandle'
import { AnimatedPanel } from '../components/feedback/AnimatedPanel'

import { useEditorGroups } from '../hooks/useEditorGroups'
import { useWorkbenchSession } from '../hooks/useWorkbenchSession'
import { useResearchWorkspace } from '../hooks/useResearchWorkspace'

import type {
  ResearchWorkspace,
} from '../hooks/useResearchWorkspace'

import {
  useServerResearchWorkspace,
} from '../hooks/useServerResearchWorkspace'

import {
  createServerWorkbenchWorkspace,
  hasServerWorkspacePendingChanges,
  serverWorkbenchLayoutOwnerId,
} from '../hooks/serverWorkbenchWorkspace'

import {
  getAdjacentTab,
  resolveWorkbenchShortcut,
  shouldBlockBrowserShortcut,
  workbenchCommands,
} from '../types/commands'

import type {
  PaletteMode,
  WorkbenchAction,
} from '../types/commands'

import {
  getAncestorFolderIds,
  getClosableTabs,
  getReopenCandidate,
} from '../types/editorTabs'

import type {
  DropSide,
  EditorCursor,
  EditorNavigation,
  EditorPosition,
} from '../types/editorTabs'

import {
  activateEditorGroup,
  closeGroupTabs,
  mergeEditorGroup,
  moveGroupTab,
  openGroupFile,
  pinGroupTab,
  removeGroupFiles,
  splitEditorGroup,
} from '../types/editorGroups'

import type {
  EditorGroup,
  GroupId,
  SplitDirection,
} from '../types/editorGroups'

import {
  getNodePath,
  isFile,
} from '../types/workspace'

import type {
  ResearchProject,
} from '../types/projects'

import './research-studio.css'
import '../components/workbench/advanced-editor.css'
import '../components/groups/editor-groups.css'

import { Settings as SettingsIcon } from 'lucide-react'
import { useResearchPreferences } from '../hooks/useResearchPreferences'
import { ResearchThemeContext } from '../components/settings/ResearchThemeContext'
import { ResearchSettingsDialog } from '../components/settings/ResearchSettingsDialog'
import '../components/settings/research-themes.css'

// ============================================================
// Research Workbench entry points
// ============================================================

type Props = {
  ownerId: string
  project: ResearchProject
  onExit: () => void
}

type ServerWorkbenchProps = {
  ownerId: string
  projectId: string
  onExit: () => void
}

type SharedWorkbenchProps = {
  ownerId: string

  project: Pick<
    ResearchProject,
    'id' | 'name' | 'executionSettings'
  >

  storage: 'local' | 'server'

  workspace: ResearchWorkspace

  preferencesState:
    ReturnType<typeof useResearchPreferences>

  setLeavePromptOpen: (open: boolean) => void

  onExit: () => void
}

type GroupNavigation = EditorNavigation & {
  groupId: GroupId
}

// ============================================================
// Existing local workbench entry point
// ============================================================

export default function ResearchWorkbenchPage({
  ownerId,
  project,
  onExit,
}: Props) {
  const preferencesState =
    useResearchPreferences(ownerId)

  const { preferences } =
    preferencesState

  const [leavePromptOpen, setLeavePromptOpen] =
    useState(false)

  const workspace = useResearchWorkspace(
    ownerId,
    project.id,
    {
      ...preferences.files,

      enabled:
        preferences.files.enabled &&
        !leavePromptOpen,
    },
  )

  return (
    <SharedResearchWorkbench
      ownerId={ownerId}
      project={project}
      storage="local"
      workspace={workspace}
      preferencesState={preferencesState}
      setLeavePromptOpen={setLeavePromptOpen}
      onExit={onExit}
    />
  )
}

// ============================================================
// New server-backed workbench entry point
// ============================================================

export function ServerResearchWorkbenchPage({
  ownerId,
  projectId,
  onExit,
}: ServerWorkbenchProps) {
  const preferencesState =
    useResearchPreferences(ownerId)

  const { preferences } =
    preferencesState

  const [, setLeavePromptOpen] =
    useState(false)

  const server =
    useServerResearchWorkspace(projectId)

  const getSnapshot = server.getSnapshot

  // Protect unsaved edits and active mutations during
  // browser refresh, tab close or browser navigation.
  useEffect(() => {
    function beforeUnload(
      event: BeforeUnloadEvent,
    ) {
      if (
        !hasServerWorkspacePendingChanges(
          getSnapshot(),
        )
      ) {
        return
      }

      event.preventDefault()
      event.returnValue = ''
    }

    window.addEventListener(
      'beforeunload',
      beforeUnload,
    )

    return () => {
      window.removeEventListener(
        'beforeunload',
        beforeUnload,
      )
    }
  }, [getSnapshot])

  // Do not mount the editor until the authoritative
  // server workspace has been loaded successfully.
  if (server.baseline === null) {
    return (
      <ResearchThemeContext.Provider
        value={preferences}
      >
        <div
          className="research-studio"
          data-research-theme={preferences.theme}
        >
          <header className="rs-titlebar">
            <button
              type="button"
              className="rs-back-button"
              onClick={onExit}
            >
              <ArrowLeft size={16} />
              Projects
            </button>

            <span className="rs-title-divider" />

            <span className="rs-title">
              Server Research Workspace
            </span>
          </header>

          <div className="rs-empty-editor">
            {server.error ? (
              <>
                <p role="alert">
                  {server.error.message}
                </p>

                <button
                  type="button"
                  className="rp-secondary"
                  disabled={server.busy}
                  onClick={() => {
                    void server.load()
                  }}
                >
                  Retry loading workspace
                </button>
              </>
            ) : (
              <p role="status">
                Loading server workspace...
              </p>
            )}
          </div>
        </div>
      </ResearchThemeContext.Provider>
    )
  }

  const workspace =
    createServerWorkbenchWorkspace(server)

  return (
    <SharedResearchWorkbench
      ownerId={ownerId}
      project={server.baseline.project}
      storage="server"
      workspace={workspace}
      preferencesState={preferencesState}
      setLeavePromptOpen={setLeavePromptOpen}
      onExit={onExit}
    />
  )
}

// ============================================================
// Shared Research Workbench
// ============================================================

function SharedResearchWorkbench({
  ownerId,
  project,
  storage,
  workspace,
  preferencesState,
  setLeavePromptOpen,
  onExit,
}: SharedWorkbenchProps) {
  const {
    preferences,
    setTheme,
    setEditorPreferences,
    resetEditorPreferences,
    setShortcut,
    resetShortcuts,
    setFilesPreferences,
    resetAllPreferences,
    replacePreferences,
    preferencesSaveFailed,
  } = preferencesState

  const [settingsOpen, setSettingsOpen] =
    useState(false)

  const layoutOwnerId =
    storage === 'server'
      ? serverWorkbenchLayoutOwnerId(ownerId)
      : ownerId
  const files = workspace.nodes.filter(isFile)

  const fileIds = files.map(
    (file) => file.id,
  )

  // ----------------------------------------
  // Persistent workbench layout
  // ----------------------------------------

  const {
    openTabs: legacyTabs,
    activeFileId: legacyActiveFileId,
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
} = useWorkbenchSession(
  layoutOwnerId,
  project.id,
  workspace.nodes,
)

  // ----------------------------------------
  // Independent editor groups
  // ----------------------------------------

  const {
    state: editorGroups,
    setState: setEditorGroups,
    saveFailed: groupSaveFailed,
 } = useEditorGroups(
  layoutOwnerId,
  project.id,
  fileIds,
  legacyTabs,
  legacyActiveFileId,
)

  const groups = editorGroups.groups

  const activeGroup =
    groups.find(
      (group) =>
        group.id === editorGroups.activeGroupId,
    ) ?? groups[0]

  const split = groups.length === 2

  const currentFile = files.find(
    (file) =>
      file.id === activeGroup.activeFileId,
  )

  // ----------------------------------------
  // Temporary interface state
  // ----------------------------------------

  const [executionNotice, setExecutionNotice] = useState('')

  const [runSettings, setRunSettings] =
    useState<ProjectExecutionSettings>(
      () => normalizeRunSettings(
        project.executionSettings,
        workspace.nodes,
      ),
    )

  const [runConfigDialog, setRunConfigDialog] =
    useState<{ fileId?: string } | null>(null)

  const initialRunSettingsSaved = useRef(false)

  const [focusMode, setFocusMode] =
    useState(false)

  const [searchQuery, setSearchQuery] =
    useState('')

  const [paletteMode, setPaletteMode] =
    useState<PaletteMode | null>(null)

  const [tabMenu, setTabMenu] =
    useState<GroupTabMenu | null>(null)

  const [goToLineOpen, setGoToLineOpen] =
    useState(false)

  const [navigation, setNavigation] =
    useState<GroupNavigation | null>(null)

  const [cursors, setCursors] = useState<
    Partial<Record<GroupId, EditorCursor>>
  >({})

  const [drag, setDrag] =
    useState<TabDrag | null>(null)

  const [revealRequest, setRevealRequest] =
    useState<{ id: string } | null>(null)

  const searchInputRef =
    useRef<HTMLInputElement>(null)

  const explorerRef =
    useRef<HTMLElement>(null)

  const editorFocus = useRef<
    Partial<Record<GroupId, () => void>>
  >({})

  const pendingFocus =
    useRef<GroupId | null>(null)

  // ----------------------------------------
  // Derived workbench state
  // ----------------------------------------

  const showSidebar =
    sidebarVisible && !focusMode

  const showOutput =
    outputVisible && !focusMode

  // The sidebar stays mounted while hidden. Focus search only when visible.
  useEffect(() => {
    if (!showSidebar || activity !== 'search') return

    const frame = window.requestAnimationFrame(() => {
      searchInputRef.current?.focus()
    })

    return () => window.cancelAnimationFrame(frame)
  }, [showSidebar, activity])

  const activeCursor =
    cursors[activeGroup.id]

  const displayedCursor =
    activeCursor?.fileId === currentFile?.id
      ? activeCursor
      : undefined

  const lineCount =
    currentFile?.content
      .split(/\r\n|\r|\n/).length ?? 1

  const reopenCandidate =
    getReopenCandidate(
      activeGroup.meta,
      fileIds,
      activeGroup.tabs,
    )

  // ----------------------------------------
  // Editor group focus management
  // ----------------------------------------

  function activateGroup(
    groupId: GroupId,
  ) {
    // Cancel outdated focus requests.

    if (
      pendingFocus.current &&
      pendingFocus.current !== groupId
    ) {
      pendingFocus.current = null
    }

    setEditorGroups((previous) =>
      activateEditorGroup(
        previous,
        groupId,
      ),
    )
  }

  function registerFocus(
    groupId: GroupId,
    focus: (() => void) | null,
  ) {
    if (!focus) {
      delete editorFocus.current[groupId]
      return
    }

    editorFocus.current[groupId] = focus

    if (pendingFocus.current === groupId) {
      pendingFocus.current = null

      focus()
    }
  }

  function requestGroupFocus(
    groupId: GroupId,
  ) {
    // Wait for the target editor to register
    // its focus callback after rendering.

    pendingFocus.current = groupId
  }

  // ----------------------------------------
  // File opening and precise navigation
  // ----------------------------------------

  function openFile(
    id: string,
    groupId = activeGroup.id,
  ) {
    setNavigation(null)

    setEditorGroups((previous) =>
      openGroupFile(
        previous,
        groupId,
        id,
      ),
    )
  }

  function navigateTo(
    id: string,
    lineNumber: number,
    column = 1,
    groupId = activeGroup.id,
  ) {
    if (
      !files.some(
        (file) => file.id === id,
      )
    ) {
      return
    }

    openFile(id, groupId)

    setNavigation({
      groupId,
      fileId: id,
      lineNumber,
      column,
    })
  }

  const handleNavigationHandled =
    useCallback(
      (completed: EditorNavigation) => {
        setNavigation((previous) =>
          previous === completed
            ? null
            : previous,
        )
      },
      [],
    )

  function updateCursor(
    groupId: GroupId,
    cursor: EditorCursor,
  ) {
    setCursors((previous) => {
      const old = previous[groupId]

      if (
        old?.fileId === cursor.fileId &&
        old.lineNumber === cursor.lineNumber &&
        old.column === cursor.column
      ) {
        return previous
      }

      return {
        ...previous,
        [groupId]: cursor,
      }
    })
  }

  // ----------------------------------------
  // Split editor operations
  // ----------------------------------------

  function splitGroup(
    direction: SplitDirection,
    groupId = activeGroup.id,
    fileId?: string,
  ) {
    const otherId: GroupId =
      groupId === 'primary'
        ? 'secondary'
        : 'primary'

    setNavigation(null)
    setTabMenu(null)

    setEditorGroups((previous) =>
      splitEditorGroup(
        previous,
        groupId,
        direction,
        fileId,
      ),
    )

    requestGroupFocus(otherId)
  }

  function closeGroup(
    groupId: GroupId,
  ) {
    const survivor = groups.find(
      (group) => group.id !== groupId,
    )

    if (!survivor) return

    setNavigation(null)
    setTabMenu(null)
    setDrag(null)

    setEditorGroups((previous) =>
      mergeEditorGroup(
        previous,
        groupId,
      ),
    )

    requestGroupFocus(survivor.id)
  }

  function focusOtherGroup() {
    const other = groups.find(
      (group) =>
        group.id !== activeGroup.id,
    )

    if (!other) return

    activateGroup(other.id)

    requestGroupFocus(other.id)
  }

  // ----------------------------------------
  // Drag-and-drop editor tabs
  // ----------------------------------------

  function moveTab(
    source: TabDrag,
    targetGroupId: GroupId,
    targetFileId?: string,
    side: DropSide = 'after',
  ) {
    setEditorGroups((previous) =>
      moveGroupTab(
        previous,
        source.groupId,
        targetGroupId,
        source.fileId,
        targetFileId,
        side,
      ),
    )

    setDrag(null)
    setTabMenu(null)

    if (
      source.groupId !== targetGroupId
    ) {
      setNavigation(null)

      requestGroupFocus(
        targetGroupId,
      )
    }
  }

  function moveToOtherGroup(
    groupId: GroupId,
    fileId: string,
  ) {
    const other = groups.find(
      (group) => group.id !== groupId,
    )

    if (!other) return

    moveTab(
      {
        groupId,
        fileId,
      },
      other.id,
    )
  }

  // ----------------------------------------
  // Editor tab management
  // ----------------------------------------

  function closeTabs(
    groupId: GroupId,
    ids: string[],
  ) {
    setEditorGroups((previous) =>
      closeGroupTabs(
        previous,
        groupId,
        ids,
      ),
    )

    setNavigation((previous) =>
      previous?.groupId === groupId &&
      ids.includes(previous.fileId)
        ? null
        : previous,
    )

    setTabMenu(null)
  }

  function bulkClose(
    group: EditorGroup,
    mode: 'all' | 'others' | 'right',
    referenceId?: string,
  ) {
    closeTabs(
      group.id,
      getClosableTabs(
        group.tabs,
        group.meta.pinnedIds,
        mode,
        referenceId,
      ),
    )

    if (
      mode === 'others' &&
      referenceId &&
      group.tabs.includes(referenceId)
    ) {
      openFile(
        referenceId,
        group.id,
      )
    }
  }

  function togglePin(
    groupId: GroupId,
    fileId: string,
  ) {
    setEditorGroups((previous) =>
      pinGroupTab(
        previous,
        groupId,
        fileId,
      ),
    )
  }

  function reopenClosedTab(
    group = activeGroup,
  ) {
    const candidate =
      getReopenCandidate(
        group.meta,
        fileIds,
        group.tabs,
      )

    if (candidate) {
      openFile(
        candidate,
        group.id,
      )
    }
  }

  // ----------------------------------------
  // Explorer operations
  // ----------------------------------------

  function showExplorer() {
    setFocusMode(false)

    setActivity('explorer')

    setSidebarVisible(true)
  }

  function selectActivity(
    next: WorkbenchActivity,
  ) {
    setFocusMode(false)
    setTabMenu(null)

    if (
      showSidebar &&
      activity === next
    ) {
      setSidebarVisible(false)
      return
    }

    setActivity(next)

    setSidebarVisible(true)
  }

  function revealFile(
    id: string,
    groupId = activeGroup.id,
  ) {
    if (!fileIds.includes(id)) return

    openFile(id, groupId)

    const ancestors =
      getAncestorFolderIds(
        workspace.nodes,
        id,
      )

    setExpanded((previous) =>
      new Set([
        ...previous,
        ...ancestors,
      ]),
    )

    setRootExpanded(true)

    showExplorer()

    setRevealRequest({ id })
  }

  // Scroll the revealed file into view
  // once the Explorer has rendered.

  useEffect(() => {
    if (!revealRequest) return

    const frame =
      window.requestAnimationFrame(() => {
        const rows =
          explorerRef.current
            ?.querySelectorAll<HTMLElement>(
              '[data-node-id]',
            )

        if (!rows) return

        const row = Array.from(rows).find(
          (element) =>
            element.dataset.nodeId ===
            revealRequest.id,
        )

        row?.focus({
          preventScroll: true,
        })

        row?.scrollIntoView({
          block: 'nearest',
          inline: 'nearest',
        })
      })

    return () => {
      window.cancelAnimationFrame(frame)
    }
  }, [revealRequest])

  function createFileFromMenu(
    rawName: string,
  ) {
    const name = rawName.trim()

    if (!name) {
      throw new Error(
        'A filename is required.',
      )
    }

    const groupId =
      tabMenu?.groupId ??
      activeGroup.id

    const target = files.find(
      (file) =>
        file.id === tabMenu?.fileId,
    )

    const id = workspace.create(
      'file',
      target?.parentId ?? null,
      name,
    )

    if (target) {
      const ancestors =
        getAncestorFolderIds(
          workspace.nodes,
          target.id,
        )

      setExpanded((previous) =>
        new Set([
          ...previous,
          ...ancestors,
        ]),
      )
    }

    setRootExpanded(true)

    showExplorer()

    openFile(id, groupId)
  }

  function deleteNode(id: string) {
    const removed =
      workspace.remove(id)

    // Remove deleted file references
    // from every editor group.

    setEditorGroups((previous) =>
      removeGroupFiles(
        previous,
        removed,
      ),
    )

    setExpanded((previous) =>
      new Set(
        [...previous].filter(
          (folderId) =>
            !removed.has(folderId),
        ),
      ),
    )

    setNavigation((previous) =>
      previous &&
      removed.has(previous.fileId)
        ? null
        : previous,
    )

    setTabMenu(null)
  }

  // ----------------------------------------
  // Shared workspace search
  // ----------------------------------------

  const query =
    searchQuery.trim().toLowerCase()

  const searchResults = query
    ? files
        .map((file) => ({
          file,

          path: getNodePath(
            workspace.nodes,
            file.id,
          ),

          lines: file.content
            .split(/\r\n|\r|\n/)
            .map((text, index) => ({
              text,

              number: index + 1,

              column:
                text.toLowerCase()
                  .indexOf(query) + 1,
            }))
            .filter(
              (line) => line.column > 0,
            ),
        }))
        .filter(
          (result) =>
            result.path.toLowerCase()
              .includes(query) ||
            result.lines.length > 0,
        )
    : []

  // ----------------------------------------
  // Quick file opening
  // ----------------------------------------

  const quickOpenFiles = files
    .map((file) => ({
      id: file.id,

      label: file.name,

      detail: getNodePath(
        workspace.nodes,
        file.id,
      ),
    }))
    .sort((a, b) =>
      a.detail.localeCompare(b.detail),
    )

  // ----------------------------------------
  // Command palette availability
  // ----------------------------------------

  const availableCommands =
    [
      ...workbenchCommands.map((command) => {
        if (
          isConfigurableAction(command.id) &&
          preferences.shortcuts[command.id]
        ) {
          return {
            ...command,
            shortcut: getShortcutLabel(
              command.id,
              preferences.shortcuts,
            ),
          }
        }

        return command
      }),
      {
        id: 'settings' as const,
        label: 'Preferences: Open Settings',
        detail: 'Configure the Research Studio appearance',
      },
    ].filter((command) => {
      switch (command.id) {
        case 'close-tab':
        case 'go-to-line':
        case 'reveal-file':
        case 'toggle-pin':
          return Boolean(currentFile)

        case 'next-tab':
        case 'previous-tab':
          return activeGroup.tabs.length > 1

        case 'reopen-tab':
          return Boolean(reopenCandidate)

        case 'close-right':
          return getClosableTabs(
            activeGroup.tabs,
            activeGroup.meta.pinnedIds,
            'right',
            currentFile?.id,
          ).length > 0

        case 'focus-other-group':
        case 'close-group':
          return split

        case 'move-other-group':
          return split &&
            Boolean(currentFile)

        default:
          return true
      }
    })

  // ----------------------------------------
  // Exit workbench
  // ----------------------------------------

async function confirmExit(): Promise<boolean> {
  if (
    hasResearchDialog()
    || settingsOpen
    || runConfigDialog
  ) {
    return false
  }

  // Never leave through application navigation
  // while a server mutation is still pending.
  if (workspace.isSaving?.()) {
    return false
  }

  const pendingChanges =
    workspace.hasPendingChanges?.()
    ?? workspace.dirty

  if (!pendingChanges) {
    return true
  }

  setLeavePromptOpen(true)

  let leaving = false

  try {
    const decision =
      await requestResearchDecision({
        title: 'Unsaved changes',

        message:
          `Do you want to save your changes to "${project.name}" before leaving?`,

        detail:
          'Changes made since the last confirmed save may be lost if you leave without saving. An unresolved server save may also require reconciliation.',

        tone: 'warning',

        buttons: [
          {
            value: 'discard',
            label: "Don't save",
            kind: 'secondary',
          },
          {
            value: 'save',
            label: 'Save & leave',
            kind: 'primary',
          },
        ],
      })

    if (
      decision === 'cancel'
      || workspace.isSaving?.()
    ) {
      return false
    }

    if (decision === 'discard') {
      leaving = true
      return true
    }

    // Local saves return a boolean.
    // Server saves return Promise<boolean>.
    // Await supports both persistence systems.
    const saved = await  workspace.save()

    // A successful HTTP response is not sufficient
    // if the user made additional edits while saving.
    const stillPending =
      workspace.hasPendingChanges?.()
      ?? false

    if (!saved || stillPending) {
      await requestResearchDecision({
        title: 'Workspace not fully saved',

        message:
          'The workspace could not be fully saved. Research Studio will remain open.',

        detail:
          'Check the save status. Your working copy remains available. Further changes or an unresolved server conflict may still require attention.',

        tone: 'danger',

        buttons: [
          {
            value: 'stay',
            label: 'Continue editing',
            kind: 'primary',
          },
        ],
      })

      return false
    }

    leaving = true

    return true
  } finally {
    if (!leaving) {
      setLeavePromptOpen(false)
    }
  }
}

  useEffect(() => {
    return registerResearchLeaveGuard(
      confirmExit,
    )
  })

  async function exitStudio() {
    const allowed =
      await requestResearchLeave()

    if (allowed) {
      onExit()
    }
  }

  // ----------------------------------------
  // Workbench command execution
  // ----------------------------------------

 useEffect(() => {
  if (
    storage === 'server' ||
    project.executionSettings !== undefined ||
    initialRunSettingsSaved.current ||
    workspace.saveError
  ) {
    return
  }

    initialRunSettingsSaved.current = true

    try {
      const saved = saveProjectRunSettings(
        localStorage,
        ownerId,
        project.id,
        runSettings,
        true,
      )

      setRunSettings(saved)
    } catch {
      setExecutionNotice(
        'Unable to initialize saved run configurations.',
      )

      setFocusMode(false)
      setActiveBottomPanel('output')
      setOutputVisible(true)
    }
  }, [
    storage,
    ownerId,
    project.id,
    project.executionSettings,
    runSettings,
    workspace.saveError,
    setActiveBottomPanel,
    setOutputVisible,
  ])

 function saveRunSettings(
  next: ProjectExecutionSettings,
): string | null {
  // Server run configuration persistence is not
  // integrated until Phase 5.9.
  //
  // Until then, these settings are session-only.
  // Never write them into the legacy local catalog.
  if (storage === 'server') {
    setRunSettings(
      normalizeRunSettings(
        next,
        workspace.nodes,
      ),
    )

    return null
  }

  try {
      const saved = saveProjectRunSettings(
        localStorage,
        ownerId,
        project.id,
        next,
      )

      setRunSettings(saved)

      return null
    } catch {
      return 'Unable to save run configurations. Check browser storage.'
    }
  }

  function selectRunConfiguration(id: string | null) {
    const error = saveRunSettings({
      ...runSettings,
      activeConfigurationId: id,
    })

    if (error) {
      setExecutionNotice(error)
      setFocusMode(false)
      setActiveBottomPanel('output')
      setOutputVisible(true)
    }
  }

  function handleExecutionAction(action: ExecutionAction) {
    setExecutionNotice(
      describeExecutionAction(action, workspace.nodes, runSettings),
    )

    setFocusMode(false)
    setActiveBottomPanel('output')
    setOutputVisible(true)
  }

  function executeAction(
    action: WorkbenchAction | 'settings',
  ) {
    switch (action) {
      case 'settings':
        setPaletteMode(null)
        setTabMenu(null)
        setGoToLineOpen(false)
        pendingFocus.current = null
        setSettingsOpen(true)
        break

      case 'commands':
        setTabMenu(null)
        setGoToLineOpen(false)
        setPaletteMode('commands')
        break

      case 'quick-open':
        setTabMenu(null)
        setGoToLineOpen(false)
        setPaletteMode('files')
        break

      case 'save':
        void workspace.save()
        break

      case 'search':
        setFocusMode(false)
        setActivity('search')
        setSidebarVisible(true)

        window.requestAnimationFrame(() => {
          searchInputRef.current?.focus()
        })

        break

      case 'show-libraries':
        setFocusMode(false)
        setActivity('libraries')
        setSidebarVisible(true)
        break

      case 'sidebar':
        setFocusMode(false)
        setSidebarVisible(!showSidebar)
        break

      case 'output':
        setFocusMode(false)
        setOutputVisible(!showOutput)
        break

      case 'run-file':
        handleExecutionAction({
          kind: 'run-file',
          fileId: currentFile?.id ?? null,
        })
        break

      case 'edit-run-configurations':
        setRunConfigDialog({})
        break

      case 'run-project':
        handleExecutionAction({
          kind: 'run-project',
        })
        break

      case 'stop-execution':
        handleExecutionAction({
          kind: 'stop',
        })
        break

      case 'show-output':
      case 'show-problems':
      case 'show-results':
      case 'show-runs':
        setFocusMode(false)

        setActiveBottomPanel(({
          'show-output': 'output',
          'show-problems': 'problems',
          'show-results': 'results',
          'show-runs': 'runs',
        } as const)[action])

        setOutputVisible(true)
        break

      case 'focus':
        setFocusMode(
          (previous) => !previous,
        )
        break

      case 'close-tab':
        if (currentFile) {
          closeTabs(
            activeGroup.id,
            [currentFile.id],
          )
        }

        break

      case 'next-tab':
      case 'previous-tab': {
        const next = getAdjacentTab(
          activeGroup.tabs,
          activeGroup.activeFileId,
          action === 'next-tab'
            ? 'next'
            : 'previous',
        )

        if (next) {
          openFile(next)
        }

        break
      }

      case 'go-to-line':
        if (currentFile) {
          setPaletteMode(null)
          setTabMenu(null)
          setGoToLineOpen(true)
        }

        break

      case 'reveal-file':
        if (currentFile) {
          revealFile(currentFile.id)
        }

        break

      case 'toggle-pin':
        if (currentFile) {
          togglePin(
            activeGroup.id,
            currentFile.id,
          )
        }

        break

      case 'reopen-tab':
        reopenClosedTab()
        break

      case 'close-right':
        if (currentFile) {
          bulkClose(
            activeGroup,
            'right',
            currentFile.id,
          )
        }

        break

      case 'split-right':
        splitGroup('right')
        break

      case 'split-down':
        splitGroup('down')
        break

      case 'focus-other-group':
        focusOtherGroup()
        break

      case 'move-other-group':
        if (currentFile) {
          moveToOtherGroup(
            activeGroup.id,
            currentFile.id,
          )
        }

        break

      case 'close-group':
        closeGroup(activeGroup.id)
        break

      case 'projects':
        exitStudio()
        break
    }
  }

  // ----------------------------------------
  // Command palette selection
  // ----------------------------------------

  function pickPaletteItem(id: string) {
    const mode = paletteMode

    setPaletteMode(null)

    if (mode === 'files') {
      if (fileIds.includes(id)) {
        openFile(id)
      }

      return
    }

    const command =
      availableCommands.find(
        (item) => item.id === id,
      )

    if (command) {
      executeAction(command.id)
    }
  }

  // ----------------------------------------
  // Go to Line
  // ----------------------------------------

  function submitGoToLine(
    position: EditorPosition,
  ) {
    if (!currentFile) return

    setGoToLineOpen(false)

    navigateTo(
      currentFile.id,
      position.lineNumber,
      position.column,
    )
  }

  // ----------------------------------------
  // Keyboard shortcuts
  // ----------------------------------------

  useEffect(() => {
    function keyboardShortcuts(
      event: KeyboardEvent,
    ) {
      if (
        event.isComposing ||
        event.getModifierState('AltGraph')
      ) {
        return
      }

      const action = resolveConfiguredShortcut(
        event,
        preferences.shortcuts,
      )

      const legacyAction = resolveWorkbenchShortcut(event)

      const blocked =
        shouldBlockBrowserShortcut(event) ||
        (!action && Boolean(legacyAction))

      function consumeEvent() {
        event.preventDefault()

        event.stopImmediatePropagation()
      }

      // Confirmation dialogs take priority over workbench commands.
      if (hasResearchDialog()) {
        if (action || blocked) {
          consumeEvent()
        }
        return
      }

      if (settingsOpen || runConfigDialog) {
        if (
          event.target instanceof Element &&
          event.target.closest(
            '[data-rs-shortcut-recorder="true"]',
          )
        ) {
          return
        }


        if (action || blocked) {
          consumeEvent()
        }

        return
      }

      if (
        tabMenu &&
        event.key === 'Escape'
      ) {
        consumeEvent()

        setTabMenu(null)

        return
      }

      // Avoid unrelated commands while
      // a modal or context menu is open.

      if (
        paletteMode ||
        tabMenu ||
        goToLineOpen
      ) {
        if (action === 'save') {
          consumeEvent()

          if (!event.repeat) {
            void workspace.save()
          }

          return
        }

        if (action || blocked) {
          consumeEvent()
        }

        return
      }

      // Escape exits focus mode.

      if (
        event.key === 'Escape' &&
        focusMode
      ) {
        consumeEvent()

        setFocusMode(false)

        return
      }

      // Workbench actions take precedence.

      if (action) {
        consumeEvent()

        if (!event.repeat) {
          executeAction(action)
        }

        return
      }

      // Prevent disruptive browser shortcuts
      // where the browser permits interception.

      if (blocked) {
        consumeEvent()
      }
    }

    window.addEventListener(
      'keydown',
      keyboardShortcuts,
      true,
    )

    return () => {
      window.removeEventListener(
        'keydown',
        keyboardShortcuts,
        true,
      )
    }
  })

  // ----------------------------------------
  // Context menu target
  // ----------------------------------------

  const menuGroup = groups.find(
    (group) =>
      group.id === tabMenu?.groupId,
  )

  const menuFileId =
    tabMenu?.fileId ?? undefined

  // ----------------------------------------
  // Workbench interface
  // ----------------------------------------

  return (
    <ResearchThemeContext.Provider value={preferences}>
    <div
      className="research-studio"
      data-research-theme={preferences.theme}
      data-gramm="false"
      data-gramm_editor="false"
      data-enable-grammarly="false"
    >

      {/* Application titlebar */}

      <header className="rs-titlebar">

        <button
          type="button"
          className="rs-back-button"
          onClick={exitStudio}
          title="Return to research projects"
        >
          <ArrowLeft size={16} />

          <span>Projects</span>
        </button>

        <span className="rs-title-divider" />

        <span className="rs-title">
          Research Studio
        </span>

        <span className="rs-title-end">
          {project.name}
        </span>

      </header>

      {/* Workspace toolbar */}

      <div className="rs-toolbar">

        <div className="rs-toolbar-group">

          <FolderOpen size={17} />

          <span
            className="rs-project-name"
            title={project.name}
          >
            {project.name}
          </span>

          <span className="rs-toolbar-separator" />

          <span className="rs-environment">
            Python workspace
          </span>

        </div>

        <div className="rs-toolbar-group">

          {/* Command palette */}

          <button
            type="button"
            className="rs-tool-button"
            onClick={() =>
              executeAction('commands')
            }
            title={`Command palette (${getShortcutLabel('commands', preferences.shortcuts)})`}
            aria-label="Open command palette"
          >
            <Command size={16} />

            Commands
          </button>

          <span className="rs-toolbar-separator" />

          {/* Save workspace */}

          <button
  type="button"
  className="rs-tool-button"
  onClick={() =>
    executeAction('save')
  }
  disabled={workspace.isSaving?.() ?? false}
  title={`Save workspace (${getShortcutLabel('save', preferences.shortcuts)})`}
>
  <Save size={15} />

  {workspace.isSaving?.()
    ? 'Saving...'
    : 'Save'}
</button>

          <ExecutionControls
            activePythonFileId={
              isRunnablePythonFile(currentFile)
                ? currentFile.id
                : null
            }
            settings={runSettings}
            onSelectConfiguration={selectRunConfiguration}
            onEditConfigurations={() =>
              setRunConfigDialog({})
            }
            onAction={handleExecutionAction}
          />

          <span className="rs-toolbar-separator" />

          {/* Split editor right */}

          <button
            type="button"
            className={`rs-icon-button ${
              split &&
              editorGroups.direction === 'right'
                ? 'rs-selected'
                : ''
            }`}
            title="Split editor right"
            aria-label="Split editor right"
            aria-pressed={
              split &&
              editorGroups.direction === 'right'
            }
            onClick={() =>
              splitGroup('right')
            }
          >
            <Columns2 size={18} />
          </button>

          {/* Split editor down */}

          <button
            type="button"
            className={`rs-icon-button ${
              split &&
              editorGroups.direction === 'down'
                ? 'rs-selected'
                : ''
            }`}
            title="Split editor down"
            aria-label="Split editor down"
            aria-pressed={
              split &&
              editorGroups.direction === 'down'
            }
            onClick={() =>
              splitGroup('down')
            }
          >
            <Rows2 size={18} />
          </button>

          <span className="rs-toolbar-separator" />

          {/* Focus mode */}

          <button
            type="button"
            className={`rs-tool-button ${
              focusMode
                ? 'rs-selected'
                : ''
            }`}
            onClick={() =>
              executeAction('focus')
            }
            title={`Toggle focus mode (${getShortcutLabel('focus', preferences.shortcuts)})`}
            aria-pressed={focusMode}
          >
            {focusMode
              ? <Minimize2 size={16} />
              : <Maximize2 size={16} />}

            <span className="rs-focus-label">
              {focusMode
                ? 'Exit focus'
                : 'Focus'}
            </span>
          </button>

          {/* Toggle sidebar */}

          <button
            type="button"
            className={`rs-icon-button ${
              showSidebar
                ? 'rs-selected'
                : ''
            }`}
            onClick={() =>
              executeAction('sidebar')
            }
            title={`Toggle sidebar (${getShortcutLabel('sidebar', preferences.shortcuts)})`}
            aria-label="Toggle sidebar"
            aria-pressed={showSidebar}
          >
            <PanelLeft size={18} />
          </button>

          {/* Toggle bottom panel */}

          <button
            type="button"
            className={`rs-icon-button ${
              showOutput
                ? 'rs-selected'
                : ''
            }`}
            onClick={() =>
              executeAction('output')
            }
            title={`Toggle bottom panel (${getShortcutLabel('output', preferences.shortcuts)})`}
            aria-label="Toggle bottom panel"
            aria-pressed={showOutput}
          >
            <PanelBottom size={18} />
          </button>

        </div>
      </div>

      {/* Main workbench */}

      <main className="rs-workbench">

        {/* Far-left activity bar */}

        {!focusMode && (
          <nav
            className="rs-activity-bar"
            aria-label="Research tools"
          >

            {/* Explorer */}

            <button
              type="button"
              className={`rs-activity-button ${
                activity === 'explorer' &&
                showSidebar
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                selectActivity('explorer')
              }
              title="Explorer"
              aria-label="Explorer"
              aria-pressed={
                activity === 'explorer' &&
                showSidebar
              }
            >
              <Files
                size={23}
                strokeWidth={1.5}
              />
            </button>

            {/* Workspace search */}

            <button
              type="button"
              className={`rs-activity-button ${
                activity === 'search' &&
                showSidebar
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                selectActivity('search')
              }
              title={`Search workspace (${getShortcutLabel('search', preferences.shortcuts)})`}
              aria-label="Search workspace"
              aria-pressed={
                activity === 'search' &&
                showSidebar
              }
            >
              <Search
                size={23}
                strokeWidth={1.5}
              />
            </button>

            <button
              type="button"
              className={`rs-activity-button ${
                activity === 'libraries' && showSidebar
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                selectActivity('libraries')
              }
              title={`Library Manager (${getShortcutLabel('show-libraries', preferences.shortcuts)})`}
              aria-label="Library Manager"
              aria-pressed={
                activity === 'libraries' &&
                showSidebar
              }
            >
              <Package
                size={23}
                strokeWidth={1.5}
              />
            </button>

            <button
              type="button"
              className="rs-activity-button rs-settings-activity"
              title="Settings"
              aria-label="Open settings"
              onClick={() => executeAction('settings')}
            >
              <SettingsIcon size={23} strokeWidth={1.5} />
            </button>
          </nav>
        )}

        {/* Research tools sidebar */}

        <AnimatedPanel
          open={showSidebar}
          axis="horizontal"
          size={sidebarWidth}
        >
            <aside
              ref={explorerRef}
              className="rs-explorer"
              style={{
                width: sidebarWidth,

                flexBasis: sidebarWidth,
              }}
            >
              {activity === 'explorer' ? (

                <WorkspaceExplorer
                  projectName={project.name}
                  workspace={workspace}
                  activeFileId={
                    activeGroup.activeFileId
                  }
                  expanded={expanded}
                  setExpanded={setExpanded}
                  rootExpanded={rootExpanded}
                  setRootExpanded={setRootExpanded}
                  onOpen={(id) =>
                    openFile(id)
                  }
                  onDelete={deleteNode}
                  onCreateRunConfiguration={(id) =>
                    setRunConfigDialog({ fileId: id })
                  }
                  onEditRunConfigurations={() =>
                    setRunConfigDialog({})
                  }
                  onRunFile={(id) =>
                    handleExecutionAction({
                      kind: 'run-file',
                      fileId: id,
                    })
                  }
                />

              ) : activity === 'libraries' ? (
                <LibraryManager
                  nodes={workspace.nodes}
                  onOpenFile={(id) =>
                    openFile(id)
                  }
                />
              ) : (
                <>
                  <div className="rs-panel-heading">
                    Search
                  </div>

                  <div className="rs-search-panel">

                    <div className="rs-search-input">

                      <Search size={15} />

                      <input
                        ref={searchInputRef}
                        type="text"
                        value={searchQuery}
                        onChange={(event) =>
                          setSearchQuery(
                            event.currentTarget.value,
                          )
                        }
                        placeholder="Search in files"
                        aria-label="Search in files"
                        spellCheck={false}
                        autoComplete="off"
                        autoCorrect="off"
                        autoCapitalize="none"
                        data-gramm="false"
                        data-gramm_editor="false"
                        data-enable-grammarly="false"
                      />

                      {searchQuery && (
                        <button
                          type="button"
                          aria-label="Clear search"
                          onClick={() => {
                            setSearchQuery('')

                            searchInputRef.current
                              ?.focus()
                          }}
                        >
                          <X size={14} />
                        </button>
                      )}

                    </div>

                    <p className="rs-search-message">
                      {query
                        ? `${searchResults.length} matching ${
                            searchResults.length === 1
                              ? 'file'
                              : 'files'
                          }`
                        : 'Search filenames and source code.'}
                    </p>

                    {/* Workspace search results */}

                    {searchResults.map((result) => (
                      <div
                        key={result.file.id}
                        className="rs-search-result"
                      >

                        <button
                          type="button"
                          className="rs-search-file"
                          title={result.path}
                          onClick={() =>
                            openFile(result.file.id)
                          }
                        >
                          <WorkspaceFileIcon
                            name={result.file.name}
                          />

                          <span>
                            {result.path}
                          </span>

                          <span className="rs-search-count">
                            {result.lines.length}
                          </span>
                        </button>

                        {/* Individual matching lines */}

                        {result.lines.map((line) => (
                          <button
                            type="button"
                            className="rs-search-line"
                            key={line.number}
                            title={`${result.path}:${line.number}:${line.column}`}
                            onClick={() =>
                              navigateTo(
                                result.file.id,
                                line.number,
                                line.column,
                              )
                            }
                          >
                            <span className="rs-line-number">
                              {line.number}
                            </span>

                            <span className="rs-line-text">
                              {line.text.trim()}
                            </span>
                          </button>
                        ))}

                      </div>
                    ))}

                  </div>
                </>
              )}

            </aside>
        </AnimatedPanel>

        {/* Sidebar resize handle */}
        {showSidebar && (
            <ResizeHandle
              axis="horizontal"
              label="Resize research sidebar"
              value={sidebarWidth}
              min={170}
              max={480}
              onResize={setSidebarWidth}
            />
        )}

        {/* Main editor area */}

        <section className="rs-editor-area">

          {/* Independent editor groups.
              Render each group exactly once.
              Stable fragment keys preserve
              the surviving editor identity. */}

          <div
            className={[
              'rs-editor-groups',
              `rs-editor-groups-${editorGroups.direction}`,
            ].join(' ')}
          >
            {groups.map((group, index) => (
              <Fragment key={group.id}>

                {/* Resizable split separator */}

                {index > 0 && (
                  <GroupDivider
                    key="divider"
                    direction={
                      editorGroups.direction
                    }
                    ratio={
                      editorGroups.ratio
                    }
                    onResize={(ratio) =>
                      setEditorGroups((previous) => ({
                        ...previous,
                        ratio,
                      }))
                    }
                  />
                )}

                {/* Individual editor group */}

                <EditorGroupPane
                  key="pane"

                  group={group}

                  groupNumber={index + 1}

                  active={
                    activeGroup.id === group.id
                  }

                  split={split}

                  weight={
                    !split
                      ? 100
                      : index === 0
                        ? editorGroups.ratio
                        : 100 - editorGroups.ratio
                  }

                  ownerId={layoutOwnerId}

                  projectId={project.id}

                  projectName={project.name}

                  nodes={workspace.nodes}

                  dirtyIds={workspace.dirtyIds}
                  onRunFile={(id) =>
                    handleExecutionAction({
                      kind: 'run-file',
                      fileId: id,
                    })
                  }

                  drag={drag}

                  navigation={
                    navigation?.groupId === group.id
                      ? navigation
                      : null
                  }

                  onActivate={() =>
                    activateGroup(group.id)
                  }

                  onOpen={(id) =>
                    openFile(id, group.id)
                  }

                  onClose={(id) =>
                    closeTabs(group.id, [id])
                  }

                  onCloseGroup={() =>
                    closeGroup(group.id)
                  }

                  onMenu={(menu) => {
                    setPaletteMode(null)

                    setGoToLineOpen(false)

                    setTabMenu(menu)
                  }}

                  onDragStart={(source) => {
                    setTabMenu(null)

                    setDrag(source)
                  }}

                  onDragEnd={() =>
                    setDrag(null)
                  }

                  onDropTab={(
                    source,
                    target,
                    side,
                  ) =>
                    moveTab(
                      source,
                      group.id,
                      target,
                      side,
                    )
                  }

                  onChange={
                    workspace.updateFile
                  }

                  onCursorChange={(cursor) =>
                    updateCursor(
                      group.id,
                      cursor,
                    )
                  }

                  onNavigationHandled={
                    handleNavigationHandled
                  }

                  onRegisterFocus={(focus) =>
                    registerFocus(
                      group.id,
                      focus,
                    )
                  }

                  onShowExplorer={
                    showExplorer
                  }

                  onQuickOpen={() => {
                    activateGroup(group.id)

                    setPaletteMode('files')
                  }}
                />

              </Fragment>
            ))}
          </div>

          {/* Shared output panel */}

          {showOutput && (
              <ResizeHandle
                axis="vertical"
                label="Resize bottom panel"
                value={outputHeight}
                min={100}
                max={440}
                onResize={setOutputHeight}
              />
          )}

          <AnimatedPanel
            open={showOutput}
            axis="vertical"
            size={outputHeight}
          >
            <ExecutionBottomPanel
              activePanel={activeBottomPanel}
              height={outputHeight}
              projectName={project.name}
              saveError={workspace.saveError}
              executionNotice={executionNotice}
              onSelect={setActiveBottomPanel}
              onClose={() => setOutputVisible(false)}
            />
          </AnimatedPanel>

        </section>

      </main>

      {/* Statusbar follows the active group */}

      <footer className="rs-statusbar">

        <div className="rs-status-group">

          <span className="rs-status-dot" />

          {/* Workspace file count */}

          <span>
            {files.length}{' '}
            {files.length === 1
              ? 'file'
              : 'files'}
          </span>

          {/* Workspace save status */}

          <span
            className={`rs-save-status ${
              workspace.saveError
                ? 'rs-save-error'
                : ''
            }`}
            title={workspace.status}
            role="status"
          >
            {workspace.status}
          </span>

          {/* Session persistence errors */}

          {(
            sessionSaveFailed ||
            groupSaveFailed
          ) && (
            <span
              className="rs-save-error"
              role="status"
              title="The workbench layout could not be saved."
            >
              Session not saved
            </span>
          )}

          {/* Focus mode status */}

          {focusMode && (
            <span className="rs-focus-status">
              Focus mode · Esc to exit
            </span>
          )}

        </div>

        <div className="rs-status-group">

          {/* Active editor group */}

          {split && (
            <span className="rs-group-number">
              Group {
                groups.findIndex(
                  (group) =>
                    group.id === activeGroup.id,
                ) + 1
              }
            </span>
          )}

          {/* Live cursor position */}

          {currentFile && (
            <button
              type="button"
              className="rs-cursor-position"
              title={`Go to Line (${getShortcutLabel('go-to-line', preferences.shortcuts)})`}
              onClick={() =>
                executeAction('go-to-line')
              }
            >
              {displayedCursor
                ? `Ln ${displayedCursor.lineNumber}, Col ${displayedCursor.column}`
                : 'Ln —, Col —'}
            </button>
          )}

          {/* Editor metadata */}

          {(
  storage === 'server'
  || !preferences.files.enabled
) && (
  <span
    className="rs-focus-status"
    title={
      storage === 'server'
        ? 'Server autosave is not yet integrated'
        : 'Automatic workspace saving is disabled'
    }
  >
    {storage === 'server'
      ? 'Manual server saves'
      : 'Autosave off'}
  </span>
)}

{storage === 'server' && (
  <span
    className="rs-focus-status"
    title="Server run configurations are temporarily session-only"
  >
    Run configs: session only
  </span>
)}

          <span>
            {preferences.editor.insertSpaces
              ? `Spaces: ${preferences.editor.tabSize}`
              : `Tab Size: ${preferences.editor.tabSize}`}
          </span>

          <span
            className="rs-runtime-status"
            title={unavailableEnvironment.detail}
          >
            <CircleDashed
              size={12}
              aria-hidden="true"
            />

            {unavailableEnvironment.label}
          </span>

          <span>UTF-8</span>

          <span>
            {currentFile?.name
              .toLowerCase()
              .endsWith('.py')
              ? 'Python'
              : currentFile?.name
                  .toLowerCase()
                  .endsWith('.md')
                ? 'Markdown'
                : 'Text'}
          </span>

        </div>

      </footer>

      {/* Group-specific editor context menu */}

      {tabMenu &&
        menuGroup &&
        !paletteMode &&
        !goToLineOpen && (
          <EditorTabMenu
            key={`${tabMenu.groupId}:${tabMenu.x}:${tabMenu.y}:${tabMenu.fileId}`}

            position={tabMenu}

            isPinned={
              Boolean(
                menuFileId &&
                menuGroup.meta.pinnedIds
                  .includes(menuFileId),
              )
            }

            canReopen={
              Boolean(
                getReopenCandidate(
                  menuGroup.meta,
                  fileIds,
                  menuGroup.tabs,
                ),
              )
            }

            canCloseOthers={
              getClosableTabs(
                menuGroup.tabs,
                menuGroup.meta.pinnedIds,
                'others',
                menuFileId,
              ).length > 0
            }

            canCloseRight={
              getClosableTabs(
                menuGroup.tabs,
                menuGroup.meta.pinnedIds,
                'right',
                menuFileId,
              ).length > 0
            }

            canCloseAll={
              getClosableTabs(
                menuGroup.tabs,
                menuGroup.meta.pinnedIds,
                'all',
              ).length > 0
            }

            hasSplit={split}

            onCreate={
              createFileFromMenu
            }

            onTogglePin={() => {
              if (menuFileId) {
                togglePin(
                  menuGroup.id,
                  menuFileId,
                )
              }
            }}

            onReveal={() => {
              if (menuFileId) {
                revealFile(
                  menuFileId,
                  menuGroup.id,
                )
              }
            }}

            onReopen={() =>
              reopenClosedTab(menuGroup)
            }

            onClose={() => {
              if (menuFileId) {
                closeTabs(
                  menuGroup.id,
                  [menuFileId],
                )
              }
            }}

            onCloseOthers={() =>
              bulkClose(
                menuGroup,
                'others',
                menuFileId,
              )
            }

            onCloseRight={() =>
              bulkClose(
                menuGroup,
                'right',
                menuFileId,
              )
            }

            onCloseAll={() =>
              bulkClose(
                menuGroup,
                'all',
              )
            }

            onSplitRight={() =>
              splitGroup(
                'right',
                menuGroup.id,
                menuFileId,
              )
            }

            onSplitDown={() =>
              splitGroup(
                'down',
                menuGroup.id,
                menuFileId,
              )
            }

            onMoveOtherGroup={() => {
              if (menuFileId) {
                moveToOtherGroup(
                  menuGroup.id,
                  menuFileId,
                )
              }
            }}

            onCloseGroup={() =>
              closeGroup(menuGroup.id)
            }

            onSave={() => {
              void workspace.save()
            }}

            onDismiss={() =>
              setTabMenu(null)
            }
          />
        )}

      {/* Command palette and quick file opening */}

      {paletteMode && (
        <CommandPalette
          key={paletteMode}

          mode={paletteMode}

          items={
            paletteMode === 'commands'
              ? availableCommands
              : quickOpenFiles
          }

          onPick={
            pickPaletteItem
          }

          onDismiss={() =>
            setPaletteMode(null)
          }
        />
      )}

      {/* Go to Line dialog */}

      {goToLineOpen &&
        currentFile && (
          <GoToLineDialog
            key={`${activeGroup.id}:${currentFile.id}`}

            filename={
              currentFile.name
            }

            lineCount={
              lineCount
            }

            currentLine={
              displayedCursor?.lineNumber ?? 1
            }

            onNavigate={
              submitGoToLine
            }

            onDismiss={() =>
              setGoToLineOpen(false)
            }
          />
        )}


      {runConfigDialog && (
        <RunConfigurationsDialog
          settings={runSettings}
          nodes={workspace.nodes}
          initialFileId={runConfigDialog.fileId}
          onSave={saveRunSettings}
          onDismiss={() =>
            setRunConfigDialog(null)
          }
        />
      )}

      {settingsOpen && (
        <ResearchSettingsDialog
          preferences={preferences}
          saveFailed={preferencesSaveFailed}
          onThemeChange={setTheme}
          onEditorChange={setEditorPreferences}
          onResetEditor={resetEditorPreferences}
          onShortcutChange={setShortcut}
          onResetShortcuts={resetShortcuts}
          onFilesChange={setFilesPreferences}
          onImportPreferences={replacePreferences}
          onResetAll={resetAllPreferences}
          onDismiss={() => setSettingsOpen(false)}
        />
      )}

    </div>
    </ResearchThemeContext.Provider>
  )
}
