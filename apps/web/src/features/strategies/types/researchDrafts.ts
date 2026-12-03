import {
  isValidWorkspace,
} from './workspace'

import type {
  WorkspaceNode,
} from './workspace'

// ============================================================
// 1. Database configuration
// ============================================================

export const RESEARCH_DRAFT_DATABASE =
  'quantdesk-research-drafts'

const DATABASE_VERSION = 1

const STORE_NAME = 'drafts'

const PROJECT_INDEX = 'byOwnerAndProject'

const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

// ============================================================
// 2. Public draft contracts
// ============================================================

export interface ResearchDraftScope {
  ownerId: string
  projectId: string
}

export interface ResearchDraftIdentity
  extends ResearchDraftScope {
  draftId: string
}

export interface ResearchDraftContent {
  baseRevisionId: string | null
  baseRevisionNumber: number

  nodes: WorkspaceNode[]
}

export interface ResearchDraft
  extends ResearchDraftIdentity,
    ResearchDraftContent {
  schemaVersion: 1

  generation: number

  updatedAtUtc: string
}

export type ResearchDraftErrorCode =
  | 'INVALID_DRAFT'
  | 'DRAFT_GENERATION_CONFLICT'
  | 'DRAFT_STORAGE_UNAVAILABLE'
  | 'DRAFT_DATABASE_BLOCKED'
  | 'DRAFT_STORAGE_FAILURE'

export class ResearchDraftError extends Error {
  constructor(
    public readonly code: ResearchDraftErrorCode,
    message: string,
    public readonly originalError?: unknown,
  ) {
    super(message)
    this.name = 'ResearchDraftError'
  }
}

// ============================================================
// 3. Validation helpers
// ============================================================

function invalidDraft(
  message: string,
): never {
  throw new ResearchDraftError(
    'INVALID_DRAFT',
    message,
  )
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

function isGuid(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && GUID_PATTERN.test(value)
    && value !== EMPTY_GUID
  )
}

function isNonNegativeInteger(
  value: unknown,
): value is number {
  return (
    typeof value === 'number'
    && Number.isSafeInteger(value)
    && value >= 0
  )
}

function isGeneration(
  value: unknown,
): value is number {
  return (
    isNonNegativeInteger(value)
    && value > 0
  )
}

function normalizeScope(
  scope: ResearchDraftScope,
): ResearchDraftScope {
  if (
    typeof scope.ownerId !== 'string'
    || !scope.ownerId
    || scope.ownerId.trim() !== scope.ownerId
  ) {
    return invalidDraft(
      'A valid draft owner is required.',
    )
  }

  if (!isGuid(scope.projectId)) {
    return invalidDraft(
      'A valid server project identifier is required.',
    )
  }

  return {
    ownerId: scope.ownerId,
    projectId: scope.projectId.toLowerCase(),
  }
}

function normalizeIdentity(
  identity: ResearchDraftIdentity,
): ResearchDraftIdentity {
  const scope = normalizeScope(identity)

  if (!isGuid(identity.draftId)) {
    return invalidDraft(
      'A valid draft identifier is required.',
    )
  }

  return {
    ...scope,
    draftId: identity.draftId.toLowerCase(),
  }
}

// ============================================================
// 4. Source snapshot validation
// ============================================================

/**
 * Recovery drafts preserve editable source, including
 * source that may currently fail server archive validation.
 *
 * Do not impose the backend's compressed archive limits,
 * file byte limits or Unicode normalization requirements here.
 */
function cloneDraftNodes(
  value: unknown,
): WorkspaceNode[] {
  if (!isValidWorkspace(value)) {
    return invalidDraft(
      'The draft contains an invalid file hierarchy.',
    )
  }

  return value.map((node) => {
    const identity = {
      id: node.id,
      parentId: node.parentId,
      name: node.name,
    }

    if (node.kind === 'file') {
      return {
        ...identity,
        kind: 'file',
        content: node.content,
      }
    }

    return {
      ...identity,
      kind: 'folder',
    }
  })
}

