export type FilesPreferences = {
  enabled: boolean
  delayMs: number
}

export const MIN_AUTOSAVE_DELAY = 250
export const MAX_AUTOSAVE_DELAY = 5000

export function defaultFilesPreferences():
  FilesPreferences {
  return {
    enabled: true,
    delayMs: 700,
  }
}

export function normalizeFilesPreferences(
  value: unknown,
): FilesPreferences {
  const defaults = defaultFilesPreferences()

  if (
    !value ||
    typeof value !== 'object' ||
    Array.isArray(value)
  ) {
    return defaults
  }

  const raw = value as Record<string, unknown>

  const delayMs =
    typeof raw.delayMs === 'number' &&
    Number.isFinite(raw.delayMs)
      ? Math.min(
          MAX_AUTOSAVE_DELAY,
          Math.max(
            MIN_AUTOSAVE_DELAY,
            Math.round(raw.delayMs),
          ),
        )
      : defaults.delayMs

  return {
    enabled:
      typeof raw.enabled === 'boolean'
        ? raw.enabled
        : defaults.enabled,

    delayMs,
  }
}