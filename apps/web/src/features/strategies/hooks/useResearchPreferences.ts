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

import {
  normalizeFilesPreferences,
} from '../types/filesPreferences'

import type {
  FilesPreferences,
} from '../types/filesPreferences'

import {
  updateShortcutOverride,
} from '../types/shortcutPreferences'

import type {
  ConfigurableAction,
} from '../types/shortcutPreferences'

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

  function setTheme(theme: ResearchTheme) {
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

  function setShortcut(
    action: ConfigurableAction,
    binding: string | null,
  ) {
    const current =
      currentPreferences.current

    commit({
      ...current,

      shortcuts: updateShortcutOverride(
        current.shortcuts,
        action,
        binding,
      ),
    })
  }

  function resetShortcuts() {
    commit({
      ...currentPreferences.current,
      shortcuts: {},
    })
  }

  function setFilesPreferences(
    patch: Partial<FilesPreferences>,
  ) {
    const current =
      currentPreferences.current

    commit({
      ...current,

      files: normalizeFilesPreferences({
        ...current.files,
        ...patch,
      }),
    })
  }

  function resetAllPreferences() {
    commit(defaultResearchPreferences())
  }

  function replacePreferences(
    imported: ResearchPreferences,
  ) {
    commit(imported)
  }

  return {
    preferences,
    preferencesSaveFailed,

    setTheme,
    setEditorPreferences,
    resetEditorPreferences,

    setShortcut,
    resetShortcuts,

    setFilesPreferences,

    resetAllPreferences,
    replacePreferences,
  }
}