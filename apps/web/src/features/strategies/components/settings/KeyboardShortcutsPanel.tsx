import { useState } from 'react'
import type { KeyboardEvent } from 'react'

import { Pencil, RotateCcw } from 'lucide-react'

import {
  captureCustomShortcut,
  getShortcutLabel,
  SHORTCUT_DEFINITIONS,
  validateShortcutBinding,
} from '../../types/shortcutPreferences'

import type {
  ConfigurableAction,
  ShortcutOverrides,
} from '../../types/shortcutPreferences'

import {
  matchesSettingsSearch,
} from './EditorPreferencesPanel'

type Props = {
  shortcuts: ShortcutOverrides
  query: string

  onChange: (
    action: ConfigurableAction,
    binding: string | null,
  ) => void

  onReset: () => void
}

function matchingShortcuts(
  query: string,
  shortcuts: ShortcutOverrides,
) {
  return SHORTCUT_DEFINITIONS.filter(
    (definition) =>
      matchesSettingsSearch(
        query,
        'keyboard shortcuts keybindings',
        definition.action,
        definition.label,
        getShortcutLabel(
          definition.action,
          shortcuts,
        ),
      ),
  )
}

export function hasShortcutSettingsMatches(
  query: string,
  shortcuts: ShortcutOverrides,
): boolean {
  return matchingShortcuts(
    query,
    shortcuts,
  ).length > 0
}

export function KeyboardShortcutsPanel({
  shortcuts,
  query,
  onChange,
  onReset,
}: Props) {
  const [recording, setRecording] =
    useState<ConfigurableAction | null>(null)

  const [error, setError] = useState('')

  const definitions = matchingShortcuts(
    query,
    shortcuts,
  )

  function recordKey(
    event: KeyboardEvent<HTMLButtonElement>,
    action: ConfigurableAction,
  ) {
    if (recording !== action) {
      return
    }

    // Keep normal keyboard navigation available.
    if (event.key === 'Tab') {
      setRecording(null)
      setError('')
      return
    }

    event.preventDefault()
    event.stopPropagation()

    if (event.key === 'Escape') {
      setRecording(null)
      setError('')
      return
    }

    if (
      event.repeat ||
      event.nativeEvent.isComposing ||
      event.getModifierState('AltGraph')
    ) {
      return
    }

    // Ignore modifier-only key presses.
    if (
      ['Alt', 'Shift', 'Control', 'Meta'].includes(
        event.key,
      )
    ) {
      return
    }

    const binding = captureCustomShortcut(event)

    if (!binding) {
      setError(
        'Use Alt+Shift followed by a letter.',
      )
      return
    }

    const conflict = validateShortcutBinding(
      action,
      binding,
      shortcuts,
    )

    if (conflict) {
      setError(conflict)
      return
    }

    try {
      onChange(action, binding)

      setRecording(null)
      setError('')
    } catch (cause) {
      setError(
        cause instanceof Error
          ? cause.message
          : 'Unable to change this shortcut.',
      )
    }
  }

  if (!definitions.length) {
    return null
  }

  return (
    <section className="rs-shortcuts-preferences">

      <div className="rs-editor-preferences-heading">
        <h2>Keyboard Shortcuts</h2>

        <button
          type="button"
          className="rs-settings-reset"
          onClick={() => {
            if (
              window.confirm(
                'Restore all default keyboard shortcuts?',
              )
            ) {
              onReset()
              setRecording(null)
              setError('')
            }
          }}
        >
          Restore defaults
        </button>
      </div>

      <p className="rs-settings-description">
        Select a keybinding and press Alt+Shift
        followed by a letter. Press Escape to cancel.
        Native editor shortcuts are not changed.
      </p>

      {error && (
        <div
          className="rs-preference-error"
          role="alert"
        >
          {error}
        </div>
      )}

      <div className="rs-shortcut-table">

        <div
          className="rs-shortcut-table-header"
          aria-hidden="true"
        >
          <span>Command</span>
          <span>Keybinding</span>
          <span />
        </div>

        {definitions.map((definition) => {
          const action = definition.action
          const customized = Boolean(shortcuts[action])
          const active = recording === action

          return (
            <div
              key={action}
              className="rs-shortcut-row"
            >
              <div className="rs-shortcut-command">
                <span>
                  {definition.label}
                </span>

                {customized && (
                  <small>Modified</small>
                )}
              </div>

              <button
                type="button"
                data-rs-shortcut-recorder={
                  active ? 'true' : undefined
                }
                className={[
                  'rs-shortcut-binding',
                  active
                    ? 'rs-shortcut-recording'
                    : '',
                ].join(' ')}
                title={`Change ${definition.label} shortcut`}
                aria-label={`Change ${definition.label} shortcut`}
                onClick={() => {
                  setRecording(
                    active ? null : action,
                  )
                  setError('')
                }}
                onBlur={() => {
                  setRecording((previous) =>
                    previous === action
                      ? null
                      : previous,
                  )

                  setError('')
                }}
                onKeyDown={(event) =>
                  recordKey(event, action)
                }
              >
                <span>
                  {active
                    ? 'Press shortcut…'
                    : getShortcutLabel(
                        action,
                        shortcuts,
                      )}
                </span>

                {!active && (
                  <Pencil
                    size={13}
                    aria-hidden="true"
                  />
                )}
              </button>

              <button
                type="button"
                className="rs-shortcut-reset"
                disabled={!customized}
                title="Restore default shortcut"
                aria-label={`Restore ${definition.label} default shortcut`}
                onClick={() => {
                  onChange(action, null)
                  setRecording(null)
                  setError('')
                }}
              >
                <RotateCcw size={15} />
              </button>
            </div>
          )
        })}

      </div>

      <p className="rs-settings-description rs-shortcut-note">
        Reassigning a command replaces its original
        workbench keybindings. Commands remain available
        through the command palette.
      </p>

    </section>
  )
}