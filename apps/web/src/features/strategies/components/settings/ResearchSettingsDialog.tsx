
import {
  useEffect,
  useId,
  useRef,
  useState,
} from 'react'

import {
  Search,
  X,
} from 'lucide-react'

import {
  RESEARCH_THEMES,
} from '../../types/preferences'

import type {
  ResearchPreferences,
  ResearchTheme,
} from '../../types/preferences'

import './research-settings.css'

type Props = {
  preferences: ResearchPreferences
  saveFailed: boolean
  onThemeChange: (theme: ResearchTheme) => void
  onDismiss: () => void
}

export function ResearchSettingsDialog({
  preferences,
  saveFailed,
  onThemeChange,
  onDismiss,
}: Props) {
  const dialogRef =
    useRef<HTMLDialogElement>(null)

  const searchRef =
    useRef<HTMLInputElement>(null)

  const titleId = useId()
  const radioName = useId()

  const [query, setQuery] = useState('')

  // Native modal dialog:
  // keyboard focus remains inside settings.

  useEffect(() => {
    const dialog = dialogRef.current

    if (!dialog) return

    if (!dialog.open) {
      dialog.showModal()
    }

    searchRef.current?.focus()

    return () => {
      if (dialog.open) {
        dialog.close()
      }
    }
  }, [])

  const search =
    query.trim().toLowerCase()

  const keywords = search
    .split(/\s+/)
    .filter(Boolean)

  const visibleThemes =
    RESEARCH_THEMES.filter((theme) => {
      const searchable = [
        'appearance',
        'color theme',
        'editor',
        'workbench',
        theme.label,
        theme.description,
      ]
        .join(' ')
        .toLowerCase()

      return keywords.every(
        (keyword) =>
          searchable.includes(keyword),
      )
    })

  return (
    <dialog
      ref={dialogRef}
      className="rs-settings-dialog"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault()
        onDismiss()
      }}
      onClick={(event) => {
        if (
          event.target ===
          event.currentTarget
        ) {
          onDismiss()
        }
      }}
    >
      <div className="rs-settings-shell">

        {/* Settings header */}

        <header className="rs-settings-header">
          <div>
            <h1 id={titleId}>
              Settings
            </h1>

            <p>
              Research Studio preferences
            </p>
          </div>

          <button
            type="button"
            className="rs-settings-close"
            title="Close settings (Esc)"
            aria-label="Close settings"
            onClick={onDismiss}
          >
            <X size={20} />
          </button>
        </header>

        {/* Search settings */}

        <div className="rs-settings-search">
          <Search
            size={17}
            aria-hidden="true"
          />

          <input
            ref={searchRef}
            type="search"
            placeholder="Search settings"
            aria-label="Search settings"
            value={query}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) =>
              setQuery(
                event.currentTarget.value,
              )
            }
          />

          {query && (
            <button
              type="button"
              aria-label="Clear settings search"
              onClick={() => {
                setQuery('')
                searchRef.current?.focus()
              }}
            >
              <X size={15} />
            </button>
          )}
        </div>

        {/* Settings navigation and content */}

        <div className="rs-settings-body">

          <aside
            className="rs-settings-navigation"
            aria-label="Settings categories"
          >
            <div className="rs-settings-nav-title">
              User
            </div>

            <div className="rs-settings-category">
              Appearance
            </div>
          </aside>

          <section className="rs-settings-content">

            <h2>Appearance</h2>

            {visibleThemes.length > 0 ? (
              <fieldset className="rs-theme-fieldset">

                <legend>Color Theme</legend>

                <p className="rs-settings-description">
                  Select the appearance of the
                  workbench and code editors.
                  Changes are applied immediately.
                </p>

                <div className="rs-theme-grid">
                  {visibleThemes.map((theme) => (
                    <label
                      key={theme.id}
                      className={[
                        'rs-theme-option',

                        preferences.theme === theme.id
                          ? 'rs-theme-option-selected'
                          : '',
                      ].join(' ')}
                    >
                      {/* Theme preview */}

                      <div
                        className="rs-theme-preview"
                        aria-hidden="true"
                        style={{
                          backgroundColor:
                            theme.background,

                          color:
                            theme.foreground,
                        }}
                      >
                        <div
                          className="rs-theme-preview-toolbar"
                          style={{
                            backgroundColor:
                              theme.panel,
                          }}
                        />

                        <div className="rs-theme-preview-body">

                          <div
                            className="rs-theme-preview-sidebar"
                            style={{
                              backgroundColor:
                                theme.panel,
                            }}
                          >
                            <span>main.py</span>
                            <span>signals.py</span>
                            <span>README.md</span>
                          </div>

                          <div className="rs-theme-preview-editor">

                            <span
                              style={{
                                color: theme.accent,
                              }}
                            >
                              import numpy as np
                            </span>

                            <span>&nbsp;</span>

                            <span
                              style={{
                                color: theme.accent,
                              }}
                            >
                              def signal(prices):
                            </span>

                            <span>
                              &nbsp;&nbsp;return prices.mean()
                            </span>

                          </div>
                        </div>

                        <div
                          className="rs-theme-preview-footer"
                          style={{
                            backgroundColor:
                              theme.panel,
                          }}
                        />
                      </div>

                      {/* Accessible theme selector */}

                      <div className="rs-theme-option-label">

                        <input
                          type="radio"
                          name={radioName}
                          value={theme.id}
                          checked={
                            preferences.theme ===
                            theme.id
                          }
                          onChange={() =>
                            onThemeChange(theme.id)
                          }
                        />

                        <span>
                          {theme.label}
                        </span>

                      </div>

                      <span className="rs-theme-option-description">
                        {theme.description}
                      </span>

                    </label>
                  ))}
                </div>

              </fieldset>
            ) : (
              <div
                className="rs-settings-empty"
                role="status"
              >
                No matching settings.
              </div>
            )}

          </section>

        </div>

        {/* Persistence feedback */}

        <footer
          className="rs-settings-footer"
          role="status"
        >
          {saveFailed ? (
            <span className="rs-settings-error">
              Preferences could not be saved.
              Changes apply to this session only.
            </span>
          ) : (
            <span>
              Preferences are saved automatically
              for your account in this browser.
            </span>
          )}
        </footer>

      </div>
    </dialog>
  )
}