function validateContent(
  value: unknown,
): ResearchDraftContent {
  if (!isRecord(value)) {
    return invalidDraft(
      'Invalid draft content.',
    )
  }

  if (
    !isNonNegativeInteger(
      value.baseRevisionNumber,
    )
  ) {
    return invalidDraft(
      'Invalid draft base revision number.',
    )
  }

  if (
    value.baseRevisionNumber === 0
    && value.baseRevisionId !== null
  ) {
    return invalidDraft(
      'An unsaved workspace cannot have a base revision ID.',
    )
  }

  if (
    value.baseRevisionNumber > 0
    && !isGuid(value.baseRevisionId)
  ) {
    return invalidDraft(
      'The draft requires a valid base revision ID.',
    )
  }

  if (
    value.baseRevisionId !== null
    && !isGuid(value.baseRevisionId)
  ) {
    return invalidDraft(
      'Invalid draft base revision ID.',
    )
  }

  return {
    baseRevisionId:
      value.baseRevisionId === null
        ? null
        : value.baseRevisionId.toLowerCase(),

    baseRevisionNumber:
      value.baseRevisionNumber,

    nodes: cloneDraftNodes(value.nodes),
  }
}

// ============================================================
// 5. Stored draft validation
// ============================================================

export function validateResearchDraft(
  value: unknown,
): ResearchDraft {
  if (
    !isRecord(value)
    || value.schemaVersion !== 1
  ) {
    return invalidDraft(
      'Unsupported research draft format.',
    )
  }

  if (
    typeof value.ownerId !== 'string'
    || !isGuid(value.projectId)
    || !isGuid(value.draftId)
  ) {
    return invalidDraft(
      'Invalid stored draft identity.',
    )
  }

  if (!isGeneration(value.generation)) {
    return invalidDraft(
      'Invalid draft generation.',
    )
  }

  if (
    typeof value.updatedAtUtc !== 'string'
    || !Number.isFinite(
      Date.parse(value.updatedAtUtc),
    )
  ) {
    return invalidDraft(
      'Invalid draft timestamp.',
    )
  }

  const identity = normalizeIdentity({
    ownerId: value.ownerId,
    projectId: value.projectId,
    draftId: value.draftId,
  })

  return {
    schemaVersion: 1,

    ...identity,

    ...validateContent(value),

    generation: value.generation,

    updatedAtUtc: value.updatedAtUtc,
  }
}

// ============================================================
// 6. Draft identity construction
// ============================================================

/**
 * A fresh editor recovery session receives its own draft ID.
 *
 * Never derive the draft ID from the project ID alone:
 * multiple browser tabs may edit the same server project.
 */
export function createResearchDraftIdentity(
  ownerId: string,
  projectId: string,
): ResearchDraftIdentity {
  return normalizeIdentity({
    ownerId,
    projectId,
    draftId: crypto.randomUUID(),
  })
}

function draftKey(
  identity: ResearchDraftIdentity,
): string[] {
  return [
    identity.ownerId,
    identity.projectId,
    identity.draftId,
  ]
}

function assertMatchingIdentity(
  draft: ResearchDraft,
  identity: ResearchDraftIdentity,
): void {
  if (
    draft.ownerId !== identity.ownerId
    || draft.projectId !== identity.projectId
    || draft.draftId !== identity.draftId
  ) {
    invalidDraft(
      'Stored draft identity does not match its key.',
    )
  }
}

// ============================================================
// 7. IndexedDB connection
// ============================================================

function openDatabase(
  factory: IDBFactory,
): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = factory.open(
      RESEARCH_DRAFT_DATABASE,
      DATABASE_VERSION,
    )

    let blocked = false

    request.onupgradeneeded = () => {
      const database = request.result

      if (
        !database.objectStoreNames.contains(
          STORE_NAME,
        )
      ) {
        const store = database.createObjectStore(
          STORE_NAME,
          {
            keyPath: [
              'ownerId',
              'projectId',
              'draftId',
            ],
          },
        )

        store.createIndex(
          PROJECT_INDEX,
          [
            'ownerId',
            'projectId',
          ],
          {
            unique: false,
          },
        )
      }
    }

    request.onblocked = () => {
      blocked = true

      reject(
        new ResearchDraftError(
          'DRAFT_DATABASE_BLOCKED',
          'The research draft database is blocked by another browser connection.',
        ),
      )
    }

    request.onerror = () => {
      reject(
        new ResearchDraftError(
          'DRAFT_STORAGE_FAILURE',
          'The research draft database could not be opened.',
          request.error,
        ),
      )
    }

    request.onsuccess = () => {
      const database = request.result

      if (blocked) {
        database.close()
        return
      }

      database.onversionchange = () => {
        database.close()
      }

      resolve(database)
    }
  })
}

