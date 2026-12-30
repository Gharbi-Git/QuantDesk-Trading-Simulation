import {
  defaultFilesPreferences,
  MAX_AUTOSAVE_DELAY,
  MIN_AUTOSAVE_DELAY,
} from '../../types/filesPreferences'

import type {
  FilesPreferences,
} from '../../types/filesPreferences'

import {
  matchesSettingsSearch,
} from './EditorPreferencesPanel'

type Props = {
  preferences: FilesPreferences
  query: string

  onChange: (
    patch: Partial<FilesPreferences>,
  ) => void
}

function matchesEnabled(query: string) {
  return matchesSettingsSearch(
    query,
    'files autosave',
    'enable automatic saving',
    'save workspace on changes',
  )
}

function matchesDelay(query: string) {
  return matchesSettingsSearch(
    query,
    'files autosave',
    'delay milliseconds debounce timer',
  )
}

function matchesProtection(query: string) {
  return matchesSettingsSearch(
    query,
    'files autosave',
    'unsaved change protection',
    'manual save warning',
  )
}

export function hasFilesSettingsMatches(
  query: string,
): boolean {
  return (
    matchesEnabled(query) ||
    matchesDelay(query) ||
    matchesProtection(query)
  )
}

export function FilesPreferencesPanel({
  preferences,
  query,
  onChange,
}: Props) {
  return (
    <section className="rs-files-preferences">

      <div className="rs-editor-preferences-heading">
        <h2>Files &amp; Autosave</h2>

        <button
          type="button"
          className="rs-settings-reset"
          onClick={() =>
            onChange(defaultFilesPreferences())
          }
        >
          Restore defaults
        </button>
      </div>

      {matchesEnabled(query) && (
        <div className="rs-editor-setting-row">
          <div className="rs-editor-setting-info">
            <div className="rs-editor-setting-title">
              Enable autosave
            </div>

            <p>
              Automatically saves modified research
              files to the server for online projects (as committed revisions).
            </p>
          </div>

          <div className="rs-editor-setting-control">
            <input
              type="checkbox"
              className="rs-editor-setting-checkbox"
              aria-label="Enable autosave"
              checked={preferences.enabled}
              onChange={(event) =>
                onChange({
                  enabled:
                    event.currentTarget.checked,
                })
              }
            />
          </div>
        </div>
      )}

      {matchesDelay(query) && (
        <div className="rs-editor-setting-row">
          <div className="rs-editor-setting-info">
            <div className="rs-editor-setting-title">
              Autosave delay
            </div>

            <p>
              Time to wait after the last modification
              before saving the workspace.
            </p>
          </div>

          <div className="rs-editor-setting-control">
            <div className="rs-editor-setting-range">

              <input
                type="range"
                aria-label="Autosave delay"
                min={MIN_AUTOSAVE_DELAY}
                max={MAX_AUTOSAVE_DELAY}
                step={50}
                value={preferences.delayMs}
                disabled={!preferences.enabled}
                onChange={(event) =>
                  onChange({
                    delayMs: Number(
                      event.currentTarget.value,
                    ),
                  })
                }
              />

              <output className="rs-autosave-delay-value">
                {preferences.delayMs} ms
              </output>

            </div>
          </div>
        </div>
      )}

      {matchesProtection(query) && (
        <div className="rs-editor-setting-row">
          <div className="rs-editor-setting-info">
            <div className="rs-editor-setting-title">
              Unsaved-change protection
            </div>

            <p>
              Warns before leaving the page with
              unsaved modifications. Manual saving
              remains available when autosave is off.
            </p>
          </div>

          <div className="rs-editor-setting-control">
            <span className="rs-preference-readonly">
              Always enabled
            </span>
          </div>
        </div>
      )}

      {!preferences.enabled && (
        <p className="rs-settings-description">
          Autosave is disabled. Use the Save button or
          your configured Save Workspace shortcut.
        </p>
      )}

    </section>
  )
}