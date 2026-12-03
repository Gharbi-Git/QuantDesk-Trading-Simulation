import {
  useEffect,
  useMemo,
  useSyncExternalStore,
} from 'react'

import {
  findServerRunConfiguration,
  matchesRunConfigurationWorkspace,
  projectServerRunSettings,
  researchRunConfigurationCatalog,
  SERVER_RUN_CONFIGURATION_LIMIT,
} from '../api/researchRunConfigurationCatalog'

import type {
  ResearchRunConfigurationCatalog,
  ServerRunConfigurationList,
} from '../api/researchRunConfigurationCatalog'

import {
  normalizeServerRunConfigurationDraft,
  researchRunConfigurationMutations,
} from '../api/researchRunConfigurationMutations'

import type {
  CreateServerRunConfigurationRequest,
  UpdateServerRunConfigurationRequest,
  ServerRunConfigurationIdentity,
  ResearchRunConfigurationMutations,
} from '../api/researchRunConfigurationMutations'

import {
  ResearchApiError,
} from '../api/researchApi'

import {
  isRunnablePythonFile,
} from '../types/runConfigurations'

import type {
  ProjectExecutionSettings,
} from '../types/runConfigurations'

import type {
  ServerWorkspaceState,
  ServerResearchWorkspace,
} from './useServerResearchWorkspace'

// ============================================================
// 1. Public controller contracts
// ============================================================

export type ServerRunConfigurationStatus =
  | 'idle'
  | 'loading'
  | 'ready'
  | 'mutating'
  | 'error'

export interface ServerRunConfigurationError {
  status: number
  code: string
  message: string
}

export interface ServerRunConfigurationState {
  readonly status: ServerRunConfigurationStatus

  readonly catalog: ServerRunConfigurationList | null

  readonly activeConfigurationId: string | null

  readonly error: ServerRunConfigurationError | null

  readonly requiresRefresh: boolean
}

export type ServerRunConfigurationMutationResult =
  | {
      status: 'committed'
      refreshed: boolean
    }
  | {
      status: 'rejected'
      error: ServerRunConfigurationError
    }
  | {
      status: 'uncertain'
      error: ServerRunConfigurationError
    }

export type RunConfigurationWorkspace = Pick<
  ServerResearchWorkspace,
  'getSnapshot' | 'subscribe'
>

export type RunConfigurationCatalogReader = Pick<
  ResearchRunConfigurationCatalog,
  'list'
>

// ============================================================
// 2. State and error helpers
// ============================================================

function initialState(): ServerRunConfigurationState {
  return {
    status: 'idle',

    catalog: null,

    activeConfigurationId: null,

    error: null,

    requiresRefresh: false,
  }
}

function describeError(
  error: unknown,
): ServerRunConfigurationError {
  if (error instanceof ResearchApiError) {
    return {
      status: error.status,

      code: error.code,

      message: error.message,
    }
  }

  return {
    status: 0,

    code: 'RUN_CONFIGURATION_OPERATION_FAILED',

    message:
      error instanceof Error
        ? error.message
        : 'The run configuration operation failed.',
  }
}

function localError(
  message: string,
): ServerRunConfigurationError {
  return {
    status: 0,

    code: 'INVALID_RUN_CONFIGURATION_OPERATION',

    message,
  }
}

function rejected(
  message: string,
): ServerRunConfigurationMutationResult {
  return {
    status: 'rejected',

    error: localError(message),
  }
}

function sameId(
  first: string,
  second: string,
): boolean {
  return first.toLowerCase()
    === second.toLowerCase()
}

// ============================================================
// 3. Workspace scope
// ============================================================

function workspaceScope(
  workspace: ServerWorkspaceState,
) {
  if (workspace.baseline === null) {
    return null
  }

  return {
    projectId:
      workspace.baseline.project.id,

    currentRevisionId:
      workspace.baseline.revision?.id ?? null,

    currentRevisionNumber:
      workspace.baseline.revision
        ?.revisionNumber ?? 0,
  }
}

