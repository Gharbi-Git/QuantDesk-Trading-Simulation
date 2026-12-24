import { readQecResponse } from './researchExecutionWire'
import { decodeLibraryCatalog } from '../types/researchLibraryCatalog'

export async function getResearchLibraryCatalog(signal: AbortSignal) {
  const response = await fetch('/api/research/execution-environments', {
    credentials: 'same-origin', cache: 'no-store', redirect: 'error', signal,
    headers: { Accept: 'application/json' },
  })
  if (!response.ok) throw new Error('Library catalog request failed (' + response.status + ')')
  if (!response.headers.get('content-type')?.toLowerCase().includes('application/json'))
    throw new Error('Library catalog returned a non-JSON response')
  return decodeLibraryCatalog(await readQecResponse(response, 256 * 1024, signal))
}
