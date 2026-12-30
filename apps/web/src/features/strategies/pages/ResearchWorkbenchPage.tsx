import { RunMarketDatasets } from '../components/workbench/RunMarketDatasets'
import { prepareMarketRun } from '../../market-data/marketSdk'
import type { MarketPlan } from '../../market-data/marketSdk'
import type { MarketRunDataset } from '../api/researchExecutionContracts'
import {
  resolveConfiguredShortcut,
  getShortcutLabel,
  isConfigurableAction,
} from '../types/shortcutPreferences'
import {
  ResearchRevisionHistoryDialog,
} from '../components/projects/ResearchRevisionHistoryDialog'
import type {
  ResearchRevisionRestoration,
} from '../components/projects/ResearchRevisionRestoreControls'
import {
  useServerRunConfigurations,
} from '../hooks/useServerRunConfigurations'

import type {
  ServerRunConfigurations,
} from '../hooks/useServerRunConfigurations'

import {
  ServerRunConfigurationsDialog,
} from '../components/workbench/ServerRunConfigurationsDialog'
import {
  createExecutionResultTarget,
  createHistoricalExecutionResultTarget,
} from '../types/executionResult'


import {
  Fragment,
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
} from 'react'

import {
  ArrowLeft,
  Columns2,
  Command,
  CircleDashed,
  GitMerge,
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
  Settings as SettingsIcon,
  History,
} from 'lucide-react'

import {
  hasResearchDialog,
  requestResearchDecision,
} from '../components/feedback/researchDialogs'

import {
  registerResearchLeaveGuard,
  requestResearchLeave,
} from '../types/researchNavigation'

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
import type { WorkbenchActivity } from '../types/libraryManager'
import {
  isRunnablePythonFile,
} from '../types/executionActions'

import { ExecutionControls } from '../components/workbench/ExecutionControls'
import { RunConfigurationsDialog } from '../components/workbench/RunConfigurationsDialog'
import { normalizeRunSettings } from '../types/runConfigurations'
import type { ProjectExecutionSettings } from '../types/runConfigurations'
import { saveProjectRunSettings } from '../types/projects'

import {
  resolveServerExecutionTarget,
} from '../types/serverExecutionTarget'
import {
  createExecutionSubmissionController,
  describeExecutionSubmission,
  executionSubmissionBlockReason,
  isAdmissionUnresolved,
  getExecutionSubmissionIdentity,
  isExecutionAwaitingSettlement,
} from '../types/executionSubmission'
import type {
  ExecutionSubmissionController,
} from '../types/executionSubmission'

import { useExecutionObservation } from '../hooks/useExecutionObservation'
import {
  describeExecutionObservation,
  getExecutionObservationIdentity,
} from '../types/executionObservation'
import { useExecutionRecovery } from '../hooks/useExecutionRecovery'
import { ExecutionRecoveryPanel } from '../components/workbench/ExecutionRecoveryPanel'
import {
  researchExecutionApi,
} from '../api/researchExecutionApi'

import {
  createExecutionCancellationController,
  describeExecutionCancellation,
  executionCancellationBlockReason,
} from '../types/executionCancellation'

import type {
  ExecutionCancellationTarget,
} from '../types/executionCancellation'

import type { ExecutionAction } from '../types/executionActions'

import { ExecutionBottomPanel } from '../components/workbench/ExecutionBottomPanel'
import { ResizeHandle } from '../components/workbench/ResizeHandle'
import { AnimatedPanel } from '../components/feedback/AnimatedPanel'

import { useEditorGroups } from '../hooks/useEditorGroups'
import { useWorkbenchSession } from '../hooks/useWorkbenchSession'
import { useResearchWorkspace } from '../hooks/useResearchWorkspace'
import type { ResearchWorkspace } from '../hooks/useResearchWorkspace'

import { useResearchDraftRecovery } from '../hooks/useResearchDraftRecovery'
import type { ResearchDraftRecovery } from '../hooks/useResearchDraftRecovery'

import {
  ResearchDraftRecoveryPanel,
} from '../components/projects/ResearchDraftRecoveryPanel'

import {
  useLiveWorkspaceReconciliation,
} from '../hooks/useLiveWorkspaceReconciliation'

import type {
  LiveWorkspaceReconciliation,
} from '../hooks/useLiveWorkspaceReconciliation'

import {
  LiveResearchReconciliationDialog,
} from '../components/projects/LiveResearchReconciliationDialog'

import { useServerResearchWorkspace } from '../hooks/useServerResearchWorkspace'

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

import type { ResearchProject } from '../types/projects'

import { useResearchPreferences } from '../hooks/useResearchPreferences'
import { ResearchThemeContext } from '../components/settings/ResearchThemeContext'
import { ResearchSettingsDialog } from '../components/settings/ResearchSettingsDialog'

import { useServerAutosave } from '../hooks/useServerAutosave'
import './research-studio.css'
import './research-identity.css'
import '../components/workbench/advanced-editor.css'
import '../components/groups/editor-groups.css'
import '../components/settings/research-themes.css'

// ============================================================
// 1. Workbench contracts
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

  draftRecovery?: ResearchDraftRecovery

  liveConflict?: LiveWorkspaceReconciliation
  revisionRestoration?: ResearchRevisionRestoration
  serverRunConfigurations?: ServerRunConfigurations
  serverExecutionSubmission?: ExecutionSubmissionController

  onExit: () => void
}

type GroupNavigation = EditorNavigation & {
  groupId: GroupId
}

// ============================================================
// 2. Local workbench entry point
// ============================================================

