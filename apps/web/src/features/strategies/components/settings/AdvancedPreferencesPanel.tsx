import {
  useEffect,
  useRef,
  useState,
} from 'react'

import {
  Download,
  Upload,
  RotateCcw,
} from 'lucide-react'

import {
  confirmResearchAction,
} from '../feedback/researchDialogs'

import {
  exportResearchPreferences,
  importResearchPreferences,
  MAX_PREFERENCES_FILE_SIZE,
} from '../../types/preferencesTransfer'

import type {
  ResearchPreferences,
} from '../../types/preferences'

import {
  matchesSettingsSearch,
} from './EditorPreferencesPanel'

type Props = {
  preferences: ResearchPreferences
  query: string

  onImport: (
    preferences: ResearchPreferences,
  ) => void

  onReset: () => void
}

function matchesExport(query: string) {
  return matchesSettingsSearch(
    query,
    'advanced preferences',
    'export download backup JSON settings',
  )
}

function matchesImport(query: string) {
  return matchesSettingsSearch(
    query,
    'advanced preferences',
    'import upload restore JSON settings',
  )
}

function matchesReset(query: string) {
  return matchesSettingsSearch(
    query,
    'advanced preferences',
    'reset restore all default settings',
  )
}

export function hasAdvancedSettingsMatches(
  query: string,
): boolean {
  return (
    matchesExport(query) ||
    matchesImport(query) ||
    matchesReset(query)
  )
}

