import {
  KeyboardShortcutsPanel,
  hasShortcutSettingsMatches,
} from './KeyboardShortcutsPanel'

import {
  FilesPreferencesPanel,
  hasFilesSettingsMatches,
} from './FilesPreferencesPanel'

import {
  AdvancedPreferencesPanel,
  hasAdvancedSettingsMatches,
} from './AdvancedPreferencesPanel'

import type { ConfigurableAction } from '../../types/shortcutPreferences'
import type { FilesPreferences } from '../../types/filesPreferences'

import './advanced-preferences.css'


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
  EditorPreferences,
  ResearchPreferences,
  ResearchTheme,
} from '../../types/preferences'

import {
  EditorPreferencesPanel,
  hasEditorSettingsMatches,
  matchesSettingsSearch,
} from './EditorPreferencesPanel'

import './research-settings.css'
import './editor-preferences.css'

type Category =
  | 'appearance'
  | 'editor'
  | 'shortcuts'
  | 'files'
  | 'advanced'

type Props = {
  preferences: ResearchPreferences
  saveFailed: boolean

  onThemeChange: (
    theme: ResearchTheme,
  ) => void

  onEditorChange: (
    patch: Partial<EditorPreferences>,
  ) => void

  onResetEditor: () => void

  onShortcutChange: (
    action: ConfigurableAction,
    binding: string | null,
  ) => void

  onResetShortcuts: () => void

  onFilesChange: (
    patch: Partial<FilesPreferences>,
  ) => void

  onImportPreferences: (
    preferences: ResearchPreferences,
  ) => void

  onResetAll: () => void

  onDismiss: () => void
}

export function ResearchSettingsDialog({
  preferences,
  saveFailed,
  onThemeChange,
  onEditorChange,
  onResetEditor,
  onShortcutChange,
  onResetShortcuts,
  onFilesChange,
  onImportPreferences,
  onResetAll,
  onDismiss,
}: Props) {
  const dialogRef =
    useRef<HTMLDialogElement>(null)

  const searchRef =
    useRef<HTMLInputElement>(null)

  const titleId = useId()
  const radioName = useId()

  const [query, setQuery] =
    useState('')

  const [category, setCategory] =
    useState<Category>('appearance')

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

  const search = query.trim()

  const searching =
    search.length > 0

  const visibleThemes =
    RESEARCH_THEMES.filter((theme) =>
      matchesSettingsSearch(
        search,
        'appearance color theme',
        theme.label,
        theme.description,
      ),
    )

  const showAppearance = searching
    ? visibleThemes.length > 0
    : category === 'appearance'

  const showEditor = searching
    ? hasEditorSettingsMatches(search)
    : category === 'editor'

  const showShortcuts = searching
    ? hasShortcutSettingsMatches(search, preferences.shortcuts)
    : category === 'shortcuts'

  const showFiles = searching
    ? hasFilesSettingsMatches(search)
    : category === 'files'

  const showAdvanced = searching
    ? hasAdvancedSettingsMatches(search)
    : category === 'advanced'

  function selectCategory(
    next: Category,
  ) {
    setCategory(next)
    setQuery('')
  }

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

        {/* Header */}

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

        {/* Global settings search */}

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

        <div className="rs-settings-body">

          {/* Categories */}

          <aside
            className="rs-settings-navigation"
            aria-label="Settings categories"
          >
            <div className="rs-settings-nav-title">
              User
            </div>

            <button
              type="button"
              className={[
                'rs-settings-category-button',

                !searching &&
                category === 'appearance'
                  ? 'rs-settings-category-active'
                  : '',
              ].join(' ')}
              aria-pressed={
                !searching &&
                category === 'appearance'
              }
              onClick={() =>
                selectCategory('appearance')
              }
            >
              Appearance
            </button>

            <button
              type="button"
              className={[
                'rs-settings-category-button',

                !searching &&
                category === 'editor'
                  ? 'rs-settings-category-active'
                  : '',
              ].join(' ')}
              aria-pressed={
                !searching &&
                category === 'editor'
              }
              onClick={() =>
                selectCategory('editor')
              }
            >
              Text Editor
            </button>
          
            {([
              ['shortcuts', 'Keyboard Shortcuts'],
              ['files', 'Files & Autosave'],
              ['advanced', 'Advanced'],
            ] as const).map(([id, label]) => (
              <button
                key={id}
                type="button"
                className={[
                  'rs-settings-category-button',
                  !searching && category === id
                    ? 'rs-settings-category-active'
                    : '',
                ].join(' ')}
                aria-pressed={!searching && category === id}
                onClick={() => selectCategory(id)}
              >
                {label}
              </button>
            ))}
          </aside>

          {/* Settings content */}

          <section className="rs-settings-content">

            {showAppearance && (
              <section className="rs-appearance-preferences">

                <h2>Appearance</h2>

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

                        <div className="rs-theme-option-label">

                          <input
                            type="radio"
                            name={radioName}
                            value={theme.id}
                            checked={
                              preferences.theme === theme.id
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

              </section>
            )}

            {showEditor && (
              <EditorPreferencesPanel
                preferences={
                  preferences.editor
                }
                query={search}
                onChange={onEditorChange}
                onReset={onResetEditor}
              />
            )}

            {showShortcuts && (
              <KeyboardShortcutsPanel
                shortcuts={preferences.shortcuts}
                query={search}
                onChange={onShortcutChange}
                onReset={onResetShortcuts}
              />
            )}

            {showFiles && (
              <FilesPreferencesPanel
                preferences={preferences.files}
                query={search}
                onChange={onFilesChange}
              />
            )}

            {showAdvanced && (
              <AdvancedPreferencesPanel
                preferences={preferences}
                query={search}
                onImport={onImportPreferences}
                onReset={onResetAll}
              />
            )}

            {!showAppearance &&
              !showEditor &&
              !showShortcuts &&
              !showFiles &&
              !showAdvanced && (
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
