import {
  normalizeResearchPreferences,
} from './preferences'

import type {
  ResearchPreferences,
} from './preferences'

export const MAX_PREFERENCES_FILE_SIZE =
  64 * 1024

export function exportResearchPreferences(
  preferences: ResearchPreferences,
): string {
  return JSON.stringify(
    {
      version: 1,
      preferences:
        normalizeResearchPreferences(preferences),
    },
    null,
    2,
  )
}

export function importResearchPreferences(
  content: string,
): ResearchPreferences {
  const size =
    new TextEncoder().encode(content).byteLength

  if (size > MAX_PREFERENCES_FILE_SIZE) {
    throw new Error(
      'The preferences file exceeds 64 KB.',
    )
  }

  let parsed: unknown

  try {
    parsed = JSON.parse(content)
  } catch {
    throw new Error(
      'The selected file is not valid JSON.',
    )
  }

  if (
    !parsed ||
    typeof parsed !== 'object' ||
    Array.isArray(parsed)
  ) {
    throw new Error(
      'Invalid preferences file.',
    )
  }

  const document =
    parsed as Record<string, unknown>

  if (document.version !== 1) {
    throw new Error(
      'Unsupported preferences file version.',
    )
  }

  if (
    !document.preferences ||
    typeof document.preferences !== 'object' ||
    Array.isArray(document.preferences)
  ) {
    throw new Error(
      'The preferences object is missing.',
    )
  }

  const preferences =
    document.preferences as Record<string, unknown>

  const supportedKeys = [
    'theme',
    'editor',
    'shortcuts',
    'files',
  ]

  if (
    !supportedKeys.some(
      (key) => Object.hasOwn(preferences, key),
    )
  ) {
    throw new Error(
      'The file contains no recognized preferences.',
    )
  }

  return normalizeResearchPreferences(preferences)
}