// ============================================================
// 8. Atomic transaction infrastructure
// ============================================================

type TransactionAction<T> = (
  store: IDBObjectStore,
  finish: (value: T) => void,
  fail: (error: unknown) => void,
) => void

/**
 * Resolve writes only after the entire transaction
 * has committed, not merely when put() succeeds.
 */
async function runTransaction<T>(
  factory: IDBFactory,
  mode: IDBTransactionMode,
  action: TransactionAction<T>,
): Promise<T> {
  const database = await openDatabase(factory)

  try {
    return await new Promise<T>(
      (resolve, reject) => {
        const transaction = database.transaction(
          STORE_NAME,
          mode,
        )

        const store = transaction.objectStore(
          STORE_NAME,
        )

        let result!: T
        let completed = false
        let failure: unknown

        function finish(value: T): void {
          result = value
          completed = true
        }

        function fail(error: unknown): void {
          failure = error

          try {
            transaction.abort()
          } catch {
            reject(error)
          }
        }

        transaction.oncomplete = () => {
          if (!completed) {
            reject(
              new ResearchDraftError(
                'DRAFT_STORAGE_FAILURE',
                'The draft transaction returned no result.',
              ),
            )
            return
          }

          resolve(result)
        }

        transaction.onabort = () => {
          reject(
            failure
            ?? new ResearchDraftError(
              'DRAFT_STORAGE_FAILURE',
              'The research draft transaction failed.',
              transaction.error,
            ),
          )
        }

        try {
          action(
            store,
            finish,
            fail,
          )
        } catch (error) {
          fail(error)
        }
      },
    )
  } finally {
    database.close()
  }
}

function onRequestSuccess<T>(
  request: IDBRequest<T>,
  handler: (result: T) => void,
  fail: (error: unknown) => void,
): void {
  request.onsuccess = () => {
    try {
      handler(request.result)
    } catch (error) {
      fail(error)
    }
  }

  // Request errors automatically abort the transaction.
}

// ============================================================
// 9. Draft repository
// ============================================================

