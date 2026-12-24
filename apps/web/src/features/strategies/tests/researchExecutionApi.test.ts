
import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createResearchExecutionApiClient,
  createExecutionIdempotencyKey,
  ResearchExecutionApiError,
} from '../api/researchExecutionApi'

import {
  createScriptExecutionSubmission,
} from '../api/researchExecutionContracts'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ScriptExecutionSubmission,
} from '../api/researchExecutionContracts'

// ============================================================
// Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const EXECUTION_ID =
  '33333333-3333-4333-8333-333333333333'

const RESULT_ID =
  '44444444-4444-4444-8444-444444444444'

const OTHER_ID =
  '55555555-5555-4555-8555-555555555555'

const FILE_ID = 'main-file'

const NOW = '2026-12-14T12:00:00.000000Z'

const CSRF_TOKEN = 'test-csrf-token'

const IDEMPOTENCY_KEY = 'run-request-001'

const PROJECT_PATH =
  `/api/research/projects/${PROJECT_ID}/executions`

const EXECUTION_PATH =
  `/api/research/executions/${EXECUTION_ID}`

const RECEIPT = {
  contractVersion: '1.0',
  executionId: EXECUTION_ID,
  state: 'QUEUED',
  submittedAt: NOW,
}

const STATUS = {
  ...RECEIPT,
  stateRevision: 1,
  stateChangedAt: NOW,
  latestEventSequence: 1,
}

const STOPPING = {
  ...STATUS,
  state: 'STOPPING',
  stateRevision: 3,
  latestEventSequence: 4,
  startedAt: NOW,
  stopReason: 'USER_CANCELLED',
  stopRequestedAt: NOW,
}

const SUCCEEDED = {
  ...STATUS,
  state: 'SUCCEEDED',
  stateRevision: 5,
  latestEventSequence: 8,
  startedAt: NOW,
  completedAt: NOW,
  resultId: RESULT_ID,
}

const SUBMISSION =
  createScriptExecutionSubmission(
    PROJECT_ID,
    REVISION_ID,
    FILE_ID,
  )

function json(
  payload: unknown,
  status = 200,
): Response {
  return new Response(
    JSON.stringify(payload),
    {
      status,
      headers: {
        'Content-Type': 'application/json',
      },
    },
  )
}

function csrf(): Response {
  return json({
    csrfToken: CSRF_TOKEN,
  })
}

function qecError(
  status: number,
  code: string,
  retryable = false,
): Response {
  return json(
    {
      contractVersion: '1.0',

      error: {
        code,
        message: `Execution error: ${code}`,
        retryable,
        correlationId: 'correlation-001',
      },
    },
    status,
  )
}

function setup() {
  const fetchMock = vi.fn<typeof fetch>()

  const client =
    createResearchExecutionApiClient(fetchMock)

  return {
    client,
    fetchMock,
  }
}

// ============================================================
// Execution submission
// ============================================================

