import {
  researchApi,
  ResearchApiError,
} from './researchApi'

import type {
  ResearchApiClient,
} from './researchApi'

import type {
  ResearchBlueprintResponse,
} from './researchContracts'

// ============================================================
// 1. Public contracts
// ============================================================

export type ResearchBlueprintCatalogTransport = Pick<
  ResearchApiClient,
  'listBlueprints' | 'getBlueprint'
>

export type ResearchBlueprintIdentity = Pick<
  ResearchBlueprintResponse,
  'identifier' | 'version'
>

type BlueprintIdentifier =
  ResearchBlueprintResponse['identifier']

type BlueprintComplexity =
  ResearchBlueprintResponse['complexity']

type BlueprintNodes =
  ResearchBlueprintResponse['nodes']

// ============================================================
// 2. Validation helpers
// ============================================================

function invalidResponse(
  message: string,
): never {
  throw new ResearchApiError(
    0,
    'INVALID_BLUEPRINT_RESPONSE',
    message,
  )
}

function invalidRequest(
  message: string,
): never {
  throw new ResearchApiError(
    0,
    'INVALID_BLUEPRINT_REQUEST',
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

function isBlueprintIdentifier(
  value: unknown,
): value is BlueprintIdentifier {
  return (
    value === 'blank'
    || value === 'exploratory'
    || value === 'modular'
    || value === 'experiment'
    || value === 'pipeline'
  )
}

function isBlueprintComplexity(
  value: unknown,
): value is BlueprintComplexity {
  return (
    value === 'unrestricted'
    || value === 'lightweight'
    || value === 'intermediate'
    || value === 'advanced'
  )
}

function isBlueprintVersion(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length > 0
    && value.trim() === value
    && !/\s/.test(value)
  )
}

function readText(
  value: unknown,
  field: string,
): string {
  if (
    typeof value !== 'string'
    || value.trim().length === 0
  ) {
    return invalidResponse(
      `Invalid blueprint ${field}.`,
    )
  }

  return value
}

function readTextList(
  value: unknown,
  field: string,
): string[] {
  if (
    !Array.isArray(value)
    || value.length === 0
  ) {
    return invalidResponse(
      `Invalid blueprint ${field}.`,
    )
  }

  return value.map(
    (item) => readText(item, field),
  )
}

// ============================================================
// 3. Validate blueprint structural metadata
// ============================================================

function isRelativePath(
  value: unknown,
): value is string {
  if (
    typeof value !== 'string'
    || value.length === 0
    || value.trim() !== value
  ) {
    return false
  }

  if (/[<>:"\\|?*\u0000-\u001f]/.test(value)) {
    return false
  }

  return value.split('/').every(
    (segment) =>
      segment.length > 0
      && segment.trim() === segment
      && segment !== '.'
      && segment !== '..'
      && !segment.endsWith('.'),
  )
}

function readNodes(
  value: unknown,
): BlueprintNodes {
  if (!Array.isArray(value)) {
    return invalidResponse(
      'Invalid blueprint node collection.',
    )
  }

  const nodes: BlueprintNodes = []

  const paths = new Map<
    string,
    'file' | 'folder'
  >()

  const normalizedPaths =
    new Set<string>()

  for (const candidate of value) {
    if (!isRecord(candidate)) {
      return invalidResponse(
        'Invalid blueprint node.',
      )
    }

    const {
      path,
      kind,
      description,
    } = candidate

    if (!isRelativePath(path)) {
      return invalidResponse(
        'Invalid blueprint node path.',
      )
    }

    if (
      kind !== 'file'
      && kind !== 'folder'
    ) {
      return invalidResponse(
        'Invalid blueprint node kind.',
      )
    }

    const normalizedPath =
      path.toLowerCase()

    if (normalizedPaths.has(normalizedPath)) {
      return invalidResponse(
        'Duplicate blueprint node path.',
      )
    }

    normalizedPaths.add(
      normalizedPath,
    )

    paths.set(path, kind)

    nodes.push({
      path,
      kind,

      description:
        readText(
          description,
          'node description',
        ),
    })
  }

  // Validate hierarchy after collecting every path.
  // The response does not need to arrive in tree order.

  for (const node of nodes) {
    const separator =
      node.path.lastIndexOf('/')

    if (separator < 0) {
      continue
    }

    const parent =
      node.path.slice(
        0,
        separator,
      )

    if (paths.get(parent) !== 'folder') {
      return invalidResponse(
        `Blueprint node "${node.path}" has an invalid parent folder.`,
      )
    }
  }

  return nodes
}

// ============================================================
// 4. Decode one blueprint
// ============================================================

export function validateResearchBlueprint(
  value: unknown,
): ResearchBlueprintResponse {
  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid research blueprint.',
    )
  }

  const {
    identifier,
    version,
    complexity,
    suggestedEntryPoint,
  } = value

  if (!isBlueprintIdentifier(identifier)) {
    return invalidResponse(
      'Unsupported research blueprint identifier.',
    )
  }

  if (!isBlueprintVersion(version)) {
    return invalidResponse(
      'Invalid research blueprint version.',
    )
  }

  if (!isBlueprintComplexity(complexity)) {
    return invalidResponse(
      'Invalid research blueprint complexity.',
    )
  }

  const nodes =
    readNodes(value.nodes)

  if (suggestedEntryPoint !== null) {
    if (!isRelativePath(suggestedEntryPoint)) {
      return invalidResponse(
        'Invalid blueprint entry point.',
      )
    }

    const entry = nodes.find(
      (node) =>
        node.path === suggestedEntryPoint,
    )

    if (
      !entry
      || entry.kind !== 'file'
      || !entry.path.toLowerCase().endsWith('.py')
    ) {
      return invalidResponse(
        'The blueprint entry point must reference an existing Python file.',
      )
    }
  }

  return {
    identifier,

    version,

    displayName:
      readText(
        value.displayName,
        'display name',
      ),

    description:
      readText(
        value.description,
        'description',
      ),

    complexity,

    recommendedApplications:
      readTextList(
        value.recommendedApplications,
        'recommended applications',
      ),

    methodology:
      readTextList(
        value.methodology,
        'methodology',
      ),

    nodes,

    suggestedEntryPoint,
  }
}