export function AdvancedPreferencesPanel({
  preferences,
  query,
  onImport,
  onReset,
}: Props) {
  const fileInputRef =
    useRef<HTMLInputElement>(null)

  const mounted = useRef(true)

  const operationPending = useRef(false)

  const [busy, setBusy] = useState(false)

  const [message, setMessage] = useState('')

  const [error, setError] = useState('')

  useEffect(() => {
    mounted.current = true

    return () => {
      mounted.current = false
    }
  }, [])

  // ----------------------------------------
  // Operation lifecycle
  // ----------------------------------------

  function beginOperation(): boolean {
    if (operationPending.current) {
      return false
    }

    operationPending.current = true

    setBusy(true)
    setMessage('')
    setError('')

    return true
  }

  function finishOperation() {
    operationPending.current = false

    if (mounted.current) {
      setBusy(false)
    }
  }

  // ----------------------------------------
  // Export preferences
  // ----------------------------------------

  function exportPreferences() {
    if (!beginOperation()) return

    try {
      const content =
        exportResearchPreferences(preferences)

      const blob = new Blob(
        [content],
        {
          type: 'application/json',
        },
      )

      const url = URL.createObjectURL(blob)

      const anchor =
        document.createElement('a')

      try {
        anchor.href = url

        anchor.download =
          'quantdesk-research-preferences.json'

        anchor.style.display = 'none'

        const host =
          fileInputRef.current?.closest('dialog') ??
          document.body

        host.appendChild(anchor)

        anchor.click()
      } finally {
        anchor.remove()

        window.setTimeout(() => {
          URL.revokeObjectURL(url)
        }, 1000)
      }

      setMessage(
        'Preferences export requested.',
      )
    } catch (cause) {
      console.error(
        '[QuantDesk] Preferences export failed:',
        cause,
      )

      setError(
        'Unable to export preferences.',
      )
    } finally {
      finishOperation()
    }
  }

  // ----------------------------------------
  // Import preferences
  // ----------------------------------------

  async function importFile(file: File) {
    if (!beginOperation()) return

    try {
      if (
        file.size > MAX_PREFERENCES_FILE_SIZE
      ) {
        throw new Error(
          'The preferences file exceeds 64 KB.',
        )
      }

      // Read the selected JSON file.

      const content = await file.text()

      if (!mounted.current) {
        return
      }

      // Validate and normalize the preferences
      // before asking the user to confirm.

      const imported =
        importResearchPreferences(content)

      const confirmed =
        await confirmResearchAction({
          title: 'Import preferences?',

          message:
            'Your current preferences will be replaced by the imported settings.',

          detail:
            'Missing or invalid settings will use defaults. Your research projects and source files are unaffected.',

          confirmLabel: 'Import preferences',
        })

      if (
        !confirmed ||
        !mounted.current
      ) {
        return
      }

      // Apply the validated preferences.

      onImport(imported)

      setMessage(
        'Imported preferences applied.',
      )
    } catch (cause) {
      console.error(
        '[QuantDesk] Preferences import failed:',
        cause,
      )

      if (!mounted.current) {
        return
      }

      setError(
        cause instanceof Error
          ? cause.message
          : 'Unable to import preferences.',
      )
    } finally {
      finishOperation()
    }
  }

  // ----------------------------------------
  // Restore all preferences
  // ----------------------------------------

  async function resetPreferences() {
    if (!beginOperation()) return

    try {
      const confirmed =
        await confirmResearchAction({
          title: 'Restore all preferences?',

          message:
            'Your theme, editor settings, keyboard shortcuts and autosave configuration will return to their defaults.',

          detail:
            'Your research projects and source files will not be deleted.',

          confirmLabel: 'Restore all',
        })

      if (
        !confirmed ||
        !mounted.current
      ) {
        return
      }

      // Restore defaults and persist them.

      onReset()

      setMessage(
        'Default preferences restored.',
      )
    } catch (cause) {
      console.error(
        '[QuantDesk] Preferences reset failed:',
        cause,
      )

      if (!mounted.current) {
        return
      }

      setError(
        cause instanceof Error
          ? cause.message
          : 'Unable to restore preferences.',
      )
    } finally {
      finishOperation()
    }
  }

  // ----------------------------------------
  // Advanced preferences interface
  // ----------------------------------------

  return (
    <section
      className="rs-advanced-preferences"
      aria-busy={busy}
    >
      <h2>Advanced</h2>

      <input
        ref={fileInputRef}
        type="file"
        accept=".json,application/json"
        hidden
        onChange={(event) => {
          const file =
            event.currentTarget.files?.[0]

          event.currentTarget.value = ''

          if (file) {
            void importFile(file)
          }
        }}
      />

      {/* Export preferences */}

      {matchesExport(query) && (
        <div className="rs-editor-setting-row">

          <div className="rs-editor-setting-info">

            <div className="rs-editor-setting-title">
              Export preferences
            </div>

            <p>
              Save your current settings as a JSON
              file. Research files are not included.
            </p>

          </div>

          <div className="rs-editor-setting-control">

            <button
              type="button"
              className="rs-preference-action"
              onClick={exportPreferences}
              disabled={busy}
            >
              <Download size={15} />

              Export JSON
            </button>

          </div>

        </div>
      )}

      {/* Import preferences */}

      {matchesImport(query) && (
        <div className="rs-editor-setting-row">

          <div className="rs-editor-setting-info">

            <div className="rs-editor-setting-title">
              Import preferences
            </div>

            <p>
              Load previously exported preferences.
              Current settings will be replaced after
              confirmation.
            </p>

          </div>

          <div className="rs-editor-setting-control">

            <button
              type="button"
              className="rs-preference-action"
              disabled={busy}
              onClick={() => {
                if (!operationPending.current) {
                  fileInputRef.current?.click()
                }
              }}
            >
              <Upload size={15} />

              Import JSON
            </button>

          </div>

        </div>
      )}

      {/* Restore all preferences */}

      {matchesReset(query) && (
        <div className="rs-editor-setting-row">

          <div className="rs-editor-setting-info">

            <div className="rs-editor-setting-title">
              Restore all defaults
            </div>

            <p>
              Resets the theme, editor preferences,
              keyboard shortcuts and autosave.
              Projects are preserved.
            </p>

          </div>

          <div className="rs-editor-setting-control">

            <button
              type="button"
              className="rs-preference-action rs-preference-danger"
              disabled={busy}
              onClick={() => {
                void resetPreferences()
              }}
            >
              <RotateCcw size={15} />

              Restore all
            </button>

          </div>

        </div>
      )}

      {/* Operation feedback */}

      {busy && (
        <div
          className="rs-preference-message"
          role="status"
        >
          Preference operation in progress…
        </div>
      )}

      {error && (
        <div
          className="rs-preference-error"
          role="alert"
        >
          {error}
        </div>
      )}

      {message && (
        <div
          className="rs-preference-message"
          role="status"
        >
          {message}
        </div>
      )}

    </section>
  )
}