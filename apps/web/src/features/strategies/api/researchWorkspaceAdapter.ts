import {
  researchApi,
  ResearchApiError,
} from './researchApi'

import {
  validateResearchProject,
} from './researchProjectCatalog'

import {
  isValidWorkspace,
} from '../types/workspace'

import type {
  WorkspaceNode,
} from '../types/workspace'

import type {
  ResearchApiClient,
} from './researchApi'

import type {
  ResearchGuid,
  ResearchProjectResponse,
  ResearchWorkspaceRevisionResponse,
  ResearchWorkspaceNodeRequest,
  SaveResearchWorkspaceRequest,
} from './researchContracts'

// ============================================================
// 1. Workspace policies
// ============================================================

const MAX_WORKSPACE_NODES = 511

const MAX_FILE_BYTES = 2 * 1024 * 1024

const MAX_SOURCE_BYTES = 32 * 1024 * 1024

const MAX_COMPRESSED_BYTES = 8 * 1024 * 1024

const MAX_ARCHIVE_ENTRIES = 512

const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

const NODE_ID_PATTERN =
  /^[A-Za-z0-9_.:-]{1,128}$/

const ARCHIVE_DIGEST_PATTERN =
  /^sha256:[0-9a-f]{64}$/

import { nativeFileBytes } from '../types/nativeWorkspaceFiles'

const encoder = new TextEncoder()

// ============================================================
// 2. Public adapter types
// ============================================================

export interface ServerWorkspaceSnapshot {
  project: ResearchProjectResponse

  revision: ResearchWorkspaceRevisionResponse | null

  nodes: WorkspaceNode[]
}

export interface ServerWorkspaceSaveResult {
  project: ResearchProjectResponse

  revision: ResearchWorkspaceRevisionResponse

  nodes: WorkspaceNode[]

  createdNewRevision: boolean
}

export type ServerWorkspaceTransport = Pick<
  ResearchApiClient,
  'getWorkspace' | 'saveWorkspace'
>

// ============================================================
// 3. Validation helpers
// ============================================================

function isRecord(
  value: unknown,
): value is Record<string, unknown> {
  return (
    typeof value === 'object'
    && value !== null
    && !Array.isArray(value)
  )
}

