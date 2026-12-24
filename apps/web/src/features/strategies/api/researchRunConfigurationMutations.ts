import {
  researchApi,
  ResearchApiError,
} from './researchApi'

import type {
  ResearchApiClient,
} from './researchApi'

import {
  decodeServerRunConfiguration,
  validWorkingDirectory,
  SERVER_EXECUTION_MODES,
} from './researchRunConfigurationCatalog'

import type {
  ServerExecutionMode,
  ServerRunConfiguration,
} from './researchRunConfigurationCatalog'
import {
  parseExecutionParameters,
} from '../types/executionParameters'

// ============================================================
// 1. Public mutation contracts
// ============================================================

export interface ServerRunConfigurationDraft {
  name: string
  entryPointFileId: string

  mode: ServerExecutionMode

  environmentProfileId: string | null
  resourceProfileId: string | null
  workingDirectory?: string

  // Undefined means preserve the existing document
  // on update, or initialize {} on creation.
  //
  // An explicit "{}" clears the parameter document.

  parametersJson?: string
}

export interface CreateServerRunConfigurationRequest
  extends ServerRunConfigurationDraft {
  expectedRevisionId: string
}

export interface UpdateServerRunConfigurationRequest
  extends CreateServerRunConfigurationRequest {
  expectedVersion: number
}

export interface ServerRunConfigurationIdentity {
  id: string
  version: number
}

export type ResearchRunConfigurationMutationTransport = Pick<
  ResearchApiClient,
  | 'createRunConfiguration'
  | 'updateRunConfiguration'
  | 'deleteRunConfiguration'
>

// ============================================================
// 2. Request validation
// ============================================================

function invalidRequest(message: string): never {
  throw new ResearchApiError(
    0,
    'INVALID_RUN_CONFIGURATION_REQUEST',
    message,
  )
}

function invalidResponse(message: string): never {
  throw new ResearchApiError(
    0,
    'INVALID_RUN_CONFIGURATION_RESPONSE',
    message,
  )
}

function isGuid(value: string): boolean {
  return (
    /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
      .test(value)
    && value.toLowerCase()
      !== '00000000-0000-0000-0000-000000000000'
  )
}

function isIdentifier(value: string): boolean {
  return /^[A-Za-z0-9_.:-]{1,128}$/.test(value)
}

function isVersion(value: number): boolean {
  return Number.isSafeInteger(value)
    && value >= 0
}

function validateGuid(
  value: string,
  label: string,
): void {
  if (!isGuid(value)) {
    invalidRequest(`Invalid ${label}.`)
  }
}

export function normalizeServerRunConfigurationDraft(
  draft: ServerRunConfigurationDraft,
): ServerRunConfigurationDraft {
  const name =
    draft.name.trim().normalize('NFC')

  if (
    name.length < 1
    || name.length > 80
    || /[\u0000-\u001f\u007f-\u009f]/u.test(name)
  ) {
    return invalidRequest(
      'Configuration names must contain 1 to 80 characters without control characters.',
    )
  }

  if (!isIdentifier(draft.entryPointFileId)) {
    return invalidRequest(
      'Invalid Python entry-point identifier.',
    )
  }

  if (!SERVER_EXECUTION_MODES.includes(draft.mode)) {
    return invalidRequest(
      'Unsupported execution mode.',
    )
  }

  for (const profile of [
    draft.environmentProfileId,
    draft.resourceProfileId,
  ]) {
    if (
      profile !== null
      && !isIdentifier(profile)
    ) {
      return invalidRequest(
        'Invalid execution profile identifier.',
      )
    }
  }

  if (draft.workingDirectory !== undefined && !validWorkingDirectory(draft.workingDirectory)) {
    return invalidRequest('Invalid working directory.')
  }
    if (draft.parametersJson !== undefined) {
    try {
      parseExecutionParameters(
        draft.parametersJson,
      )
    } catch (error) {
      return invalidRequest(
        error instanceof Error
          ? error.message
          : 'Invalid execution parameters.',
      )
    }
  }

  return {
    name,

    entryPointFileId:
      draft.entryPointFileId,

    mode:
      draft.mode,

    environmentProfileId:
      draft.environmentProfileId,

    resourceProfileId:
      draft.resourceProfileId,

    ...(draft.workingDirectory !== undefined ? { workingDirectory: draft.workingDirectory } : {}),
    ...(draft.parametersJson !== undefined
      ? {
          parametersJson:
            draft.parametersJson,
        }
      : {}),
  }
}

