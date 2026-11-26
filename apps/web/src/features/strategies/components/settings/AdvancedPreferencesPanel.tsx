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

  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')

  useEffect(() => {
    mounted.current = true

    return () => {
      mounted.current = false
    }
  }, [])

  function exportPreferences() {
    setMessage('')
    setError('')

    try {
      const content =
        exportResearchPreferences(preferences)

      const blob = new Blob(
        [content],
        { type: 'application/json' },
      )

      const url = URL.createObjectURL(blob)
      const anchor = document.createElement('a')

      try {
        anchor.href = url
        anchor.download =
          'quantdesk-research-preferences.json'

        document.body.appendChild(anchor)
        anchor.click()
      } finally {
        anchor.remove()

        window.setTimeout(() => {
          URL.revokeObjectURL(url)
        }, 1000)
      }

      setMessage('Preferences export requested.')
    } catch {
      setError('Unable to export preferences.')
    }
  }

  async function importFile(file: File) {
    setBusy(true)
    setMessage('')
    setError('')

    try {
      if (file.size > MAX_PREFERENCES_FILE_SIZE) {
        throw new Error(
          'The preferences file exceeds 64 KB.',
        )
      }

      const content = await file.text()

      if (!mounted.current) return

      const imported =
        importResearchPreferences(content)

      if (
        !window.confirm(
          'Replace your current preferences with the imported settings? Missing or invalid settings will use defaults.',
        )
      ) {
        return
      }

      onImport(imported)

      setMessage(
        'Imported preferences applied.',
      )
    } catch (cause) {
      if (!mounted.current) return

      setError(
        cause instanceof Error
          ? cause.message
          : 'Unable to import preferences.',
      )
    } finally {
      if (mounted.current) {
        setBusy(false)
      }
    }
  }

  function resetPreferences() {
    if (
      !window.confirm(
        'Restore all Research Studio preferences? Your projects and source files will not be deleted.',
      )
    ) {
      return
    }

    onReset()

    setMessage('Default preferences restored.')
    setError('')
  }

  return (
    <section className="rs-advanced-preferences">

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
              onClick={() =>
                fileInputRef.current?.click()
              }
            >
              <Upload size={15} />
              {busy ? 'Importing…' : 'Import JSON'}
            </button>
          </div>
        </div>
      )}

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
              onClick={resetPreferences}
            >
              <RotateCcw size={15} />
              Restore all
            </button>
          </div>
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