
import { useState } from 'react'

import {
  defaultResearchPreferences,
  loadResearchPreferences,
  saveResearchPreferences,
} from '../types/preferences'

import type {
  ResearchTheme,
} from '../types/preferences'

export function useResearchPreferences(
  ownerId: string,
) {
  const [preferences, setPreferences] =
    useState(() => {
      try {
        return loadResearchPreferences(
          localStorage,
          ownerId,
        )
      } catch {
        return defaultResearchPreferences()
      }
    })

  const [preferencesSaveFailed, setPreferencesSaveFailed] =
    useState(false)

  function setTheme(theme: ResearchTheme) {
    const next = {
      ...preferences,
      theme,
    }

    setPreferences(next)

    try {
      setPreferencesSaveFailed(
        !saveResearchPreferences(
          localStorage,
          ownerId,
          next,
        ),
      )
    } catch {
      setPreferencesSaveFailed(true)
    }
  }

  return {
    preferences,
    setTheme,
    preferencesSaveFailed,
  }
}