function catalogMatchesWorkspace(
  catalog: ServerRunConfigurationList | null,
  workspace: ServerWorkspaceState,
): boolean {
  const scope = workspaceScope(workspace)

  return (
    catalog !== null
    && scope !== null
    && matchesRunConfigurationWorkspace(
      catalog,
      scope,
    )
  )
}

export function canMutateServerRunConfigurations(
  state: ServerRunConfigurationState,
  workspace: ServerWorkspaceState,
): boolean {
  return (
    state.status === 'ready'
    && !state.requiresRefresh
    && workspace.status === 'ready'
    && !workspace.requiresReload
    && catalogMatchesWorkspace(
      state.catalog,
      workspace,
    )
  )
}

export function canCreateServerRunConfiguration(
  state: ServerRunConfigurationState,
  workspace: ServerWorkspaceState,
): boolean {
  return (
    canMutateServerRunConfigurations(
      state,
      workspace,
    )
    && workspace.baseline?.revision != null
    && state.catalog !== null
    && state.catalog.items.length
      < SERVER_RUN_CONFIGURATION_LIMIT
  )
}

function hasCommittedPythonFile(
  workspace: ServerWorkspaceState,
  fileId: string,
): boolean {
  return isRunnablePythonFile(
    workspace.baseline?.nodes.find(
      (node) => node.id === fileId,
    ),
  )
}

// ============================================================
// 4. Mutation failure classification
// ============================================================

function isDefinitiveRejection(
  error: ServerRunConfigurationError,
): boolean {
  return (
    error.code === 'INVALID_RUN_CONFIGURATION_REQUEST'
    || [
      400,
      401,
      403,
      404,
      409,
      413,
      415,
      422,
    ].includes(error.status)
  )
}

function rejectionRequiresRefresh(
  error: ServerRunConfigurationError,
): boolean {
  return [
    401,
    403,
    404,
    409,
  ].includes(error.status)
}

// ============================================================
// 5. Observable configuration controller
// ============================================================