describe('Execution API submission', () => {
  it('submits an authenticated SCRIPT execution', async () => {
    const { client, fetchMock } = setup()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(json(RECEIPT, 202))

    const receipt = await client.submitExecution(
      SUBMISSION,
      IDEMPOTENCY_KEY,
    )

    expect(receipt).toEqual(RECEIPT)
    expect(fetchMock).toHaveBeenCalledTimes(2)

    const [csrfPath, csrfInit] =
      fetchMock.mock.calls[0]

    expect(csrfPath).toBe('/api/auth/csrf')
    expect(csrfInit?.method).toBe('GET')

    const [path, init] = fetchMock.mock.calls[1]

    expect(path).toBe(PROJECT_PATH)

    expect(init?.method).toBe('POST')

    expect(init?.credentials).toBe('same-origin')

    expect(init?.cache).toBe('no-store')

    expect(init?.redirect).toBe('error')

    const headers = new Headers(init?.headers)

    expect(headers.get('X-CSRF-TOKEN')).toBe(
      CSRF_TOKEN,
    )

    expect(headers.get('Idempotency-Key')).toBe(
      IDEMPOTENCY_KEY,
    )

    expect(headers.get('Content-Type')).toBe(
      'application/json',
    )

    expect(JSON.parse(String(init?.body))).toEqual(
      SUBMISSION,
    )
  })

  it('accepts the original receipt on HTTP 200 replay', async () => {
    const { client, fetchMock } = setup()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(json(RECEIPT))

    await expect(
      client.submitExecution(
        SUBMISSION,
        IDEMPOTENCY_KEY,
      ),
    ).resolves.toEqual(RECEIPT)
  })

  it('preserves the same key and request across explicit retries', async () => {
    const { client, fetchMock } = setup()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockRejectedValueOnce(
        new TypeError('Connection interrupted'),
      )
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(json(RECEIPT))

    await expect(
      client.submitExecution(
        SUBMISSION,
        IDEMPOTENCY_KEY,
      ),
    ).rejects.toMatchObject({
      status: 0,
      code: 'NETWORK_ERROR',
    })

    // No automatic retry occurred.

    expect(fetchMock).toHaveBeenCalledTimes(2)

    await client.submitExecution(
      SUBMISSION,
      IDEMPOTENCY_KEY,
    )

    const first = fetchMock.mock.calls[1][1]

    const second = fetchMock.mock.calls[3][1]

    expect(first?.body).toBe(second?.body)

    expect(
      new Headers(first?.headers).get(
        'Idempotency-Key',
      ),
    ).toBe(
      new Headers(second?.headers).get(
        'Idempotency-Key',
      ),
    )

    expect(fetchMock).toHaveBeenCalledTimes(4)
  })

  it('generates independent valid idempotency keys', () => {
    const first = createExecutionIdempotencyKey()

    const second = createExecutionIdempotencyKey()

    expect(first).toMatch(
      /^[A-Za-z0-9_.:-]{1,128}$/,
    )

    expect(first).not.toBe(second)
  })

  it('rejects invalid idempotency keys before HTTP communication', async () => {
    const { client, fetchMock } = setup()

    await expect(
      client.submitExecution(
        SUBMISSION,
        'invalid key',
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_CLIENT_ARGUMENT',
    })

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('rejects unsupported parameter binding', async () => {
    const { client, fetchMock } = setup()

    const invalid = {
      ...SUBMISSION,
      parameters: {
        lookback: 252,
      },
    } as unknown as ScriptExecutionSubmission

    await expect(
      client.submitExecution(
        invalid,
        IDEMPOTENCY_KEY,
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_CLIENT_ARGUMENT',
    })

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('rejects unsupported dataset binding', async () => {
    const { client, fetchMock } = setup()

    const invalid = {
      ...SUBMISSION,
      datasets: [
        {
          datasetId: 'equity-prices',
        },
      ],
    } as unknown as ScriptExecutionSubmission

    await expect(
      client.submitExecution(
        invalid,
        IDEMPOTENCY_KEY,
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_CLIENT_ARGUMENT',
    })

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('preserves explicitly selected supported profiles', async () => {
    const { client, fetchMock } = setup()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(json(RECEIPT, 202))

    await client.submitExecution(
      {
        ...SUBMISSION,
        environmentProfileId: 'python-default',
        resourceProfileId: 'standard',
      },
      IDEMPOTENCY_KEY,
    )

    const body = JSON.parse(
      String(fetchMock.mock.calls[1][1]?.body),
    )

    expect(body.environmentProfileId).toBe(
      'python-default',
    )

    expect(body.resourceProfileId).toBe(
      'standard',
    )
  })
})

// ============================================================
// Authentication and CSRF
// ============================================================

describe('Execution API authentication', () => {
  it('rejects invalid CSRF tokens without submitting', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        csrfToken: 'invalid,token',
      }),
    )

    await expect(
      client.submitExecution(
        SUBMISSION,
        IDEMPOTENCY_KEY,
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_CSRF_TOKEN',
    })

    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('does not submit when CSRF authentication fails', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      new Response(null, {
        status: 401,
      }),
    )

    await expect(
      client.submitExecution(
        SUBMISSION,
        IDEMPOTENCY_KEY,
      ),
    ).rejects.toMatchObject({
      status: 401,
      code: 'AUTHENTICATION_REQUIRED',
    })

    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('does not request CSRF tokens for read operations', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(json(STATUS))

    await client.getExecutionStatus(EXECUTION_ID)

    expect(fetchMock).toHaveBeenCalledTimes(1)

    const [path, init] = fetchMock.mock.calls[0]

    expect(path).toBe(EXECUTION_PATH)

    expect(init?.method).toBe('GET')

    expect(
      new Headers(init?.headers).has(
        'X-CSRF-TOKEN',
      ),
    ).toBe(false)
  })
})

// ============================================================
// Status and cancellation
// ============================================================

describe('Execution API lifecycle', () => {
  it('retrieves authoritative execution status', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json(SUCCEEDED),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).resolves.toEqual(SUCCEEDED)
  })

  it('rejects status belonging to another execution', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        ...STATUS,
        executionId: OTHER_ID,
      }),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('rejects unknown execution states', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        ...STATUS,
        state: 'COMPLETED',
      }),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })


  it('rejects unsafe state revision counters', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        ...STATUS,
        stateRevision:
          Number.MAX_SAFE_INTEGER + 1,
      }),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      status: 200,
      code: 'INVALID_QEC_WIRE',
      retryable: false,
      cause: {
        code: 'NUMBER_RANGE',
      },
    })
  })


  it('rejects terminal status without persistent result identity', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        ...STATUS,
        state: 'SUCCEEDED',
        startedAt: NOW,
        completedAt: NOW,
      }),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('preserves the stopping state after cancellation', async () => {
    const { client, fetchMock } = setup()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(json(STOPPING))

    const status = await client.cancelExecution(
      EXECUTION_ID,
    )

    expect(status.state).toBe('STOPPING')

    expect(status.stopReason).toBe('USER_CANCELLED')

    const [path, init] = fetchMock.mock.calls[1]

    expect(path).toBe(`${EXECUTION_PATH}/cancel`)

    expect(init?.method).toBe('POST')

    expect(init?.body).toBeUndefined()

    expect(
      new Headers(init?.headers).get(
        'X-CSRF-TOKEN',
      ),
    ).toBe(CSRF_TOKEN)
  })
})

