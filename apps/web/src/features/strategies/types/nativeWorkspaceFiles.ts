import { validateName, type WorkspaceFile, type WorkspaceNode } from './workspace'
import { bytesToBase64 } from './researchGeneratedFiles'

export const NATIVE_FILE_LIMIT = 2 * 1024 * 1024

export function nativeFileBytes(file: Pick<WorkspaceFile, 'content' | 'binary'>): Uint8Array<ArrayBuffer> {
  if (!file.binary) return new TextEncoder().encode(file.content)
  if (file.content.length > Math.ceil(NATIVE_FILE_LIMIT / 3) * 4) throw new Error('Native file exceeds size limit.')
  const decoded = atob(file.content)
  if (decoded.length > NATIVE_FILE_LIMIT || btoa(decoded) !== file.content) throw new Error('Invalid canonical binary data.')
  return Uint8Array.from(decoded, char => char.charCodeAt(0))
}

export function prepareNativeWorkspaceFile(name: string, bytes: Uint8Array): {
  name: string; content: string; binary?: true
} {
  if (bytes.length > NATIVE_FILE_LIMIT) throw new Error('File exceeds 2 MiB.')
  // Preserve raw bytes for all binary extensions regardless of whether the bytes happen to decode.
  if (!/\.(png|jpg|jpeg|parquet|pqt|npy|npz|bin|pdf|zip)$/i.test(name)) {
    try {
      const text = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes)
      if (!/[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/.test(text)) return { name, content: text }
    } catch { /* native file retains its exact original bytes */ }
  }
  return { name, content: bytesToBase64(bytes), binary: true }
}

/** Import an explicit historical export at its original project-relative path.
 * Never replaces an existing node and never mutates the input tree. */
export function insertNativeFileAtPath(nodes: WorkspaceNode[], relativePath: string,
  file: Pick<WorkspaceFile, 'content' | 'binary'>, nextId: () => string): {
    nodes: WorkspaceNode[]; id: string
  } {
  const parts = relativePath.split('/')
  if (!parts.length || parts.length > 16 || parts.some(p => !p || p === '.' || p === '..' || p.includes('\\')))
    throw new Error('Invalid project-relative file path.')
  const next = [...nodes]
  let parentId: string | null = null
  for (const segment of parts.slice(0, -1)) {
    const existing = next.find(n => n.parentId === parentId && n.name === segment)
    if (existing) {
      if (existing.kind !== 'folder') throw new Error('Export path overlaps an existing file.')
      parentId = existing.id
      continue
    }
    const error = validateName(next, parentId, segment)
    if (error) throw new Error(error)
    const id = nextId()
    next.push({id, parentId, kind:'folder', name:segment})
    parentId = id
  }
  const name = parts.at(-1)!
  const error = validateName(next, parentId, name)
  if (error) throw new Error(error)
  const id = nextId()
  next.push({id, parentId, kind:'file', name, ...file})
  return {nodes:next,id}
}