export function createServerRunConfigurations(
  projectId: string,

  workspace: RunConfigurationWorkspace,

  reader: RunConfigurationCatalogReader =
    researchRunConfigurationCatalog,

  mutations: ResearchRunConfigurationMutations =
    researchRunConfigurationMutations,
) {
  let state = initialState()

  let readRequest: AbortController | null =
    null

  let mutationInProgress = false

  const listeners =
    new Set<() => void>()

  function getSnapshot():
    ServerRunConfigurationState {
    return state
  }

  function subscribe(
    listener: () => void,
  ): () => void {
    listeners.add(listener)

    return () => {
      listeners.delete(listener)
    }
  }

  function publish(
    next: ServerRunConfigurationState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  // ==========================================================
  // 6. Safe read cancellation
  // ==========================================================

  function cancelRead(): void {
    if (!readRequest) {
      return
    }

    readRequest.abort()
    readRequest = null

    publish({
      ...state,

      status: 'idle',

      requiresRefresh: true,
    })
  }

  // ==========================================================
  // 7. Authoritative catalog retrieval
  // ==========================================================

  async function readCatalog(
    preferredSelection:
      string | null = state.activeConfigurationId,
  ): Promise<boolean> {
    readRequest?.abort()

    const currentWorkspace =
      workspace.getSnapshot()

    if (
      currentWorkspace.baseline === null
      || !sameId(
        currentWorkspace.projectId,
        projectId,
      )
    ) {
      readRequest = null

      publish({
        ...state,

        status: 'idle',

        requiresRefresh: true,
      })

      return false
    }

    const request =
      new AbortController()

    readRequest = request

    publish({
      ...state,

      status: 'loading',

      error: null,

      requiresRefresh: true,
    })

    try {
      const catalog =
        await reader.list(
          projectId,
          request.signal,
        )

      if (
        request.signal.aborted
        || readRequest !== request
      ) {
        return false
      }

      readRequest = null

      const latestWorkspace =
        workspace.getSnapshot()

      if (
        !catalogMatchesWorkspace(
          catalog,
          latestWorkspace,
        )
      ) {
        // Never combine configuration availability
        // from one revision with source from another.

        publish({
          ...state,

          status: 'error',

          error: {
            status: 409,

            code: 'WORKSPACE_REVISION_CONFLICT',

            message:
              'Configuration availability refers to a different saved workspace revision. Reload or reconcile the workspace, then refresh configurations.',
          },

          requiresRefresh: true,
        })

        return false
      }

      const active =
        preferredSelection !== null
          ? findServerRunConfiguration(
              catalog,
              preferredSelection,
            )
          : null

      publish({
        status: 'ready',

        catalog,

        activeConfigurationId:
          active?.configuration.id ?? null,

        error: null,

        requiresRefresh: false,
      })

      return true
    } catch (error) {
      if (
        request.signal.aborted
        || readRequest !== request
      ) {
        return false
      }

      readRequest = null

      publish({
        ...state,

        status: 'error',

        error: describeError(error),

        requiresRefresh: true,
      })

      return false
    }
  }

  async function refresh(): Promise<boolean> {
    if (mutationInProgress) {
      return false
    }

    return readCatalog()
  }

  // ==========================================================
  // 8. Active configuration selection
  // ==========================================================

  function select(
    configurationId: string | null,
  ): boolean {
    if (
      mutationInProgress
      || state.status !== 'ready'
      || state.requiresRefresh
      || state.catalog === null
      || !catalogMatchesWorkspace(
        state.catalog,
        workspace.getSnapshot(),
      )
    ) {
      return false
    }

    if (configurationId === null) {
      publish({
        ...state,

        activeConfigurationId: null,
      })

      return true
    }

    const selected =
      findServerRunConfiguration(
        state.catalog,
        configurationId,
      )

    if (!selected) {
      return false
    }

    publish({
      ...state,

      activeConfigurationId:
        selected.configuration.id,
    })

    return true
  }

  function clearError(): void {
    if (
      !mutationInProgress
      && !state.requiresRefresh
    ) {
      publish({
        ...state,

        error: null,
      })
    }
  }

  // ==========================================================
  // 9. Shared mutation lifecycle
  // ==========================================================

  async function executeMutation(
    operation: () => Promise<string | null>,
  ): Promise<ServerRunConfigurationMutationResult> {
    if (mutationInProgress) {
      return rejected(
        'Another configuration mutation is in progress.',
      )
    }

    mutationInProgress = true

    publish({
      ...state,

      status: 'mutating',

      error: null,
    })

    try {
      let preferredSelection: string | null

      try {
        preferredSelection = await operation()
      } catch (error) {
        const failure =
          describeError(error)

        const definitive =
          isDefinitiveRejection(failure)

        const requiresRefresh =
          !definitive
          || rejectionRequiresRefresh(failure)

        publish({
          ...state,

          status:
            requiresRefresh
              ? 'error'
              : 'ready',

          error: failure,

          requiresRefresh,
        })

        return definitive
          ? {
              status: 'rejected',

              error: failure,
            }
          : {
              status: 'uncertain',

              error: failure,
            }
      }

      // The mutation has been confirmed by the
      // server. A subsequent read failure does
      // not make the committed mutation unsuccessful.

      const refreshed =
        await readCatalog(
          preferredSelection,
        )

      return {
        status: 'committed',

        refreshed,
      }
    } finally {
      mutationInProgress = false
    }
  }

  // ==========================================================
  // 10. Create a persisted configuration
  // ==========================================================

  async function create(
    request: CreateServerRunConfigurationRequest,
  ): Promise<ServerRunConfigurationMutationResult> {
    const currentWorkspace =
      workspace.getSnapshot()

    if (
      mutationInProgress
      || !canCreateServerRunConfiguration(
        state,
        currentWorkspace,
      )
    ) {
      return rejected(
        'Configuration creation is currently unavailable.',
      )
    }

    const currentRevisionId =
      currentWorkspace.baseline?.revision?.id

    if (
      !currentRevisionId
      || !sameId(
        currentRevisionId,
        request.expectedRevisionId,
      )
    ) {
      return rejected(
        'The saved workspace changed. Review the configuration before creating it.',
      )
    }

    let draft

    try {
      draft =
        normalizeServerRunConfigurationDraft(
          request,
        )
    } catch (error) {
      return {
        status: 'rejected',

        error: describeError(error),
      }
    }

    if (
      !hasCommittedPythonFile(
        currentWorkspace,
        draft.entryPointFileId,
      )
    ) {
      return rejected(
        'Select an existing Python script from the committed workspace. Save new files first.',
      )
    }

    return executeMutation(async () => {
      const configuration =
        await mutations.create(
          projectId,
          {
            ...draft,

            expectedRevisionId:
              currentRevisionId,
          },
        )

      // Select the newly created configuration
      // after the authoritative catalog refresh.

      return configuration.id
    })
  }

  // ==========================================================
  // 11. Update a persisted configuration
  // ==========================================================

  async function update(
    identity: ServerRunConfigurationIdentity,

    request: UpdateServerRunConfigurationRequest,
  ): Promise<ServerRunConfigurationMutationResult> {
    const currentWorkspace =
      workspace.getSnapshot()

    if (
      mutationInProgress
      || !canMutateServerRunConfigurations(
        state,
        currentWorkspace,
      )
      || state.catalog === null
    ) {
      return rejected(
        'Configuration editing is currently unavailable.',
      )
    }

    const existing =
      findServerRunConfiguration(
        state.catalog,
        identity.id,
      )

    if (
      !existing
      || existing.configuration.version
        !== identity.version
      || request.expectedVersion
        !== identity.version
    ) {
      return rejected(
        'The configuration changed after editing began. Reopen it before saving.',
      )
    }

    const currentRevisionId =
      currentWorkspace.baseline?.revision?.id

    if (
      !currentRevisionId
      || !sameId(
        currentRevisionId,
        request.expectedRevisionId,
      )
    ) {
      return rejected(
        'The saved workspace changed. Review the configuration before updating it.',
      )
    }

    let draft

    try {
      draft =
        normalizeServerRunConfigurationDraft(
          request,
        )
    } catch (error) {
      return {
        status: 'rejected',

        error: describeError(error),
      }
    }

    const retainsExistingTarget =
      draft.entryPointFileId
      === existing.configuration.entryPointFileId

    if (
      !retainsExistingTarget
      && !hasCommittedPythonFile(
        currentWorkspace,
        draft.entryPointFileId,
      )
    ) {
      return rejected(
        'A changed entry point must reference a committed Python script.',
      )
    }

    const previousSelection =
      state.activeConfigurationId

    return executeMutation(async () => {
      await mutations.update(
        projectId,
        identity.id,
        {
          ...draft,

          expectedRevisionId:
            currentRevisionId,

          expectedVersion:
            identity.version,
        },
      )

      return previousSelection
    })
  }

  // ==========================================================
  // 12. Delete a persisted configuration
  // ==========================================================

  async function remove(
    identity: ServerRunConfigurationIdentity,
  ): Promise<ServerRunConfigurationMutationResult> {
    if (
      mutationInProgress
      || !canMutateServerRunConfigurations(
        state,
        workspace.getSnapshot(),
      )
      || state.catalog === null
    ) {
      return rejected(
        'Configuration deletion is currently unavailable.',
      )
    }

    const existing =
      findServerRunConfiguration(
        state.catalog,
        identity.id,
      )

    if (
      !existing
      || existing.configuration.version
        !== identity.version
    ) {
      return rejected(
        'The configuration changed. Refresh before deleting it.',
      )
    }

    // Deletion deliberately does not validate
    // whether the Python entry point still exists.

    const selection =
      state.activeConfigurationId !== null
      && sameId(
        state.activeConfigurationId,
        identity.id,
      )
        ? null
        : state.activeConfigurationId

    return executeMutation(async () => {
      await mutations.remove(
        projectId,
        {
          id: existing.configuration.id,

          version: identity.version,
        },
      )

      return selection
    })
  }

  // ==========================================================
  // 13. Public controller interface
  // ==========================================================

  return {
    getSnapshot,

    subscribe,

    refresh,

    cancelRead,

    select,

    create,

    update,

    remove,

    clearError,
  }
}

// ============================================================
// 14. React integration
// ============================================================

export function useServerRunConfigurations(
  projectId: string,

  workspace: RunConfigurationWorkspace,

  reader: RunConfigurationCatalogReader =
    researchRunConfigurationCatalog,

  mutations: ResearchRunConfigurationMutations =
    researchRunConfigurationMutations,
) {
  const getWorkspaceSnapshot =
    workspace.getSnapshot

  const subscribeWorkspace =
    workspace.subscribe

  // The server workspace hook returns a new wrapper
  // object on render. Depend on its stable controller
  // methods instead of the wrapper's object identity.

  const workspaceAccess =
    useMemo<RunConfigurationWorkspace>(
      () => ({
        getSnapshot: getWorkspaceSnapshot,

        subscribe: subscribeWorkspace,
      }),

      [
        getWorkspaceSnapshot,
        subscribeWorkspace,
      ],
    )

  const controller = useMemo(
    () =>
      createServerRunConfigurations(
        projectId,
        workspaceAccess,
        reader,
        mutations,
      ),

    [
      projectId,
      workspaceAccess,
      reader,
      mutations,
    ],
  )

  const state = useSyncExternalStore(
    controller.subscribe,

    controller.getSnapshot,

    controller.getSnapshot,
  )

  const workspaceState = useSyncExternalStore(
    workspaceAccess.subscribe,

    workspaceAccess.getSnapshot,

    workspaceAccess.getSnapshot,
  )

  const workspaceReady =
    workspaceState.baseline !== null

  const revisionId =
    workspaceState.baseline?.revision?.id ?? null

  const revisionNumber =
    workspaceState.baseline?.revision
      ?.revisionNumber ?? 0

  // Initial load and automatic refresh following
  // a committed save or historical restoration.
  //
  // Unsaved source changes do not trigger requests.

  useEffect(() => {
    if (workspaceReady) {
      void controller.refresh()
    }
  }, [
    controller,
    workspaceReady,
    revisionId,
    revisionNumber,
  ])

  useEffect(() => {
    return () => {
      controller.cancelRead()
    }
  }, [controller])

  const matchesWorkspace =
    catalogMatchesWorkspace(
      state.catalog,
      workspaceState,
    )

  const busy =
    state.status === 'loading'
    || state.status === 'mutating'

  const canMutate =
    canMutateServerRunConfigurations(
      state,
      workspaceState,
    )

  const canCreate =
    canCreateServerRunConfiguration(
      state,
      workspaceState,
    )

  const settings: ProjectExecutionSettings =
    state.catalog !== null
      ? projectServerRunSettings(
          state.catalog,
          state.activeConfigurationId,
        )
      : {
          activeConfigurationId: null,

          configurations: [],
        }

  return {
    ...state,

    settings,

    matchesWorkspace,

    busy,

    canMutate,

    canCreate,

    getSnapshot: controller.getSnapshot,

    subscribe: controller.subscribe,

    refresh: controller.refresh,

    select: controller.select,

    create: controller.create,

    update: controller.update,

    remove: controller.remove,

    clearError: controller.clearError,
  }
}

export type ServerRunConfigurations =
  ReturnType<typeof useServerRunConfigurations>