// ============================================================
// Execution history
// ============================================================

describe('Execution API history', () => {
  it('accepts the actual array-based history response', async () => {
    const { client, fetchMock } = setup()

    const history = [
      {
        status: SUCCEEDED,
        revisionId: REVISION_ID,
        entryPointFileId: FILE_ID,
        entryPointPath: 'main.py',
      },
    ]

    fetchMock.mockResolvedValueOnce(json(history))

    await expect(
      client.listProjectExecutions(
        PROJECT_ID,
        {
          limit: 25,
        },
      ),
    ).resolves.toEqual(history)

    expect(fetchMock.mock.calls[0][0]).toBe(
      `${PROJECT_PATH}?limit=25`,
    )
  })

  it('accepts empty execution history', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(json([]))

    await expect(
      client.listProjectExecutions(PROJECT_ID),
    ).resolves.toEqual([])
  })

  it('rejects object-wrapped execution history', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        items: [],
      }),
    )

    await expect(
      client.listProjectExecutions(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('rejects duplicate execution history identities', async () => {
    const { client, fetchMock } = setup()

    const entry = {
      status: STATUS,
      revisionId: REVISION_ID,
      entryPointFileId: FILE_ID,
      entryPointPath: 'main.py',
    }

    fetchMock.mockResolvedValueOnce(
      json([entry, entry]),
    )

    await expect(
      client.listProjectExecutions(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('rejects invalid history limits locally', async () => {
    const { client, fetchMock } = setup()

    for (const limit of [
      0,
      -1,
      201,
      1.5,
      NaN,
      Infinity,
    ]) {
      await expect(
        client.listProjectExecutions(
          PROJECT_ID,
          { limit },
        ),
      ).rejects.toMatchObject({
        code: 'INVALID_CLIENT_ARGUMENT',
      })
    }

    expect(fetchMock).not.toHaveBeenCalled()
  })
})

// ============================================================
// Execution evidence transport
// ============================================================

describe('Execution API evidence transport', () => {
  it('retrieves raw result evidence with the correct identity', async () => {
    const { client, fetchMock } = setup()

    const result = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      resultId: RESULT_ID,
      state: 'FAILED',

      process: {
        launched: null,
        launchStatus: 'UNKNOWN',
      },
    }

    fetchMock.mockResolvedValueOnce(json(result))

    await expect(
      client.getExecutionResultRaw(EXECUTION_ID),
    ).resolves.toEqual(result)

    expect(fetchMock.mock.calls[0][0]).toBe(
      `${EXECUTION_PATH}/result`,
    )
  })

  it('preserves the result-not-ready error', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      qecError(409, 'RESULT_NOT_READY', true),
    )

    const error = await client
      .getExecutionResultRaw(EXECUTION_ID)
      .catch(value => value)

    expect(error).toBeInstanceOf(
      ResearchExecutionApiError,
    )

    if (!(error instanceof ResearchExecutionApiError)) {
      throw new Error(
        'Expected ResearchExecutionApiError',
      )
    }

    expect(error.isResultNotReady).toBe(true)

    expect(error.retryable).toBe(true)
  })

  it('requests execution events using the exact cursor', async () => {
    const { client, fetchMock } = setup()

    const page = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      events: [],
      earliestAvailableSequence: 1,
      latestSequence: 8,
      nextAfterSequence: 8,
      hasMore: false,
    }

    fetchMock.mockResolvedValueOnce(json(page))

    await expect(
      client.getExecutionEventsRaw(
        EXECUTION_ID,
        {
          afterSequence: 8,
          limit: 20,
        },
      ),
    ).resolves.toEqual(page)

    expect(fetchMock.mock.calls[0][0]).toBe(
      `${EXECUTION_PATH}/events?afterSequence=8&limit=20`,
    )
  })

  it('uses zero as the default execution event cursor', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        contractVersion: '1.0',
        executionId: EXECUTION_ID,
        events: [],
      }),
    )

    await client.getExecutionEventsRaw(EXECUTION_ID)

    expect(fetchMock.mock.calls[0][0]).toBe(
      `${EXECUTION_PATH}/events?afterSequence=0&limit=100`,
    )
  })

  it('rejects invalid execution event cursors locally', async () => {
    const { client, fetchMock } = setup()

    for (const afterSequence of [
      -1,
      1.5,
      Infinity,
      Number.MAX_SAFE_INTEGER + 1,
    ]) {
      await expect(
        client.getExecutionEventsRaw(
          EXECUTION_ID,
          { afterSequence },
        ),
      ).rejects.toMatchObject({
        code: 'INVALID_CLIENT_ARGUMENT',
      })
    }

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('rejects evidence for another execution', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        contractVersion: '1.0',
        executionId: OTHER_ID,
      }),
    )

    await expect(
      client.getExecutionResultRaw(EXECUTION_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })
})

