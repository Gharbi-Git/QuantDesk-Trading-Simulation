
export type ResearchTheme =
  | 'graphite'
  | 'dark'
  | 'light'
  | 'high-contrast'

export type ResearchPreferences = {
  theme: ResearchTheme
}

type StorageService = Pick<
  Storage,
  'getItem' | 'setItem'
>

export const RESEARCH_THEMES = [
  {
    id: 'graphite',
    label: 'Graphite',
    description: 'The original QuantDesk workspace.',
    background: '#191b1e',
    panel: '#303238',
    foreground: '#d4d7dd',
    accent: '#86a9d2',
  },
  {
    id: 'dark',
    label: 'Dark',
    description: 'Deep neutral colors for focused editing.',
    background: '#111317',
    panel: '#23262b',
    foreground: '#e1e4e8',
    accent: '#81b2e0',
  },
  {
    id: 'light',
    label: 'Light',
    description: 'A bright and clean research workspace.',
    background: '#ffffff',
    panel: '#e7e9ed',
    foreground: '#26313d',
    accent: '#315b92',
  },
  {
    id: 'high-contrast',
    label: 'High Contrast',
    description: 'Strong visual separation and contrast.',
    background: '#000000',
    panel: '#222222',
    foreground: '#ffffff',
    accent: '#ffff00',
  },
] as const

export function defaultResearchPreferences():
  ResearchPreferences {
  return {
    theme: 'graphite',
  }
}

export function isResearchTheme(
  value: unknown,
): value is ResearchTheme {
  return RESEARCH_THEMES.some(
    (theme) => theme.id === value,
  )
}

export function normalizeResearchPreferences(
  value: unknown,
): ResearchPreferences {
  if (
    !value ||
    typeof value !== 'object' ||
    Array.isArray(value)
  ) {
    return defaultResearchPreferences()
  }

  const raw = value as Record<string, unknown>

  return {
    theme: isResearchTheme(raw.theme)
      ? raw.theme
      : 'graphite',
  }
}

export function preferencesKey(
  ownerId: string,
): string {
  return `quantdesk.research.preferences.v1:${ownerId}`
}

export function loadResearchPreferences(
  storage: StorageService,
  ownerId: string,
): ResearchPreferences {
  try {
    const raw = storage.getItem(
      preferencesKey(ownerId),
    )

    if (!raw) {
      return defaultResearchPreferences()
    }

    const parsed = JSON.parse(raw)

    if (parsed?.version !== 1) {
      return defaultResearchPreferences()
    }

    return normalizeResearchPreferences(
      parsed.preferences,
    )
  } catch {
    return defaultResearchPreferences()
  }
}

export function saveResearchPreferences(
  storage: StorageService,
  ownerId: string,
  preferences: ResearchPreferences,
): boolean {
  try {
    storage.setItem(
      preferencesKey(ownerId),
      JSON.stringify({
        version: 1,
        preferences:
          normalizeResearchPreferences(
            preferences,
          ),
      }),
    )

    return true
  } catch {
    return false
  }
}

export function resolveMonacoTheme(
  theme: ResearchTheme,
  graphiteTheme: string,
): string {
  switch (theme) {
    case 'graphite':
      return graphiteTheme

    case 'dark':
      return 'vs-dark'

    case 'light':
      return 'vs'

    case 'high-contrast':
      return 'hc-black'
  }
}