// ============================================================
// 3. Mutation response validation
// ============================================================

function assertMatchesDraft(
  configuration: ServerRunConfiguration,
  draft: ServerRunConfigurationDraft,
): void {
  if (
    configuration.name !== draft.name
    || configuration.entryPointFileId
      !== draft.entryPointFileId
    || configuration.mode !== draft.mode
    || configuration.environmentProfileId
      !== draft.environmentProfileId
    || configuration.resourceProfileId
      !== draft.resourceProfileId
    || (draft.workingDirectory !== undefined && (configuration.workingDirectory ?? "") !== draft.workingDirectory)
  ) {
    invalidResponse(
      'The server returned unexpected configuration metadata.',
    )
  }
}

// ============================================================
// 4. HTTP mutation adapter
// ============================================================

export function createResearchRunConfigurationMutations(
  api: ResearchRunConfigurationMutationTransport =
    researchApi,
) {
  async function create(
    projectId: string,
    request: CreateServerRunConfigurationRequest,
  ): Promise<ServerRunConfiguration> {
    validateGuid(
      projectId,
      'research project identifier',
    )

    validateGuid(
      request.expectedRevisionId,
      'expected workspace revision',
    )

    const draft =
      normalizeServerRunConfigurationDraft(
        request,
      )

    // Omitted parameters initialize an empty document.

        const {
      parametersJson,
      ...metadata
    } = draft

    const response =
      await api.createRunConfiguration(
        projectId,
        {
          ...metadata,

          expectedRevisionId:
            request.expectedRevisionId,

          ...(parametersJson !== undefined
            ? {
                parameters:
                  parseExecutionParameters(
                    parametersJson,
                  ),
              }
            : {}),
        },
      )

    const configuration =
      decodeServerRunConfiguration(
        response,
        projectId,
      )

    assertMatchesDraft(configuration, draft)

    if (configuration.version !== 0) {
      return invalidResponse(
        'A newly created configuration must start at version zero.',
      )
    }

    return configuration
  }

  async function update(
    projectId: string,
    configurationId: string,
    request: UpdateServerRunConfigurationRequest,
  ): Promise<ServerRunConfiguration> {
    validateGuid(
      projectId,
      'research project identifier',
    )

    validateGuid(
      configurationId,
      'configuration identifier',
    )

    validateGuid(
      request.expectedRevisionId,
      'expected workspace revision',
    )

    if (!isVersion(request.expectedVersion)) {
      return invalidRequest(
        'Invalid expected configuration version.',
      )
    }

    const draft =
      normalizeServerRunConfigurationDraft(
        request,
      )

    // IMPORTANT:
    //
    // Do not submit parameters from the decoded
    // catalog representation.
    //
    // Omitting parameters preserves the original
    // validated JSON document in PostgreSQL.
    //
    // Explicit parameter editing follows in 5.9C.

       const {
      parametersJson,
      ...metadata
    } = draft

    const response =
      await api.updateRunConfiguration(
        projectId,
        configurationId,
        {
          ...metadata,

          expectedRevisionId:
            request.expectedRevisionId,

          expectedVersion:
            request.expectedVersion,

          ...(parametersJson !== undefined
            ? {
                parameters:
                  parseExecutionParameters(
                    parametersJson,
                  ),
              }
            : {}),
        },
      )

    const configuration =
      decodeServerRunConfiguration(
        response,
        projectId,
        configurationId,
      )

    assertMatchesDraft(configuration, draft)

    if (
      configuration.version
        !== request.expectedVersion
      && configuration.version
        !== request.expectedVersion + 1
    ) {
      return invalidResponse(
        'Unexpected updated configuration version.',
      )
    }

    return configuration
  }

  async function remove(
    projectId: string,
    identity: ServerRunConfigurationIdentity,
  ): Promise<void> {
    validateGuid(
      projectId,
      'research project identifier',
    )

    validateGuid(
      identity.id,
      'configuration identifier',
    )

    if (!isVersion(identity.version)) {
      return invalidRequest(
        'Invalid expected configuration version.',
      )
    }

    await api.deleteRunConfiguration(
      projectId,
      identity.id,
      {
        expectedVersion: identity.version,
      },
    )
  }

  return {
    create,
    update,
    remove,
  }
}

export type ResearchRunConfigurationMutations =
  ReturnType<
    typeof createResearchRunConfigurationMutations
  >

export const researchRunConfigurationMutations =
  createResearchRunConfigurationMutations()