export function createResearchDraftRepository(
  factory?: IDBFactory,
  now: () => Date = () => new Date(),
) {
  function getFactory(): IDBFactory {
    const resolved =
      factory ?? globalThis.indexedDB

    if (!resolved) {
      throw new ResearchDraftError(
        'DRAFT_STORAGE_UNAVAILABLE',
        'IndexedDB recovery storage is unavailable.',
      )
    }

    return resolved
  }

  function execute<T>(
    mode: IDBTransactionMode,
    action: TransactionAction<T>,
  ): Promise<T> {
    return runTransaction(
      getFactory(),
      mode,
      action,
    )
  }

  // ----------------------------------------------------------
  // Retrieve a specific draft
  // ----------------------------------------------------------

  async function get(
    identity: ResearchDraftIdentity,
  ): Promise<ResearchDraft | null> {
    const normalized =
      normalizeIdentity(identity)

    return execute<ResearchDraft | null>(
      'readonly',

      (store, finish, fail) => {
        const request = store.get(
          draftKey(normalized),
        )

        onRequestSuccess(
          request,

          (value) => {
            if (value === undefined) {
              finish(null)
              return
            }

            const draft =
              validateResearchDraft(value)

            assertMatchingIdentity(
              draft,
              normalized,
            )

            finish(draft)
          },

          fail,
        )
      },
    )
  }

  // ----------------------------------------------------------
  // Discover recovery drafts for one project
  // ----------------------------------------------------------

  async function list(
    scope: ResearchDraftScope,
  ): Promise<ResearchDraft[]> {
    const normalized =
      normalizeScope(scope)

    return execute<ResearchDraft[]>(
      'readonly',

      (store, finish, fail) => {
        const request = store
          .index(PROJECT_INDEX)
          .getAll([
            normalized.ownerId,
            normalized.projectId,
          ])

        onRequestSuccess(
          request,

          (values) => {
            const drafts = values.map(
              validateResearchDraft,
            )

            for (const draft of drafts) {
              if (
                draft.ownerId !== normalized.ownerId
                || draft.projectId !== normalized.projectId
              ) {
                invalidDraft(
                  'A recovery draft was returned outside the requested scope.',
                )
              }
            }

            drafts.sort(
              (left, right) =>
                Date.parse(right.updatedAtUtc)
                - Date.parse(left.updatedAtUtc)
                || left.draftId.localeCompare(
                  right.draftId,
                ),
            )

            finish(drafts)
          },

          fail,
        )
      },
    )
  }

  // ----------------------------------------------------------
  // Create or update a recovery draft
  // ----------------------------------------------------------

  /**
   * expectedGeneration === null:
   *   Create a draft that does not already exist.
   *
   * expectedGeneration === number:
   *   Replace exactly the observed draft generation.
   *
   * Both the comparison and write occur within the
   * same atomic IndexedDB readwrite transaction.
   */
  async function save(
    identity: ResearchDraftIdentity,
    content: ResearchDraftContent,
    expectedGeneration: number | null,
  ): Promise<ResearchDraft> {
    const normalized =
      normalizeIdentity(identity)

    if (
      expectedGeneration !== null
      && !isGeneration(expectedGeneration)
    ) {
      return invalidDraft(
        'Invalid expected draft generation.',
      )
    }

    // Capture source before any asynchronous operation.
    const capturedContent =
      validateContent(content)

    return execute<ResearchDraft>(
      'readwrite',

      (store, finish, fail) => {
        const request = store.get(
          draftKey(normalized),
        )

        onRequestSuccess(
          request,

          (value) => {
            const previous =
              value === undefined
                ? null
                : validateResearchDraft(value)

            if (previous) {
              assertMatchingIdentity(
                previous,
                normalized,
              )
            }

            const actualGeneration =
              previous?.generation ?? null

            if (
              actualGeneration !== expectedGeneration
            ) {
              throw new ResearchDraftError(
                'DRAFT_GENERATION_CONFLICT',
                'The recovery draft has changed.',
              )
            }

            const nextGeneration =
              (actualGeneration ?? 0) + 1

            if (!isGeneration(nextGeneration)) {
              invalidDraft(
                'Draft generation limit exceeded.',
              )
            }

            const next = validateResearchDraft({
              schemaVersion: 1,

              ...normalized,

              ...capturedContent,

              generation: nextGeneration,

              updatedAtUtc:
                now().toISOString(),
            })

            const writeRequest =
              store.put(next)

            onRequestSuccess(
              writeRequest,
              () => finish(next),
              fail,
            )
          },

          fail,
        )
      },
    )
  }

  // ----------------------------------------------------------
  // Explicit generation-aware draft deletion
  // ----------------------------------------------------------

  async function remove(
    identity: ResearchDraftIdentity,
    expectedGeneration: number,
  ): Promise<boolean> {
    const normalized =
      normalizeIdentity(identity)

    if (!isGeneration(expectedGeneration)) {
      return invalidDraft(
        'Invalid expected draft generation.',
      )
    }

    return execute<boolean>(
      'readwrite',

      (store, finish, fail) => {
        const request = store.get(
          draftKey(normalized),
        )

        onRequestSuccess(
          request,

          (value) => {
            if (value === undefined) {
              finish(false)
              return
            }

            const draft =
              validateResearchDraft(value)

            assertMatchingIdentity(
              draft,
              normalized,
            )

            if (
              draft.generation !== expectedGeneration
            ) {
              throw new ResearchDraftError(
                'DRAFT_GENERATION_CONFLICT',
                'The recovery draft has changed and cannot be deleted safely.',
              )
            }

            const deletion =
              store.delete(
                draftKey(normalized),
              )

            onRequestSuccess(
              deletion,
              () => finish(true),
              fail,
            )
          },

          fail,
        )
      },
    )
  }

  return {
    get,
    list,
    save,
    remove,
  }
}

// ============================================================
// 10. Production repository
// ============================================================

export type ResearchDraftRepository =
  ReturnType<typeof createResearchDraftRepository>

export const researchDraftRepository =
  createResearchDraftRepository()