export default function ResearchWorkbenchPage({
  ownerId,
  project,
  onExit,
}: Props) {
  const preferencesState =
    useResearchPreferences(ownerId)

  const { preferences } = preferencesState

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
// 3. Server workbench entry point
// ============================================================

export function ServerResearchWorkbenchPage({
  ownerId,
  projectId,
  onExit,
}: ServerWorkbenchProps) {
  const preferencesState =
    useResearchPreferences(ownerId)

  const { preferences } = preferencesState

  const [, setLeavePromptOpen] =
    useState(false)

  const server =
    useServerResearchWorkspace(projectId)
  const [serverExecutionSubmission] = useState(
    () => createExecutionSubmissionController(),
  )
  const serverRunConfigurations =
  useServerRunConfigurations(
    projectId,
    server,
  )

  const recovery =
    useResearchDraftRecovery(
      ownerId,
      projectId,
      server,
    )

  const liveConflict =
    useLiveWorkspaceReconciliation(
      ownerId,
      server,
    )

  const getSnapshot = server.getSnapshot
  const getConfigurationSnapshot =
  serverRunConfigurations.getSnapshot

  // Protect unsaved changes, pending mutations and unresolved admission.
  useEffect(() => {
    function beforeUnload(event: BeforeUnloadEvent) {
      const workspacePending = hasServerWorkspacePendingChanges(getSnapshot())
      const configurationPending = getConfigurationSnapshot().status === 'mutating'
      const admissionPending = isAdmissionUnresolved(serverExecutionSubmission.getSnapshot())
      if (!workspacePending && !configurationPending && !admissionPending) return
      event.preventDefault()
      event.returnValue = ''
    }
    window.addEventListener('beforeunload', beforeUnload)
    return () => window.removeEventListener('beforeunload', beforeUnload)
  }, [getSnapshot, getConfigurationSnapshot, serverExecutionSubmission])

  // Wait for the authoritative server workspace.

  if (server.baseline === null) {
    return (
      <ResearchThemeContext.Provider value={preferences}>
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

  // Resolve recovery before mounting Monaco.

  if (recovery.phase !== 'ready') {
    return (
      <ResearchThemeContext.Provider value={preferences}>
        <div data-research-theme={preferences.theme}>
          <ResearchDraftRecoveryPanel
            projectName={server.baseline.project.name}
            revisionNumber={
              server.baseline.revision?.revisionNumber ?? 0
            }
            recovery={recovery}
            onExit={onExit}
          />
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
  draftRecovery={recovery}
  liveConflict={liveConflict}
  revisionRestoration={server}
  serverRunConfigurations={serverRunConfigurations}
  serverExecutionSubmission={serverExecutionSubmission}
  onExit={onExit}
/>


  )
}

// ============================================================
// 4. Shared Research Workbench
// ============================================================
function SharedResearchWorkbench({
  ownerId,
  project,
  storage,
  workspace,
  preferencesState,
  setLeavePromptOpen,
  draftRecovery,
  liveConflict,
  revisionRestoration,
  serverRunConfigurations,
  serverExecutionSubmission,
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
  const [historyOpen, setHistoryOpen] =
    useState(false)
  const [analysisMode, setAnalysisMode] = useState(false)
  const [leavingWorkspace, setLeavingWorkspace] = useState(false)

  const layoutOwnerId =
    storage === 'server'
      ? serverWorkbenchLayoutOwnerId(ownerId)
      : ownerId

  const files =
    workspace.nodes.filter(isFile)

  const fileIds =
    files.map((file) => file.id)

  // ==========================================================
  // 5. Persistent workbench layout
  // ==========================================================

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
      (group) => group.id === editorGroups.activeGroupId,
    ) ?? groups[0]

  const split = groups.length === 2

  const currentFile = files.find(
    (file) => file.id === activeGroup.activeFileId,
  )

  // ==========================================================
  // 6. Temporary interface state
  // ==========================================================

  const [executionNotice, setExecutionNotice] =
    useState('')

  const [fallbackExecutionSubmission] = useState(
    () => createExecutionSubmissionController(),
  )
  const submissionController = serverExecutionSubmission ?? fallbackExecutionSubmission
  const submissionState = useSyncExternalStore(
    submissionController.subscribe,
    submissionController.getSnapshot,
    submissionController.getSnapshot,
  )
  const { state: observation, retry: retryObservation } = useExecutionObservation(
    submissionController, submissionState,
  )
  const recoveryProjectId = storage === 'server'
    ? project.id
    : null

  const executionRecovery = useExecutionRecovery(
    recoveryProjectId,
    submissionController,
  )

  const [cancellationController] = useState(
    () => createExecutionCancellationController(
      researchExecutionApi,
    ),
  )

  const cancellationState = useSyncExternalStore(
    cancellationController.subscribe,
    cancellationController.getSnapshot,
    cancellationController.getSnapshot,
  )

  const currentExecutionIdentity =
    getExecutionSubmissionIdentity(submissionState)

  const cancellationExecutionId = storage === 'server'
    ? currentExecutionIdentity?.executionId ?? null
    : null

  const cancellationTarget: ExecutionCancellationTarget | null =
    cancellationExecutionId !== null
    && isExecutionAwaitingSettlement(submissionState)
      ? {
          executionId: cancellationExecutionId,
          status: observation.status?.executionId === cancellationExecutionId
            ? observation.status
            : submissionState.phase === 'recovered'
              ? submissionState.recoveryTarget.status
              : null,
        }
      : null

  const cancellationBlockedReason =
    executionCancellationBlockReason(
      cancellationTarget,
      cancellationState,
    )

  const retryCancellation =
    cancellationState.phase === 'uncertain'
    && cancellationState.executionId === cancellationTarget?.executionId
    && cancellationBlockedReason === null

  const cancellationNotice =
    describeExecutionCancellation(
      cancellationState,
      cancellationExecutionId,
      observation.status,
    )

  const resultTarget = useMemo(() => {
    if (storage !== 'server') return null

    if (
      submissionState.phase === 'settled'
      && submissionState.status.executionId === submissionState.receipt.executionId
    ) {
      return createExecutionResultTarget(
        submissionState.status,
        submissionState.intent.target,
      )
    }

    if (
      submissionState.phase === 'recovered-settled'
      && submissionState.status.executionId
        === submissionState.recoveryTarget.status.executionId
    ) {
      return createHistoricalExecutionResultTarget(
        submissionState.status,
        submissionState.recoveryTarget,
      )
    }

    return null
  }, [storage, submissionState])

  const refreshedExecutionRef = useRef<string | null>(null)
  const [runRefreshNotice, setRunRefreshNotice] = useState('')
  const settledSuccess = (submissionState.phase === 'settled' || submissionState.phase === 'recovered-settled')
    && submissionState.status.state === 'SUCCEEDED' ? submissionState.status.executionId : null
  const refreshAfterRun = revisionRestoration?.refreshAfterRun
  const workspaceRefreshStatus = revisionRestoration?.getSnapshot().status
  useEffect(() => {
    if (!settledSuccess || !refreshAfterRun || workspaceRefreshStatus !== 'ready' ||
        refreshedExecutionRef.current === settledSuccess) return
    refreshedExecutionRef.current = settledSuccess
    setRunRefreshNotice('')
    void refreshAfterRun().then(ok => {
      if (!ok) setRunRefreshNotice('Run complete. Check workspace revision or reload after reconciling unsaved edits.')
    })
  }, [settledSuccess, refreshAfterRun, workspaceRefreshStatus])

  const recoveredExecutionId =
    submissionState.phase === 'recovered'
    || submissionState.phase === 'recovered-settled'
      ? submissionState.recoveryTarget.status.executionId
      : null

 const [localRunSettings, setLocalRunSettings] =
  useState<ProjectExecutionSettings>(
    () =>
      storage === 'local'
        ? normalizeRunSettings(
            project.executionSettings,
            workspace.nodes,
          )
        : {
            activeConfigurationId: null,
            configurations: [],
          },
  )

const runSettings: ProjectExecutionSettings =
  storage === 'server'
    ? (
        serverRunConfigurations?.settings
        ?? {
          activeConfigurationId: null,
          configurations: [],
        }
      )
    : localRunSettings

const serverWorkspaceState =
  revisionRestoration?.getSnapshot()

const committedNodes =
  serverWorkspaceState?.baseline?.nodes ?? []

const [marketSelection,setMarketSelection]=useState<MarketRunDataset[]>([])
const [marketPlan,setMarketPlan]=useState<MarketPlan|null>(null)
const [marketPreparing,setMarketPreparing]=useState(false)
const marketPreparation=useRef<AbortController|null>(null)
useEffect(()=>{
  setMarketSelection([]);setMarketPlan(null);setMarketPreparing(false)
  return()=>{marketPreparation.current?.abort();marketPreparation.current=null}
},[project.id])
const toolbarExecutionAction: ExecutionAction = runSettings.activeConfigurationId === null
  ? { kind: 'run-file', fileId: currentFile?.id ?? null }
  : { kind: 'run-project' }
const toolbarExecutionTarget = resolveServerExecutionTarget({
  storage,
  projectId: project.id,
  action: toolbarExecutionAction,
  workspace: serverWorkspaceState,
  configurations: serverRunConfigurations?.getSnapshot(),
})
const executionBlockedReason = (marketPreparing ? "Preparing market dataset before execution." : null) ?? executionSubmissionBlockReason(submissionState)
  ?? executionRecovery.getRunBlockReason(recoveryProjectId)
  ?? (toolbarExecutionTarget.ok ? null : toolbarExecutionTarget.reason)

const unavailableConfigurationIds =
  new Set(
    serverRunConfigurations?.catalog?.items
      .filter(
        (item) =>
          !item.entryPoint.isAvailable,
      )
      .map(
        (item) =>
          item.configuration.id,
      )
    ?? [],
  )

  const [runConfigDialog, setRunConfigDialog] =
    useState<{ fileId?: string } | null>(null)

  const initialRunSettingsSaved =
    useRef(false)

  const [focusMode, setFocusMode] =
    useState(false)

  useEffect(() => {
    if (recoveredExecutionId === null) return

    setFocusMode(false)
    setActiveBottomPanel('output')
    setOutputVisible(true)
  }, [
    recoveredExecutionId,
    setActiveBottomPanel,
    setOutputVisible,
  ])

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

  const [cursors, setCursors] =
    useState<Partial<Record<GroupId, EditorCursor>>>({})

  const [drag, setDrag] =
    useState<TabDrag | null>(null)

  const [revealRequest, setRevealRequest] =
    useState<{ id: string } | null>(null)

  const searchInputRef =
    useRef<HTMLInputElement>(null)

  const explorerRef =
    useRef<HTMLElement>(null)

  const editorFocus =
    useRef<Partial<Record<GroupId, () => void>>>({})

  const pendingFocus =
    useRef<GroupId | null>(null)

  // ==========================================================
  // 7. Derived workbench state
  // ==========================================================

  const showSidebar = sidebarVisible && !focusMode && !analysisMode
  const showOutput = analysisMode || (outputVisible && !focusMode)

  useServerAutosave(
    revisionRestoration?.getSnapshot,
    revisionRestoration?.subscribe,
    workspace.save,
    preferences.files,
    storage !== 'server' || leavingWorkspace || historyOpen || settingsOpen
      || Boolean(runConfigDialog) || Boolean(liveConflict?.isOpen()),
  )

  function selectAnalysisMode(enabled: boolean) {
    setAnalysisMode(enabled)
    setFocusMode(false)
    if (enabled) {
      setOutputVisible(true)
      setActiveBottomPanel('results')
    }
  }

  useEffect(() => {
    if (!showSidebar || activity !== 'search') {
      return
    }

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
    currentFile?.content.split(/\r\n|\r|\n/).length ?? 1

  const reopenCandidate =
    getReopenCandidate(
      activeGroup.meta,
      fileIds,
      activeGroup.tabs,
    )

  // ==========================================================
  // 8. Editor group focus management
  // ==========================================================

  function activateGroup(groupId: GroupId) {
    if (
      pendingFocus.current &&
      pendingFocus.current !== groupId
    ) {
      pendingFocus.current = null
    }

    setEditorGroups((previous) =>
      activateEditorGroup(previous, groupId),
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

  function requestGroupFocus(groupId: GroupId) {
    pendingFocus.current = groupId
  }

  // ==========================================================
  // 9. File opening and precise navigation
  // ==========================================================

  function openFile(
    id: string,
    groupId = activeGroup.id,
  ) {
    setNavigation(null)

    setEditorGroups((previous) =>
      openGroupFile(previous, groupId, id),
    )
  }

  function navigateTo(
    id: string,
    lineNumber: number,
    column = 1,
    groupId = activeGroup.id,
  ) {
    if (!files.some((file) => file.id === id)) {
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

  const handleNavigationHandled = useCallback(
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

  // ==========================================================
  // 10. Split editor operations
  // ==========================================================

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

  function closeGroup(groupId: GroupId) {
    const survivor = groups.find(
      (group) => group.id !== groupId,
    )

    if (!survivor) return

    setNavigation(null)
    setTabMenu(null)
    setDrag(null)

    setEditorGroups((previous) =>
      mergeEditorGroup(previous, groupId),
    )

    requestGroupFocus(survivor.id)
  }

  function focusOtherGroup() {
    const other = groups.find(
      (group) => group.id !== activeGroup.id,
    )

    if (!other) return

    activateGroup(other.id)

    requestGroupFocus(other.id)
  }

  // ==========================================================
  // 11. Drag-and-drop editor tabs
  // ==========================================================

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

    if (source.groupId !== targetGroupId) {
      setNavigation(null)

      requestGroupFocus(targetGroupId)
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

  // ==========================================================
  // 12. Editor tab management
  // ==========================================================

  function closeTabs(
    groupId: GroupId,
    ids: string[],
  ) {
    setEditorGroups((previous) =>
      closeGroupTabs(previous, groupId, ids),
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
      openFile(referenceId, group.id)
    }
  }

  function togglePin(
    groupId: GroupId,
    fileId: string,
  ) {
    setEditorGroups((previous) =>
      pinGroupTab(previous, groupId, fileId),
    )
  }

  function reopenClosedTab(group = activeGroup) {
    const candidate =
      getReopenCandidate(
        group.meta,
        fileIds,
        group.tabs,
      )

    if (candidate) {
      openFile(candidate, group.id)
    }
  }

  // ==========================================================
  // 13. Explorer operations
  // ==========================================================

  function showExplorer() {
    setAnalysisMode(false)
    setFocusMode(false)
    setActivity('explorer')
    setSidebarVisible(true)
  }

  function selectActivity(next: WorkbenchActivity) {
    setAnalysisMode(false)
    setFocusMode(false)
    setTabMenu(null)

    if (showSidebar && activity === next) {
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
      getAncestorFolderIds(workspace.nodes, id)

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

  useEffect(() => {
    if (!revealRequest) return

    const frame = window.requestAnimationFrame(() => {
      const rows =
        explorerRef.current?.querySelectorAll<HTMLElement>(
          '[data-node-id]',
        )

      if (!rows) return

      const row = Array.from(rows).find(
        (element) =>
          element.dataset.nodeId === revealRequest.id,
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

  function createFileFromMenu(rawName: string) {
    const name = rawName.trim()

    if (!name) {
      throw new Error('A filename is required.')
    }

    const groupId =
      tabMenu?.groupId ?? activeGroup.id

    const target = files.find(
      (file) => file.id === tabMenu?.fileId,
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

    setEditorGroups((previous) =>
      removeGroupFiles(previous, removed),
    )

    setExpanded((previous) =>
      new Set(
        [...previous].filter(
          (folderId) => !removed.has(folderId),
        ),
      ),
    )

    setNavigation((previous) =>
      previous && removed.has(previous.fileId)
        ? null
        : previous,
    )

    setTabMenu(null)
  }

  // ==========================================================
  // 14. Shared workspace search
  // ==========================================================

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
              column: text.toLowerCase().indexOf(query) + 1,
            }))
            .filter((line) => line.column > 0),
        }))
        .filter(
          (result) =>
            result.path.toLowerCase().includes(query) ||
            result.lines.length > 0,
        )
    : []

  const quickOpenFiles = files
    .map((file) => ({
      id: file.id,
      label: file.name,
      detail: getNodePath(workspace.nodes, file.id),
    }))
    .sort((a, b) =>
      a.detail.localeCompare(b.detail),
    )

  // ==========================================================
  // 15. Command palette availability
  // ==========================================================

  const availableCommands = [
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
        return split && Boolean(currentFile)

      default:
        return true
    }
  })

  // ==========================================================
  // 16. Navigation protection and draft recovery
  // ==========================================================

  async function confirmExit(): Promise<boolean> {
    if (isAdmissionUnresolved(submissionController.getSnapshot())) {
      showExecutionNotice('Resolve the pending or uncertain execution admission before leaving this workspace.')
      return false
    }

    // Do not leave during live conflict reconciliation.

 if (
  historyOpen
  || liveConflict?.isOpen()
) {
  return false
}

    if (
      hasResearchDialog() ||
      settingsOpen ||
      runConfigDialog
    ) {
      return false
    }

    // Do not navigate away during a pending server mutation.

    if (workspace.isSaving?.()) {
      return false
    }
    if (
  serverRunConfigurations?.getSnapshot().status
  === 'mutating'
) {
  return false
}

    const pendingChanges =
      workspace.hasPendingChanges?.() ??
      workspace.dirty

    if (!pendingChanges) {
      return true
    }

    setLeavingWorkspace(true)
    setLeavePromptOpen(true)

    let leaving = false

    try {
      const decision =
        await requestResearchDecision({
          title: 'Unsaved changes',

          message:
            `Do you want to save your changes to "${project.name}" before leaving?`,

          detail:
            storage === 'server'
              ? 'Leaving without saving does not commit changes to PostgreSQL. Browser recovery drafts may remain available when you reopen this project.'
              : 'Changes made since the last save may be lost if you leave without saving.',

          tone: 'warning',

          buttons: [
            {
              value: 'discard',

              label:
                storage === 'server'
                  ? 'Leave without server save'
                  : "Don't save",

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
        decision === 'cancel' ||
        workspace.isSaving?.()
      ) {
        return false
      }

      if (decision === 'discard') {
        if (draftRecovery) {
          // Best-effort completion of the browser draft backup.
          await draftRecovery.flushCapture()
        }

        leaving = true

        return true
      }

      // Local saves are synchronous.
      // Server saves are asynchronous.

      const saved = await workspace.save()

      const stillPending =
        workspace.hasPendingChanges?.() ?? false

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
        setLeavingWorkspace(false)
        setLeavePromptOpen(false)
      }
    }
  }

  useEffect(() => {
    return registerResearchLeaveGuard(confirmExit)
  })

  async function exitStudio() {
    const allowed =
      await requestResearchLeave()

    if (allowed) {
      onExit()
    }
  }

  // ==========================================================
  // 17. Run configuration persistence
  // ==========================================================

  // ==========================================================
// 17. Run configuration persistence and execution intents
// ==========================================================

useEffect(() => {
  if (
    storage === 'server'
    || project.executionSettings !== undefined
    || initialRunSettingsSaved.current
    || workspace.saveError
  ) {
    return
  }

  initialRunSettingsSaved.current = true

  try {
    const saved = saveProjectRunSettings(
      localStorage,
      ownerId,
      project.id,
      localRunSettings,
      true,
    )

    setLocalRunSettings(saved)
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
  localRunSettings,
  workspace.saveError,
  setActiveBottomPanel,
  setOutputVisible,
])

function saveRunSettings(
  next: ProjectExecutionSettings,
): string | null {
  // Server configurations must only be mutated
  // through the individual version-checked API operations.

  if (storage === 'server') {
    return (
      'Server configurations must be saved through '
      + 'the persisted configuration editor.'
    )
  }

  try {
    const saved = saveProjectRunSettings(
      localStorage,
      ownerId,
      project.id,
      next,
    )

    setLocalRunSettings(saved)

    return null
  } catch {
    return 'Unable to save run configurations. Check browser storage.'
  }
}

function showExecutionNotice(
  message: string,
): void {
  setExecutionNotice(message)

  setFocusMode(false)
  setActiveBottomPanel('output')
  setOutputVisible(true)
}

function selectRunConfiguration(
  id: string | null,
): void {
  if (storage === 'server') {
    if (
      !serverRunConfigurations
      || !serverRunConfigurations.select(id)
    ) {
      showExecutionNotice(
        'Unable to select this configuration. Refresh the server configuration catalog.',
      )
    }

    return
  }

  const error = saveRunSettings({
    ...localRunSettings,
    activeConfigurationId: id,
  })

  if (error) {
    showExecutionNotice(error)
  }
}

function handleExecutionAction(
  action: ExecutionAction,
): void {
  if (action.kind === 'stop') {
    const currentSubmission =
      submissionController.getSnapshot()

    const identity = getExecutionSubmissionIdentity(
      currentSubmission,
    )

    if (
      storage !== 'server'
      || !isExecutionAwaitingSettlement(currentSubmission)
      || cancellationTarget === null
      || cancellationTarget.executionId !== identity?.executionId
    ) {
      showExecutionNotice(
        'No current execution to stop.',
      )

      return
    }

    const cancellationBlock =
      executionCancellationBlockReason(
        cancellationTarget,
        cancellationController.getSnapshot(),
      )

    if (cancellationBlock !== null) {
      showExecutionNotice(
        cancellationBlock,
      )

      return
    }

    showExecutionNotice('')

    void cancellationController.request(
      cancellationTarget,
    )

    return
  }

  if(marketPreparation.current){showExecutionNotice('Market data preparation is already in progress.');return}

  const admissionBlock =
    executionSubmissionBlockReason(
      submissionController.getSnapshot(),
    )

  if (admissionBlock !== null) {
    showExecutionNotice(admissionBlock)

    return
  }

  const recoveryBlock = executionRecovery.getRunBlockReason(
    recoveryProjectId,
  )

  if (recoveryBlock !== null) {
    showExecutionNotice(recoveryBlock)
    return
  }

  const resolved = resolveServerExecutionTarget({
    storage,

    projectId: project.id,

    action,

    workspace:
      revisionRestoration?.getSnapshot(),

    configurations:
      serverRunConfigurations?.getSnapshot(),
  })

  if (!resolved.ok) {
    showExecutionNotice(
      'Execution not submitted: ' +
      resolved.reason,
    )

    return
  }

  showExecutionNotice('')
  const selections=marketSelection.map(x=>({...x}))
  if(!marketPlan){
    void submissionController.start({...resolved.target,submission:{...resolved.target.submission,datasets:selections}})
    return
  }
  const controller=new AbortController()
  marketPreparation.current=controller;setMarketPreparing(true);showExecutionNotice('Acquiring and verifying declared market dataset…')
  const plan={...marketPlan}
  void (async()=>{
    try{
      const selected=await prepareMarketRun(project.id,plan,controller.signal)
      if(controller.signal.aborted||marketPreparation.current!==controller)return
      const current=resolveServerExecutionTarget({storage,projectId:project.id,action,workspace:revisionRestoration?.getSnapshot(),configurations:serverRunConfigurations?.getSnapshot()})
      if(!current.ok||JSON.stringify(current.target)!==JSON.stringify(resolved.target)||executionSubmissionBlockReason(submissionController.getSnapshot())!==null||executionRecovery.getRunBlockReason(recoveryProjectId)!==null){
        showExecutionNotice('Dataset prepared, but the execution target changed. Review and run again.');return
      }
      if(selections.some(x=>x.alias===selected.alias)||selections.length>=4)throw new Error('Dataset selection limit or duplicate alias.')
      showExecutionNotice('')
      void submissionController.start({...current.target,submission:{...current.target.submission,datasets:[...selections,selected]}})
    }catch(e){if(!controller.signal.aborted)showExecutionNotice(e instanceof Error?e.message:'Market dataset preparation failed.')}
    finally{if(marketPreparation.current===controller){marketPreparation.current=null;setMarketPreparing(false)}}
  })()
}

function retryExecutionSubmission(): void {
  if (storage !== 'server' || submissionController.getSnapshot().phase !== 'uncertain') return
  showExecutionNotice('')
  void submissionController.retry()
}

  // ==========================================================
  // 18. Workbench command execution
  // ==========================================================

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
        setAnalysisMode(false)
        setFocusMode(false)
        setActivity('search')
        setSidebarVisible(true)

        window.requestAnimationFrame(() => {
          searchInputRef.current?.focus()
        })

        break

      case 'show-libraries':
        setAnalysisMode(false)
        setFocusMode(false)
        setActivity('libraries')
        setSidebarVisible(true)
        break

      case 'sidebar':
        setAnalysisMode(false)
        setFocusMode(false)
        setSidebarVisible(!showSidebar)
        break

      case 'output':
        setAnalysisMode(false)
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
        setAnalysisMode(false)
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
        void exitStudio()
        break
    }
  }

  // ==========================================================
  // 19. Command palette selection
  // ==========================================================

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

  // ==========================================================
  // 20. Keyboard shortcuts
  // ==========================================================

  useEffect(() => {
    function keyboardShortcuts(event: KeyboardEvent) {
      if (
        event.isComposing ||
        event.getModifierState('AltGraph')
      ) {
        return
      }

      const action =
        resolveConfiguredShortcut(
          event,
          preferences.shortcuts,
        )

      const legacyAction =
        resolveWorkbenchShortcut(event)

      const blocked =
        shouldBlockBrowserShortcut(event) ||
        (!action && Boolean(legacyAction))

      function consumeEvent() {
        event.preventDefault()
        event.stopImmediatePropagation()
      }

     // Modal workspace inspectors take precedence
// over global workbench commands.

if (
  historyOpen
  || liveConflict?.isOpen()
) {
  if (
    event.key !== 'Escape'
    && (action || blocked)
  ) {
    consumeEvent()
  }

  // Preserve native modal Escape handling.

  return
}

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

      if (tabMenu && event.key === 'Escape') {
        consumeEvent()
        setTabMenu(null)
        return
      }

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

      if (event.key === 'Escape' && focusMode) {
        consumeEvent()
        setFocusMode(false)
        return
      }

      if (action) {
        consumeEvent()

        if (!event.repeat) {
          executeAction(action)
        }

        return
      }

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

  // ==========================================================
  // 21. Context menu target
  // ==========================================================

  const menuGroup = groups.find(
    (group) => group.id === tabMenu?.groupId,
  )

  const menuFileId =
    tabMenu?.fileId ?? undefined

  // ==========================================================
  // 22. Workbench interface
  // ==========================================================

  return (
    <ResearchThemeContext.Provider value={preferences}>
      <div
        className="research-studio"
        data-research-theme={preferences.theme}
        data-analysis-mode={analysisMode ? "true" : "false"}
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

          <div className="rs-view-switch" role="group" aria-label="Workspace view">
            <button type="button" aria-pressed={!analysisMode} onClick={() => selectAnalysisMode(false)}>Research</button>
            <button type="button" aria-pressed={analysisMode} onClick={() => selectAnalysisMode(true)}>Analysis</button>
          </div>
          <span className="rs-title-end" title={project.name}>{project.name}</span>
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
            <button
              type="button"
              className="rs-tool-button"
              onClick={() => executeAction('commands')}
              title={`Command palette (${getShortcutLabel('commands', preferences.shortcuts)})`}
              aria-label="Open command palette"
            >
              <Command size={16} />
              Commands
            </button>

            <span className="rs-toolbar-separator" />

            <button
              type="button"
              className="rs-tool-button"
              onClick={() => executeAction('save')}
              disabled={workspace.isSaving?.() ?? false}
              title={`Save workspace (${getShortcutLabel('save', preferences.shortcuts)})`}
            >
              <Save size={15} />

              {workspace.isSaving?.()
                ? 'Saving...'
                : 'Save'}
            </button>

            {storage === 'server' && (
  <button
    type="button"
    className="rs-tool-button"
    disabled={
      (workspace.isSaving?.() ?? false)
      || settingsOpen
      || Boolean(runConfigDialog)
      || Boolean(paletteMode)
      || Boolean(tabMenu)
      || goToLineOpen
      || Boolean(liveConflict?.isOpen())
    }
    title="Inspect committed workspace revisions"
    onClick={() => {
      if (hasResearchDialog()) {
        return
      }

      setHistoryOpen(true)
    }}
  >
    <History size={15} />

    History
  </button>
)}
<ExecutionControls
  activePythonFileId={
    isRunnablePythonFile(currentFile)
      ? currentFile.id
      : null
  }

  settings={runSettings}

  configurationSelectionDisabled={
    storage === 'server' &&
    !serverRunConfigurations?.canMutate
  }

  configurationEditorDisabled={
    workspace.isSaving?.() ?? false
  }

  executionBlockedReason={
    executionBlockedReason
  }

  serverExecution={
    storage === 'server'
  }

  unavailableConfigurationIds={
    unavailableConfigurationIds
  }

  cancellationBlockedReason={
    cancellationBlockedReason
  }

  retryCancellation={
    retryCancellation
  }

  onSelectConfiguration={
    selectRunConfiguration
  }

  onEditConfigurations={() =>
    setRunConfigDialog({})
  }

  onAction={
    handleExecutionAction
  }
/>
            {storage==='server'&&<RunMarketDatasets projectId={project.id} selected={marketSelection} plan={marketPlan}
              busy={marketPreparing} onApply={(items,plan)=>{setMarketSelection(items);setMarketPlan(plan)}}
              onCancel={()=>{marketPreparation.current?.abort();showExecutionNotice('Market preparation cancelled; already published cache entries are retained.')}}/>}

            <span className="rs-toolbar-separator" />

            <button
              type="button"
              className={`rs-icon-button ${
                split && editorGroups.direction === 'right'
                  ? 'rs-selected'
                  : ''
              }`}
              title="Split editor right"
              aria-label="Split editor right"
              aria-pressed={
                split &&
                editorGroups.direction === 'right'
              }
              onClick={() => splitGroup('right')}
            >
              <Columns2 size={18} />
            </button>

            <button
              type="button"
              className={`rs-icon-button ${
                split && editorGroups.direction === 'down'
                  ? 'rs-selected'
                  : ''
              }`}
              title="Split editor down"
              aria-label="Split editor down"
              aria-pressed={
                split &&
                editorGroups.direction === 'down'
              }
              onClick={() => splitGroup('down')}
            >
              <Rows2 size={18} />
            </button>

            <span className="rs-toolbar-separator" />

            <button
              type="button"
              className={`rs-tool-button ${
                focusMode ? 'rs-selected' : ''
              }`}
              onClick={() => executeAction('focus')}
              title={`Toggle focus mode (${getShortcutLabel('focus', preferences.shortcuts)})`}
              aria-pressed={focusMode}
            >
              {focusMode
                ? <Minimize2 size={16} />
                : <Maximize2 size={16} />}

              <span className="rs-focus-label">
                {focusMode ? 'Exit focus' : 'Focus'}
              </span>
            </button>

            <button
              type="button"
              className={`rs-icon-button ${
                showSidebar ? 'rs-selected' : ''
              }`}
              onClick={() => executeAction('sidebar')}
              title={`Toggle sidebar (${getShortcutLabel('sidebar', preferences.shortcuts)})`}
              aria-label="Toggle sidebar"
              aria-pressed={showSidebar}
            >
              <PanelLeft size={18} />
            </button>

            <button
              type="button"
              className={`rs-icon-button ${
                showOutput ? 'rs-selected' : ''
              }`}
              onClick={() => executeAction('output')}
              title={`Toggle bottom panel (${getShortcutLabel('output', preferences.shortcuts)})`}
              aria-label="Toggle bottom panel"
              aria-pressed={showOutput}
            >
              <PanelBottom size={18} />
            </button>
          </div>
        </div>

        <ExecutionRecoveryPanel
          recovery={executionRecovery.state}
          onRefresh={() => {
            void executionRecovery.refresh()
          }}
          onRecover={executionId => {
            if (!executionRecovery.select(executionId)) {
              showExecutionNotice(
                'Unable to recover this execution. Refresh recovery discovery.',
              )
            }
          }}
        />

        {/* Main workbench */}

        <main className="rs-workbench">
          {/* Activity bar */}

          {!focusMode && (
            <nav
              className="rs-activity-bar"
              aria-label="Research tools"
            >
              <button
                type="button"
                className={`rs-activity-button ${
                  activity === 'explorer' && showSidebar
                    ? 'rs-activity-active'
                    : ''
                }`}
                onClick={() => selectActivity('explorer')}
                title="Explorer"
                aria-label="Explorer"
                aria-pressed={
                  activity === 'explorer' && showSidebar
                }
              >
                <Files size={23} strokeWidth={1.5} />
              </button>

              <button
                type="button"
                className={`rs-activity-button ${
                  activity === 'search' && showSidebar
                    ? 'rs-activity-active'
                    : ''
                }`}
                onClick={() => selectActivity('search')}
                title={`Search workspace (${getShortcutLabel('search', preferences.shortcuts)})`}
                aria-label="Search workspace"
                aria-pressed={
                  activity === 'search' && showSidebar
                }
              >
                <Search size={23} strokeWidth={1.5} />
              </button>

              <button
                type="button"
                className={`rs-activity-button ${
                  activity === 'libraries' && showSidebar
                    ? 'rs-activity-active'
                    : ''
                }`}
                onClick={() => selectActivity('libraries')}
                title={`Library Manager (${getShortcutLabel('show-libraries', preferences.shortcuts)})`}
                aria-label="Library Manager"
                aria-pressed={
                  activity === 'libraries' && showSidebar
                }
              >
                <Package size={23} strokeWidth={1.5} />
              </button>

              <button
                type="button"
                className="rs-activity-button rs-settings-activity"
                title="Settings"
                aria-label="Open settings"
                onClick={() => executeAction('settings')}
              >
                <SettingsIcon
                  size={23}
                  strokeWidth={1.5}
                />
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
                  serverProjectId={storage === 'server' ? project.id : undefined}
                  runRefreshNotice={runRefreshNotice}
                  workspace={workspace}
                  activeFileId={activeGroup.activeFileId}
                  expanded={expanded}
                  setExpanded={setExpanded}
                  rootExpanded={rootExpanded}
                  setRootExpanded={setRootExpanded}
                  onOpen={(id) => openFile(id)}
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
                  onCreateRequirements={() => {
                    try { const id = workspace.create('file', null, 'requirements.txt'); setRootExpanded(true); openFile(id) }
                    catch (error) { showExecutionNotice(error instanceof Error ? error.message : 'Could not create requirements.txt') }
                  }}
                  onOpenFile={(id) => openFile(id)}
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
                          setSearchQuery(event.currentTarget.value)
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
                            searchInputRef.current?.focus()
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

                    {searchResults.map((result) => (
                      <div
                        key={result.file.id}
                        className="rs-search-result"
                      >
                        <button
                          type="button"
                          className="rs-search-file"
                          title={result.path}
                          onClick={() => openFile(result.file.id)}
                        >
                          <WorkspaceFileIcon
                            name={result.file.name}
                          />

                          <span>{result.path}</span>

                          <span className="rs-search-count">
                            {result.lines.length}
                          </span>
                        </button>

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
            <div
              className={[
                'rs-editor-groups',
                `rs-editor-groups-${editorGroups.direction}`,
              ].join(' ')}
            >
              {groups.map((group, index) => (
                <Fragment key={group.id}>
                  {index > 0 && (
                    <GroupDivider
                      key="divider"
                      direction={editorGroups.direction}
                      ratio={editorGroups.ratio}
                      onResize={(ratio) =>
                        setEditorGroups((previous) => ({
                          ...previous,
                          ratio,
                        }))
                      }
                    />
                  )}

                  <EditorGroupPane
                    key="pane"
                    group={group}
                    groupNumber={index + 1}
                    active={activeGroup.id === group.id}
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
                    onDropTab={(source, target, side) =>
                      moveTab(
                        source,
                        group.id,
                        target,
                        side,
                      )
                    }
                    onChange={workspace.updateFile}
                    onCursorChange={(cursor) =>
                      updateCursor(group.id, cursor)
                    }
                    onNavigationHandled={
                      handleNavigationHandled
                    }
                    onRegisterFocus={(focus) =>
                      registerFocus(group.id, focus)
                    }
                    onShowExplorer={showExplorer}
                    onQuickOpen={() => {
                      activateGroup(group.id)
                      setPaletteMode('files')
                    }}
                  />
                </Fragment>
              ))}
            </div>

            {/* Shared execution and output panel */}

            {showOutput && !analysisMode && (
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
executionNotice={
  [
    executionNotice,
    cancellationNotice,
  ]
    .filter(Boolean)
    .join('\n')
}
resultTarget={resultTarget}
  submissionNotice={
    describeExecutionSubmission(submissionState)
  }
  observationNotice={
    describeExecutionObservation(observation)
  }
  executionEvents={observation.events}
  observedExecutionId={
    getExecutionObservationIdentity(observation)?.executionId ?? null
  }
  observedState={
    observation.status?.state ?? null
  }
  observationInterrupted={
    observation.phase === 'paused' ||
    observation.phase === 'retrying'
  }
  onRetryObservation={
    observation.phase === 'paused'
      ? retryObservation
      : undefined
  }
  historyProjectId={project.id}

historyCurrentExecutionId={
  cancellationExecutionId
}

historyRefreshKey={
  cancellationExecutionId
    ? (
        cancellationExecutionId +
        ':' +
        submissionState.phase
      )
    : ''
}
  serverExecution={storage === 'server'}
  onRetrySubmission={
    storage === 'server' &&
    submissionState.phase === 'uncertain'
      ? retryExecutionSubmission
      : undefined
  }
  onSelect={setActiveBottomPanel}
  onClose={() => { setAnalysisMode(false); setOutputVisible(false) }}
/>
            </AnimatedPanel>
          </section>
        </main>

        {/* ==================================================
            23. Workbench status bar
            ================================================== */}

        <footer className="rs-statusbar">
          <div className="rs-status-group">
            <span className="rs-status-dot" />

            <span>
              {files.length}{' '}
              {files.length === 1 ? 'file' : 'files'}
            </span>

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

            {/* Live server revision conflict */}

            {liveConflict?.available && (
              <button
                type="button"
                className="rs-tool-button"
                title="Reconcile your working copy with the latest server revision"
                disabled={
                  liveConflict.state.phase !== 'idle' ||
                  settingsOpen ||
                  runConfigDialog !== null ||
                  paletteMode !== null ||
                  tabMenu !== null ||
                  goToLineOpen
                }
                onClick={() => {
                  void liveConflict.begin()
                }}
              >
                <GitMerge size={15} />
                Resolve conflict
              </button>
            )}

            {(sessionSaveFailed || groupSaveFailed) && (
              <span
                className="rs-save-error"
                role="status"
                title="The workbench layout could not be saved."
              >
                Session not saved
              </span>
            )}

            {focusMode && (
              <span className="rs-focus-status">
                Focus mode · Esc to exit
              </span>
            )}
          </div>

          <div className="rs-status-group">
            {split && (
              <span className="rs-group-number">
                Group {
                  groups.findIndex(
                    (group) => group.id === activeGroup.id,
                  ) + 1
                }
              </span>
            )}

            {currentFile && (
              <button
                type="button"
                className="rs-cursor-position"
                title={`Go to Line (${getShortcutLabel('go-to-line', preferences.shortcuts)})`}
                onClick={() => executeAction('go-to-line')}
              >
                {displayedCursor
                  ? `Ln ${displayedCursor.lineNumber}, Col ${displayedCursor.column}`
                  : 'Ln —, Col —'}
              </button>
            )}

            {/* Persistence mode */}

            {(
              storage === 'server' ||
              !preferences.files.enabled
            ) && (
              <span
                className="rs-focus-status"
                title={
                  storage === 'server'
                    ? 'Automatically commits changes to the server when enabled'
                    : 'Automatic workspace saving is disabled'
                }
              >
                {storage === 'server'
                  ? (preferences.files.enabled ? 'Server autosave on' : 'Server autosave off')
                  : 'Autosave off'}
              </span>
            )}

            {/* Server run configuration status */}

            {/* Persistent server run configuration status */}

{storage === 'server' && (
  <span
    className={
      serverRunConfigurations?.error
        ? 'rs-save-error'
        : 'rs-focus-status'
    }
    role="status"
    title={
      serverRunConfigurations?.error?.message
      ?? 'Run configuration definitions are stored in PostgreSQL'
    }
  >
    {!serverRunConfigurations
      ? 'Run configs: unavailable'
      : serverRunConfigurations.busy
        ? 'Run configs: synchronizing...'
        : serverRunConfigurations.requiresRefresh
          || !serverRunConfigurations.matchesWorkspace
          ? 'Run configs: refresh required'
          : serverRunConfigurations.status === 'ready'
            ? `Run configs: ${serverRunConfigurations.settings.configurations.length} persisted`
            : 'Run configs: loading...'}
  </span>
)}
            {/* Browser recovery draft status */}

            {storage === 'server' && draftRecovery && (
              <>
                <span
                  className={
                    draftRecovery.captureState.status === 'error'
                      ? 'rs-save-error'
                      : 'rs-focus-status'
                  }
                  role="status"
                  title={
                    draftRecovery.captureState.error ??
                    'Existing recovery backup is separate from committed server saves'
                  }
                >
                  {draftRecovery.captureState.status === 'writing'
                    ? 'Backing up draft...'
                    : draftRecovery.captureState.status === 'stored'
                      ? 'Draft backed up locally'
                      : draftRecovery.captureState.status === 'error'
                        ? 'Draft backup failed'
                        : 'Draft recovery ready'}
                </span>

                {draftRecovery.captureState.status === 'error' && (
                  <button
                    type="button"
                    className="rs-tool-button"
                    title={
                      draftRecovery.captureState.error ??
                      'Retry browser draft backup'
                    }
                    onClick={draftRecovery.retryCapture}
                  >
                    Retry draft backup
                  </button>
                )}
              </>
            )}

            {/* Editor metadata */}

            <span>
              {preferences.editor.insertSpaces
                ? `Spaces: ${preferences.editor.tabSize}`
                : `Tab Size: ${preferences.editor.tabSize}`}
            </span>

            <span
              className="rs-runtime-status"
              title={storage === 'server'
                ? 'Authoritative server execution status; interrupted observation shows the last known state.'
                : 'Execution requires a server-backed project.'}
            >
              <CircleDashed size={12} aria-hidden="true" />
              {storage !== 'server'
                ? 'Server project required'
                : submissionState.phase === 'submitting'
                  ? 'Submitting execution'
                  : submissionState.phase === 'uncertain'
                    ? 'Admission uncertain'
                    : observation.phase === 'paused' || observation.phase === 'retrying'
                      ? `${observation.status?.state ?? 'Admitted'} · observation interrupted`
                      : observation.status
                        ? observation.status.state + (observation.phase === 'settled' ? '' : ' · observing')
                        : submissionState.phase === 'settled'
                          || submissionState.phase === 'recovered-settled'
                          ? submissionState.status.state
                          : submissionState.phase === 'admitted'
                            ? 'Execution admitted'
                            : submissionState.phase === 'recovered'
                              ? 'Execution recovered'
                              : submissionState.phase === 'rejected'
                        ? 'Admission rejected'
                        : 'SCRIPT admission'}
            </span>

            <span>UTF-8</span>

            <span>
              {currentFile?.name.toLowerCase().endsWith('.py')
                ? 'Python'
                : currentFile?.name.toLowerCase().endsWith('.md')
                  ? 'Markdown'
                  : 'Text'}
            </span>
          </div>
        </footer>

        {/* ==================================================
            24. Group-specific editor context menu
            ================================================== */}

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
                  menuGroup.meta.pinnedIds.includes(menuFileId),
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
              onCreate={createFileFromMenu}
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
                  menuFileId,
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

        {/* ==================================================
            25. Command palette and quick file opening
            ================================================== */}

        {paletteMode && (
          <CommandPalette
            key={paletteMode}
            mode={paletteMode}
            items={
              paletteMode === 'commands'
                ? availableCommands
                : quickOpenFiles
            }
            onPick={pickPaletteItem}
            onDismiss={() =>
              setPaletteMode(null)
            }
          />
        )}

        {/* Go to Line dialog */}

        {goToLineOpen && currentFile && (
          <GoToLineDialog
            key={`${activeGroup.id}:${currentFile.id}`}
            filename={currentFile.name}
            lineCount={lineCount}
            currentLine={
              displayedCursor?.lineNumber ?? 1
            }
            onNavigate={submitGoToLine}
            onDismiss={() =>
              setGoToLineOpen(false)
            }
          />
        )}

        {/* Run configurations dialog */}

        {/* Run configurations dialog */}

{runConfigDialog && (
  storage === 'server'
    ? (
        serverRunConfigurations && (
          <ServerRunConfigurationsDialog
            key={project.id}

            configurations={
              serverRunConfigurations
            }

            committedNodes={
              committedNodes
            }

            initialFileId={
              runConfigDialog.fileId
            }

            onDismiss={() =>
              setRunConfigDialog(null)
            }
          />
        )
      )
    : (
        <RunConfigurationsDialog
          settings={localRunSettings}

          nodes={workspace.nodes}

          initialFileId={
            runConfigDialog.fileId
          }

          onSave={saveRunSettings}

          onDismiss={() =>
            setRunConfigDialog(null)
          }
        />
      )
)}

        {/* Research settings dialog */}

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

        {/* ==================================================
            26. Live workspace reconciliation dialog

            Keep the existing workbench mounted while
            conflict resolution is in progress.
            ================================================== */}

                {liveConflict &&
          liveConflict.state.phase !== 'idle' && (
            <LiveResearchReconciliationDialog
              reconciliation={liveConflict}
            />
          )}

        {/* Workspace revision history dialog */}

{storage === 'server' && historyOpen && (
  <ResearchRevisionHistoryDialog
    key={project.id}

    projectId={project.id}

    projectName={project.name}

    restoration={revisionRestoration}

    restorationBusy={
      workspace.isSaving?.() ?? false
    }

    runSettings={runSettings}
    runConfigurationsVerified={
  serverRunConfigurations?.status === 'ready'
  && !serverRunConfigurations.requiresRefresh
  && serverRunConfigurations.matchesWorkspace
}

    onCancel={() => {
      // Never close the history interface while
      // a restoration mutation is in progress.

      if (
        workspace.isSaving?.()
        || revisionRestoration
          ?.getSnapshot().status === 'saving'
      ) {
        return
      }

      setHistoryOpen(false)
    }}
  />
)}
      </div>
    </ResearchThemeContext.Provider>
  )
}