// ============================================================
// Error handling and transport protection
// ============================================================

describe('Execution API transport errors', () => {
  it('preserves nested QEC errors and correlation identities', async () => {
    const { client, fetchMock } = setup()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(
        qecError(409, 'REVISION_CONFLICT'),
      )

    const error = await client.submitExecution(
      SUBMISSION,
      IDEMPOTENCY_KEY,
    ).catch(value => value)

    expect(error).toBeInstanceOf(
      ResearchExecutionApiError,
    )

    expect(error).toBeInstanceOf(
      ResearchApiError,
    )

    expect(error.status).toBe(409)

    expect(error.isRevisionConflict).toBe(true)

    expect(error.correlationId).toBe(
      'correlation-001',
    )

    expect(error.retryable).toBe(false)
  })

  it('preserves capacity failure without automatic retry', async () => {
    const { client, fetchMock } = setup()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(
        qecError(503, 'CAPACITY_UNAVAILABLE', true),
      )

    await expect(
      client.submitExecution(
        SUBMISSION,
        IDEMPOTENCY_KEY,
      ),
    ).rejects.toMatchObject({
      status: 503,
      code: 'CAPACITY_UNAVAILABLE',
      retryable: true,
    })

    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('handles an empty unauthorized middleware response', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      new Response(null, {
        status: 401,
      }),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      status: 401,
      code: 'AUTHENTICATION_REQUIRED',
    })
  })

  it('handles the existing flat BFF error envelope', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json(
        {
          code: 'SESSION_EXPIRED',
          error: 'The session has expired.',
        },
        401,
      ),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      status: 401,
      code: 'SESSION_EXPIRED',
      message: 'The session has expired.',
    })
  })

  it('rejects successful HTML responses', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      new Response('<html>Login</html>', {
        status: 200,

        headers: {
          'Content-Type': 'text/html',
        },
      }),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_CONTENT_TYPE',
    })
  })

  it('rejects malformed successful JSON responses', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      new Response('{invalid json', {
        status: 200,

        headers: {
          'Content-Type': 'application/json',
        },
      }),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_JSON_RESPONSE',
    })
  })

  it('rejects unexpected successful HTTP statuses', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json(STATUS, 201),
    )

    await expect(
      client.getExecutionStatus(EXECUTION_ID),
    ).rejects.toMatchObject({
      code: 'UNEXPECTED_HTTP_STATUS',
    })
  })

  it('rejects invalid execution identifiers before HTTP access', async () => {
    const { client, fetchMock } = setup()

    await expect(
      client.getExecutionStatus('../private'),
    ).rejects.toMatchObject({
      code: 'INVALID_CLIENT_ARGUMENT',
    })

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('does not send requests with an already aborted signal', async () => {
    const { client, fetchMock } = setup()

    const controller = new AbortController()

    controller.abort()

    await expect(
      client.getExecutionStatus(
        EXECUTION_ID,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('passes the same abort signal to CSRF and execution submission', async () => {
    const { client, fetchMock } = setup()

    const controller = new AbortController()

    fetchMock
      .mockResolvedValueOnce(csrf())
      .mockResolvedValueOnce(json(RECEIPT, 202))

    await client.submitExecution(
      SUBMISSION,
      IDEMPOTENCY_KEY,
      controller.signal,
    )

    expect(
      fetchMock.mock.calls[0][1]?.signal,
    ).toBe(controller.signal)

    expect(
      fetchMock.mock.calls[1][1]?.signal,
    ).toBe(controller.signal)
  })

  it('does not submit when aborted during CSRF acquisition', async () => {
    const { client, fetchMock } = setup()

    const controller = new AbortController()

    fetchMock.mockImplementationOnce(async () => {
      controller.abort()

      return csrf()
    })

    await expect(
      client.submitExecution(
        SUBMISSION,
        IDEMPOTENCY_KEY,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(fetchMock).toHaveBeenCalledTimes(1)
  })
  describe('Authoritative active execution discovery', () => {
  function activeEntry(index: number) {
    return {
      status: {
        ...STATUS,
        executionId:
          'abcdef00-0000-4000-8000-' + String(index).padStart(12, '0'),
      },
      revisionId: REVISION_ID,
      entryPointFileId: FILE_ID,
      entryPointPath: 'main.py',
    }
  }

  it('uses authenticated uncached GET without a history limit or CSRF', async () => {
    const { client, fetchMock } = setup()
    const abort = new AbortController()
    const entries = [activeEntry(1)]

    fetchMock.mockResolvedValueOnce(json(entries))

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID, abort.signal),
    ).resolves.toEqual(entries)

    expect(fetchMock).toHaveBeenCalledTimes(1)

    const [path, init] = fetchMock.mock.calls[0]

    expect(path).toBe(`${PROJECT_PATH}/active`)
    expect(init?.method).toBe('GET')
    expect(init?.credentials).toBe('same-origin')
    expect(init?.cache).toBe('no-store')
    expect(init?.redirect).toBe('error')
    expect(init?.signal).toBe(abort.signal)

    expect(
      new Headers(init?.headers).has('X-CSRF-TOKEN'),
    ).toBe(false)
  })

  it('accepts an authoritative empty set', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(json([]))

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).resolves.toEqual([])
  })

  it('preserves every nonterminal lifecycle state', async () => {
    const { client, fetchMock } = setup()

    const entries = [
      activeEntry(1),
      {
        ...activeEntry(2),
        status: {
          ...activeEntry(2).status,
          state: 'PREPARING',
        },
      },
      {
        ...activeEntry(3),
        status: {
          ...activeEntry(3).status,
          state: 'RUNNING',
          startedAt: NOW,
        },
      },
      {
        ...activeEntry(4),
        status: {
          ...STOPPING,
          executionId: activeEntry(4).status.executionId,
        },
      },
      {
        ...activeEntry(5),
        status: {
          ...activeEntry(5).status,
          state: 'FINALIZING',
        },
      },
      {
        ...activeEntry(6),
        status: {
          ...activeEntry(6).status,
          state: 'RECONCILING',
        },
      },
    ]

    fetchMock.mockResolvedValueOnce(json(entries))

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).resolves.toEqual(entries)
  })

  it('accepts exactly 200 active entries', async () => {
    const { client, fetchMock } = setup()

    const entries = Array.from(
      { length: 200 },
      (_, i) => activeEntry(i),
    )

    fetchMock.mockResolvedValueOnce(json(entries))

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).resolves.toEqual(entries)
  })

  it('rejects a successful response exceeding 200 entries', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json(
        Array.from(
          { length: 201 },
          (_, i) => activeEntry(i),
        ),
      ),
    )

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('rejects a terminal entry rather than silently discarding it', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json([
        activeEntry(1),
        {
          ...activeEntry(2),
          status: SUCCEEDED,
        },
      ]),
    )

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('rejects duplicate execution identities regardless of case', async () => {
    const { client, fetchMock } = setup()

    const entry = activeEntry(1)

    fetchMock.mockResolvedValueOnce(
      json([
        entry,
        {
          ...entry,
          status: {
            ...entry.status,
            executionId: entry.status.executionId.toUpperCase(),
          },
        },
      ]),
    )

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('rejects an invalid response envelope', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({ executions: [] }),
    )

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_BODY',
    })
  })

  it('preserves capacity failure without a history fallback or retry', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      qecError(503, 'CAPACITY_UNAVAILABLE', true),
    )

    await expect(
      client.listActiveProjectExecutions(PROJECT_ID),
    ).rejects.toMatchObject({
      status: 503,
      code: 'CAPACITY_UNAVAILABLE',
      retryable: true,
    })

    expect(fetchMock).toHaveBeenCalledTimes(1)

    expect(fetchMock.mock.calls[0][0]).toBe(
      `${PROJECT_PATH}/active`,
    )
  })

  it('does not issue an already aborted lookup', async () => {
    const { client, fetchMock } = setup()

    const abort = new AbortController()

    abort.abort()

    await expect(
      client.listActiveProjectExecutions(
        PROJECT_ID,
        abort.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(fetchMock).not.toHaveBeenCalled()
  })
})
})
