
import { useRef, useState } from 'react'

import {
  defaultEditorPreferences,
  defaultResearchPreferences,
  loadResearchPreferences,
  mergeEditorPreferences,
  normalizeResearchPreferences,
  saveResearchPreferences,
} from '../types/preferences'

import type {
  EditorPreferences,
  ResearchPreferences,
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

  const currentPreferences =
    useRef(preferences)

  const [
    preferencesSaveFailed,
    setPreferencesSaveFailed,
  ] = useState(false)

  function commit(
    value: ResearchPreferences,
  ) {
    const next =
      normalizeResearchPreferences(value)

    currentPreferences.current = next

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

  function setTheme(
    theme: ResearchTheme,
  ) {
    commit({
      ...currentPreferences.current,
      theme,
    })
  }

  function setEditorPreferences(
    patch: Partial<EditorPreferences>,
  ) {
    commit(
      mergeEditorPreferences(
        currentPreferences.current,
        patch,
      ),
    )
  }

  function resetEditorPreferences() {
    commit({
      ...currentPreferences.current,
      editor: defaultEditorPreferences(),
    })
  }

  return {
    preferences,
    setTheme,
    setEditorPreferences,
    resetEditorPreferences,
    preferencesSaveFailed,
  }
}