function isGuid(
  value: unknown,
): value is string {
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

function isBoundedInteger(
  value: unknown,
  min: number,
  max: number,
): value is number {
  return (
    typeof value === 'number'
    && Number.isSafeInteger(value)
    && value >= min
    && value <= max
  )
}

function invalidResponse(
  message: string,
): ResearchApiError {
  return new ResearchApiError(
    0,
    'INVALID_WORKSPACE_RESPONSE',
    message,
  )
}

function invalidRequest(
  message: string,
): ResearchApiError {
  return new ResearchApiError(
    0,
    'INVALID_WORKSPACE_REQUEST',
    message,
  )
}

function assertProjectId(
  value: unknown,
): asserts value is ResearchGuid {
  if (!isGuid(value)) {
    throw invalidRequest(
      'A valid server research project ID is required.',
    )
  }
}

/**
 * TextEncoder replaces isolated UTF-16 surrogate code units.
 *
 * Reject them explicitly instead of silently changing
 * user source code during UTF-8 encoding.
 */
function hasValidUnicode(value: string): boolean {
  for (let index = 0; index < value.length; index++) {
    const code = value.charCodeAt(index)

    if (code >= 0xd800 && code <= 0xdbff) {
      const next = value.charCodeAt(index + 1)

      if (!(next >= 0xdc00 && next <= 0xdfff)) {
        return false
      }

      index++
    } else if (code >= 0xdc00 && code <= 0xdfff) {
      return false
    }
  }

  return true
}

// ============================================================
// 4. Editor workspace compatibility
// ============================================================

/**
 * Validate the structure and the basic source limits shared
 * with the backend.
 *
 * The backend remains authoritative for Unicode case folding,
 * portable paths, ZIP integrity and archive compression.
 */
function validateEditorNodes(
  nodes: unknown,
  failure: (message: string) => ResearchApiError,
): WorkspaceNode[] {
  if (
    !Array.isArray(nodes)
    || nodes.length > MAX_WORKSPACE_NODES
  ) {
    throw failure(
      'The workspace contains an invalid number of nodes.',
    )
  }

  if (!isValidWorkspace(nodes)) {
    throw failure(
      'The workspace contains an invalid file hierarchy.',
    )
  }

  let totalBytes = 0

  for (const node of nodes) {
    if (
      !NODE_ID_PATTERN.test(node.id)
      || (
        node.parentId !== null
        && !NODE_ID_PATTERN.test(node.parentId)
      )
    ) {
      throw failure(
        `Invalid workspace node identifier: ${node.id}.`,
      )
    }

    if (
      !hasValidUnicode(node.name)
      || node.name.normalize('NFC') !== node.name
      || encoder.encode(node.name).byteLength > 128
    ) {
      throw failure(
        `Invalid workspace name: ${node.name}.`,
      )
    }

    if (node.kind === 'file') {
      if (!node.binary && !hasValidUnicode(node.content)) {
        throw failure(
          `Invalid Unicode source content: ${node.name}.`,
        )
      }

      const bytes =
        (() => { try { return node.binary ? nativeFileBytes(node).byteLength : encoder.encode(node.content).byteLength } catch { throw failure('Invalid native binary content: ' + node.name) } })()

      if (bytes > MAX_FILE_BYTES) {
        throw failure(
          `File exceeds the 2 MiB limit: ${node.name}.`,
        )
      }

      totalBytes += bytes

      if (totalBytes > MAX_SOURCE_BYTES) {
        throw failure(
          'Workspace source exceeds the 32 MiB limit.',
        )
      }
    }
  }

  return nodes
}

// ============================================================
// 5. HTTP nodes -> existing editor nodes
// ============================================================

/**
 * Convert backend workspace content to the existing
 * Monaco-compatible WorkspaceNode representation.
 *
 * Never mutate or retain references to the original
 * HTTP node objects.
 */
export function decodeServerWorkspaceNodes(
  value: unknown,
): WorkspaceNode[] {
  if (
    !Array.isArray(value)
    || value.length > MAX_WORKSPACE_NODES
  ) {
    throw invalidResponse(
      'The server returned an invalid workspace node list.',
    )
  }

  const nodes: WorkspaceNode[] = value.map(
    (node): WorkspaceNode => {
      if (
        !isRecord(node)
        || typeof node.id !== 'string'
        || typeof node.name !== 'string'
        || !(
          node.parentId === null
          || typeof node.parentId === 'string'
        )
      ) {
        throw invalidResponse(
          'The server returned an invalid workspace node.',
        )
      }

      const identity = {
        id: node.id,
        parentId: node.parentId,
        name: node.name,
      }

      if (
        (node.kind === 'file' || node.kind === 'binary')
        && typeof node.content === 'string'
      ) {
        return {
          ...identity,
          kind: 'file',
          ...(node.kind === 'binary' ? { binary: true as const } : {}),
          content: node.content,
        }
      }

      if (
        node.kind === 'folder'
        && node.content === null
      ) {
        return {
          ...identity,
          kind: 'folder',
        }
      }

      throw invalidResponse(
        'The server returned an invalid node kind or content.',
      )
    },
  )

  return validateEditorNodes(
    nodes,
    invalidResponse,
  )
}

// ============================================================
// 6. Editor nodes -> HTTP save nodes
// ============================================================

/**
 * Folder content must explicitly be null.
 *
 * The backend's strict request deserializer rejects
 * missing required JSON properties and unknown members.
 */
export function encodeServerWorkspaceNodes(
  nodes: WorkspaceNode[],
): ResearchWorkspaceNodeRequest[] {
  const validated = validateEditorNodes(
    nodes,
    invalidRequest,
  )

  return validated.map(
    (node): ResearchWorkspaceNodeRequest => {
      const identity = {
        id: node.id,
        parentId: node.parentId,
        name: node.name,
      }

      if (node.kind === 'folder') {
        return {
          ...identity,
          kind: 'folder',
          content: null,
        }
      }

      return {
        ...identity,
        kind: node.binary ? 'binary' : 'file',
        content: node.content,
      }
    },
  )
}

// ============================================================
// 7. Workspace equality
// ============================================================

/**
 * Compare logical source snapshots.
 *
 * Array ordering is intentionally ignored because the
 * backend compares nodes by their stable identifiers.
 */
export function areWorkspaceNodesEqual(
  left: readonly WorkspaceNode[],
  right: readonly WorkspaceNode[],
): boolean {
  if (left.length !== right.length) {
    return false
  }

  const rightById = new Map(
    right.map((node) => [node.id, node]),
  )

  if (rightById.size !== right.length) {
    return false
  }

  const seen = new Set<string>()

  for (const node of left) {
    if (seen.has(node.id)) {
      return false
    }

    seen.add(node.id)

    const candidate = rightById.get(node.id)

    if (
      !candidate
      || candidate.kind !== node.kind
      || candidate.name !== node.name
      || candidate.parentId !== node.parentId
    ) {
      return false
    }

    if (node.kind === 'file') {
      if (
        candidate.kind !== 'file'
        || candidate.binary !== node.binary
        || candidate.content !== node.content
      ) {
        return false
      }
    }
  }

  return true
}

// ============================================================
// 8. Revision metadata validation
// ============================================================

export function validateWorkspaceRevision(
  value: unknown,
): ResearchWorkspaceRevisionResponse {
  if (!isRecord(value)) {
    throw invalidResponse(
      'The server returned invalid revision metadata.',
    )
  }

  if (
    !isGuid(value.id)
    || !isGuid(value.projectId)
  ) {
    throw invalidResponse(
      'The server returned invalid revision identifiers.',
    )
  }

  if (
    !isBoundedInteger(
      value.revisionNumber,
      1,
      Number.MAX_SAFE_INTEGER,
    )
  ) {
    throw invalidResponse(
      'The server returned an invalid revision number.',
    )
  }

  if (value.formatVersion !== '1.0' && value.formatVersion !== '2.0') {
    throw invalidResponse(
      'The workspace archive format is unsupported.',
    )
  }

  if (
    typeof value.archiveDigest !== 'string'
    || !ARCHIVE_DIGEST_PATTERN.test(value.archiveDigest)
  ) {
    throw invalidResponse(
      'The server returned an invalid archive digest.',
    )
  }

  if (
    !isBoundedInteger(
      value.compressedSizeBytes,
      1,
      MAX_COMPRESSED_BYTES,
    )
    || !isBoundedInteger(
      value.uncompressedSizeBytes,
      1,
      MAX_SOURCE_BYTES,
    )
    || !isBoundedInteger(
      value.entryCount,
      1,
      MAX_ARCHIVE_ENTRIES,
    )
  ) {
    throw invalidResponse(
      'The server returned invalid archive size metadata.',
    )
  }

  if (
    value.uncompressedSizeBytes
    > value.compressedSizeBytes * 100
  ) {
    throw invalidResponse(
      'The archive compression ratio is invalid.',
    )
  }

  if (
    typeof value.createdAtUtc !== 'string'
    || !Number.isFinite(Date.parse(value.createdAtUtc))
  ) {
    throw invalidResponse(
      'The server returned an invalid revision timestamp.',
    )
  }

  return {
    id: value.id,
    projectId: value.projectId,

    revisionNumber: value.revisionNumber,

    formatVersion: value.formatVersion,
    archiveDigest: value.archiveDigest,

    compressedSizeBytes: value.compressedSizeBytes,
    uncompressedSizeBytes: value.uncompressedSizeBytes,

    entryCount: value.entryCount,
    createdAtUtc: value.createdAtUtc,
  }
}

// ============================================================
// 9. Project and revision consistency
// ============================================================

function assertMatchingProject(
  project: ResearchProjectResponse,
  expectedProjectId: ResearchGuid,
): void {
  if (!sameGuid(project.id, expectedProjectId)) {
    throw invalidResponse(
      'The server returned a different research project.',
    )
  }
}

function assertCurrentRevision(
  project: ResearchProjectResponse,
  revision: ResearchWorkspaceRevisionResponse,
): void {
  if (
    !sameGuid(project.id, revision.projectId)
    || project.currentRevisionId === null
    || !sameGuid(project.currentRevisionId, revision.id)
    || project.currentRevisionNumber
      !== revision.revisionNumber
  ) {
    throw invalidResponse(
      'The workspace revision does not match the project.',
    )
  }
}

// ============================================================
// 10. Decode a loaded workspace
// ============================================================

export function decodeServerWorkspace(
  value: unknown,
  expectedProjectId: ResearchGuid,
): ServerWorkspaceSnapshot {
  if (
    !isRecord(value)
    || !isRecord(value.workspace)
  ) {
    throw invalidResponse(
      'The server returned an invalid workspace response.',
    )
  }

  const project =
    validateResearchProject(value.project)

  assertMatchingProject(
    project,
    expectedProjectId,
  )

  const nodes = decodeServerWorkspaceNodes(
    value.workspace.nodes,
  )

  // A legacy persisted project may not have a revision yet.
  if (value.revision === null) {
    if (
      project.currentRevisionId !== null
      || project.currentRevisionNumber !== 0
      || nodes.length !== 0
    ) {
      throw invalidResponse(
        'A project without a revision must have an empty workspace.',
      )
    }

    return {
      project,
      revision: null,
      nodes,
    }
  }

  const revision = validateWorkspaceRevision(
    value.revision,
  )

  assertCurrentRevision(
    project,
    revision,
  )

  return {
    project,
    revision,
    nodes,
  }
}

// ============================================================
// 11. Create a complete save request
// ============================================================

export function createWorkspaceSaveRequest(
  expectedRevisionId: ResearchGuid | null,
  nodes: WorkspaceNode[],
): SaveResearchWorkspaceRequest {
  if (
    expectedRevisionId !== null
    && !isGuid(expectedRevisionId)
  ) {
    throw invalidRequest(
      'A valid expected workspace revision is required.',
    )
  }

  return {
    expectedRevisionId,

    workspace: {
      nodes: encodeServerWorkspaceNodes(nodes),
    },
  }
}

// ============================================================
// 12. Validate a save receipt
// ============================================================

export function decodeWorkspaceSaveResult(
  value: unknown,
  baseline: ServerWorkspaceSnapshot,
  submittedNodes: WorkspaceNode[],
): ServerWorkspaceSaveResult {
  if (
    !isRecord(value)
    || typeof value.createdNewRevision !== 'boolean'
  ) {
    throw invalidResponse(
      'The server returned an invalid workspace save receipt.',
    )
  }

  const project =
    validateResearchProject(value.project)

  const revision =
    validateWorkspaceRevision(value.revision)

  assertMatchingProject(
    project,
    baseline.project.id,
  )

  assertCurrentRevision(
    project,
    revision,
  )

  if (project.version < baseline.project.version) {
    throw invalidResponse(
      'The server returned an outdated project version.',
    )
  }

  const previousRevision = baseline.revision

  const previousNumber =
    previousRevision?.revisionNumber ?? 0

  if (value.createdNewRevision) {
    if (
      revision.revisionNumber !== previousNumber + 1
      || (
        previousRevision
        && sameGuid(revision.id, previousRevision.id)
      )
    ) {
      throw invalidResponse(
        'The saved workspace revision did not advance correctly.',
      )
    }
  } else {
    if (
      previousRevision === null
      || !sameGuid(revision.id, previousRevision.id)
      || revision.revisionNumber !== previousNumber
      || revision.archiveDigest !== previousRevision.archiveDigest
      || !areWorkspaceNodesEqual(
        baseline.nodes,
        submittedNodes,
      )
    ) {
      throw invalidResponse(
        'The no-op save receipt is inconsistent with the baseline.',
      )
    }
  }

  return {
    project,
    revision,

    // The backend save receipt does not contain source nodes.
    // Preserve the exact submitted snapshot.
    nodes: decodeServerWorkspaceNodes(
      encodeServerWorkspaceNodes(submittedNodes),
    ),

    createdNewRevision: value.createdNewRevision,
  }
}

// ============================================================
// 13. Workspace adapter service
// ============================================================

export function createResearchWorkspaceAdapter(
  api: ServerWorkspaceTransport = researchApi,
) {
  return {
    async load(
      projectId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ServerWorkspaceSnapshot> {
      assertProjectId(projectId)

      signal?.throwIfAborted()

      const response = await api.getWorkspace(
        projectId,
        signal,
      )

      signal?.throwIfAborted()

      return decodeServerWorkspace(
        response,
        projectId,
      )
    },

    async save(
      baseline: ServerWorkspaceSnapshot,
      nodes: WorkspaceNode[],
      signal?: AbortSignal,
    ): Promise<ServerWorkspaceSaveResult> {
      assertProjectId(baseline.project.id)

      signal?.throwIfAborted()

      // Verify that the baseline revision belongs
      // to the project being modified.
      if (baseline.revision) {
        assertCurrentRevision(
          baseline.project,
          baseline.revision,
        )
      } else if (
        baseline.project.currentRevisionId !== null
        || baseline.project.currentRevisionNumber !== 0
        || baseline.nodes.length !== 0
      ) {
        throw invalidRequest(
          'The workspace baseline is inconsistent.',
        )
      }

      // Capture the previous saved source and the outgoing
      // working copy before awaiting the HTTP response.
      const capturedBaseline: ServerWorkspaceSnapshot = {
        project: { ...baseline.project },

        revision: baseline.revision
          ? { ...baseline.revision }
          : null,

        nodes: baseline.nodes.map(
          (node) => ({ ...node }),
        ),
      }

      const request = createWorkspaceSaveRequest(
        capturedBaseline.revision?.id ?? null,
        nodes,
      )

      const submittedNodes =
        decodeServerWorkspaceNodes(
          request.workspace.nodes,
        )

      const response = await api.saveWorkspace(
        capturedBaseline.project.id,
        request,
        signal,
      )

      return decodeWorkspaceSaveResult(
        response,
        capturedBaseline,
        submittedNodes,
      )
    },
  }
}

// ============================================================
// 14. Production adapter
// ============================================================

export type ResearchWorkspaceAdapter =
  ReturnType<typeof createResearchWorkspaceAdapter>

export const researchWorkspaceAdapter =
  createResearchWorkspaceAdapter()