// ============================================================
// 5. Decode the active catalog
// ============================================================

export function decodeResearchBlueprintCatalog(
  value: unknown,
): ResearchBlueprintResponse[] {
  if (
    !isRecord(value)
    || !Array.isArray(value.items)
  ) {
    return invalidResponse(
      'Invalid research blueprint catalog.',
    )
  }

  const identifiers =
    new Set<BlueprintIdentifier>()

  const blueprints =
    value.items.map(
      validateResearchBlueprint,
    )

  for (const blueprint of blueprints) {
    // Only one active version per identifier
    // may appear in the active catalog.

    if (
      identifiers.has(
        blueprint.identifier,
      )
    ) {
      return invalidResponse(
        'Duplicate active research blueprint.',
      )
    }

    identifiers.add(
      blueprint.identifier,
    )
  }

  // Preserve the ordering supplied by the backend.
  return blueprints
}

// ============================================================
// 6. Exact version selection
// ============================================================

export function getResearchBlueprintIdentity(
  blueprint: ResearchBlueprintResponse,
): ResearchBlueprintIdentity {
  return {
    identifier: blueprint.identifier,

    version: blueprint.version,
  }
}

export function findResearchBlueprint(
  blueprints: readonly ResearchBlueprintResponse[],

  selection: ResearchBlueprintIdentity,
): ResearchBlueprintResponse | null {
  return blueprints.find(
    (blueprint) =>
      blueprint.identifier
        === selection.identifier
      && blueprint.version
        === selection.version,
  ) ?? null
}

// ============================================================
// 7. Backend catalog adapter
// ============================================================

export function createResearchBlueprintCatalog(
  api: ResearchBlueprintCatalogTransport =
    researchApi,
) {
  /**
   * Retrieve the currently active blueprint catalog.
   *
   * An empty catalog is valid, but the UI must
   * prevent project creation when no blueprint
   * is available.
   */
  async function listActive(
    signal?: AbortSignal,
  ): Promise<ResearchBlueprintResponse[]> {
    signal?.throwIfAborted()

    const response =
      await api.listBlueprints(signal)

    signal?.throwIfAborted()

    return decodeResearchBlueprintCatalog(
      response,
    )
  }

  /**
   * Retrieve either the active definition or
   * an explicitly selected historical version.
   */
  async function get(
    identifier: BlueprintIdentifier,

    version?: string,

    signal?: AbortSignal,
  ): Promise<ResearchBlueprintResponse> {
    if (!isBlueprintIdentifier(identifier)) {
      return invalidRequest(
        'Unsupported research blueprint identifier.',
      )
    }

    if (
      version !== undefined
      && !isBlueprintVersion(version)
    ) {
      return invalidRequest(
        'Invalid research blueprint version.',
      )
    }

    signal?.throwIfAborted()

    const response =
      await api.getBlueprint(
        identifier,
        version,
        signal,
      )

    signal?.throwIfAborted()

    const blueprint =
      validateResearchBlueprint(
        response,
      )

    if (
      blueprint.identifier !== identifier
    ) {
      return invalidResponse(
        'The server returned a different blueprint.',
      )
    }

    if (
      version !== undefined
      && blueprint.version !== version
    ) {
      return invalidResponse(
        'The server returned a different blueprint version.',
      )
    }

    return blueprint
  }

  return {
    listActive,
    get,
  }
}

export type ResearchBlueprintCatalog =
  ReturnType<typeof createResearchBlueprintCatalog>

export const researchBlueprintCatalog =
  createResearchBlueprintCatalog()