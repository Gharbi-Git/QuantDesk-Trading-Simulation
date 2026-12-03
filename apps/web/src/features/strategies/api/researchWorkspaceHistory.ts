import {
  researchApi,
  ResearchApiError,
} from './researchApi'

import type {
  ResearchApiClient,
} from './researchApi'

import {
  decodeServerWorkspaceNodes,
  validateWorkspaceRevision,
} from './researchWorkspaceAdapter'

import type {
  ResearchWorkspaceRevisionResponse,
} from './researchContracts'

import type {
  WorkspaceNode,
} from '../types/workspace'

const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

export interface HistoricalWorkspaceSnapshot {
  revision: ResearchWorkspaceRevisionResponse
  nodes: WorkspaceNode[]
}

export type WorkspaceHistoryTransport = Pick<
  ResearchApiClient,
  'getRevision'
>

function isGuid(value: unknown): value is string {
  return (
    typeof value === 'string'
    && GUID_PATTERN.test(value)
    && value !== EMPTY_GUID
  )
}

function sameGuid(
  left: string,
  right: string,
): boolean {
  return left.toLowerCase() === right.toLowerCase()
}

function isRecord(
  value: unknown,
): value is Record<string, unknown> {
  return (
    typeof value === 'object'
    && value !== null
    && !Array.isArray(value)
  )
}

function assertIdentifiers(
  projectId: string,
  revisionId: string,
): void {
  if (
    !isGuid(projectId)
    || !isGuid(revisionId)
  ) {
    throw new ResearchApiError(
      0,
      'INVALID_HISTORY_REQUEST',
      'Valid project and revision identifiers are required.',
    )
  }
}

function invalidResponse(
  message: string,
): never {
  throw new ResearchApiError(
    0,
    'INVALID_HISTORY_RESPONSE',
    message,
  )
}

// ============================================================
// Historical workspace response validation
// ============================================================

export function decodeHistoricalWorkspace(
  value: unknown,
  projectId: string,
  revisionId: string,
): HistoricalWorkspaceSnapshot {
  assertIdentifiers(
    projectId,
    revisionId,
  )

  if (
    !isRecord(value)
    || !isRecord(value.workspace)
  ) {
    return invalidResponse(
      'Invalid historical workspace response.',
    )
  }

  const revision =
    validateWorkspaceRevision(
      value.revision,
    )

  if (
    !sameGuid(
      revision.projectId,
      projectId,
    )
  ) {
    return invalidResponse(
      'The historical revision belongs to another project.',
    )
  }

  if (
    !sameGuid(
      revision.id,
      revisionId,
    )
  ) {
    return invalidResponse(
      'The server returned a different historical revision.',
    )
  }

  const nodes =
    decodeServerWorkspaceNodes(
      value.workspace.nodes,
    )

  return {
    revision,
    nodes,
  }
}

// ============================================================
// Historical workspace adapter
// ============================================================

export function createResearchWorkspaceHistory(
  api: WorkspaceHistoryTransport = researchApi,
) {
  return {
    async loadRevision(
      projectId: string,
      revisionId: string,
      signal?: AbortSignal,
    ): Promise<HistoricalWorkspaceSnapshot> {
      assertIdentifiers(
        projectId,
        revisionId,
      )

      signal?.throwIfAborted()

      const response = await api.getRevision(
        projectId,
        revisionId,
        signal,
      )

      signal?.throwIfAborted()

      return decodeHistoricalWorkspace(
        response,
        projectId,
        revisionId,
      )
    },
  }
}

export type ResearchWorkspaceHistory =
  ReturnType<typeof createResearchWorkspaceHistory>

export const researchWorkspaceHistory =
  createResearchWorkspaceHistory()