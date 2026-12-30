
import type { ReactNode } from 'react'

import {
  AUTO_INDENT_MODES,
  CURSOR_BLINKING,
  CURSOR_STYLES,
  FONT_FAMILIES,
  TAB_SIZES,
  WHITESPACE_MODES,
} from '../../types/preferences'

import type {
  EditorPreferences,
} from '../../types/preferences'

type Props = {
  preferences: EditorPreferences
  query: string
  onChange: (
    patch: Partial<EditorPreferences>,
  ) => void
  onReset: () => void
}

type Setting = {
  key: keyof EditorPreferences
  title: string
  description: string
  keywords?: string
}

type SettingGroup = {
  title: string
  settings: Setting[]
}

const GROUPS: SettingGroup[] = [
  {
    title: 'Typography',
    settings: [
      {
        key: 'fontFamily',
        title: 'Font family',
        description: 'Controls the font used to display source code.',
        keywords: 'typeface Cascadia Consolas JetBrains Fira Courier',
      },
      {
        key: 'fontSize',
        title: 'Font size',
        description: 'Controls the editor font size in pixels.',
        keywords: 'zoom text size',
      },
      {
        key: 'lineHeight',
        title: 'Line height',
        description: 'Controls the vertical spacing between lines.',
      },
      {
        key: 'fontLigatures',
        title: 'Font ligatures',
        description: 'Combines supported character sequences into typographic symbols.',
      },
    ],
  },
  {
    title: 'Editor layout',
    settings: [
      {
        key: 'minimap',
        title: 'Minimap',
        description: 'Displays a miniature overview of the source file.',
      },
      {
        key: 'lineNumbers',
        title: 'Line numbers',
        description: 'Displays line numbers beside the source code.',
      },
      {
        key: 'wordWrap',
        title: 'Word wrap',
        description: 'Wraps long lines within the visible editor width.',
      },
    ],
  },
  {
    title: 'Indentation',
    settings: [
      {
        key: 'tabSize',
        title: 'Tab size',
        description: 'Controls the width of an indentation level.',
        keywords: 'spaces tabs',
      },
      {
        key: 'insertSpaces',
        title: 'Insert spaces',
        description: 'Inserts spaces instead of tab characters. Recommended for Python.',
        keywords: 'tabs spaces Python PEP8',
      },
      {
        key: 'autoIndent',
        title: 'Automatic indentation',
        description: 'Controls automatic indentation while editing.',
      },
    ],
  },
  {
    title: 'Cursor',
    settings: [
      {
        key: 'cursorStyle',
        title: 'Cursor style',
        description: 'Controls the shape of the text cursor.',
        keywords: 'caret line block underline',
      },
      {
        key: 'cursorBlinking',
        title: 'Cursor blinking',
        description: 'Controls the cursor animation.',
        keywords: 'caret blink smooth phase expand solid',
      },
    ],
  },
  {
    title: 'Code readability',
    settings: [
      {
        key: 'renderWhitespace',
        title: 'Render whitespace',
        description: 'Controls the visibility of spaces and tab characters.',
      },
      {
        key: 'indentationGuides',
        title: 'Indentation guides',
        description: 'Displays vertical guides for indentation levels.',
      },
      {
        key: 'bracketPairColorization',
        title: 'Bracket pair colorization',
        description: 'Uses different colors for nested bracket pairs.',
        keywords: 'brackets parentheses colors',
      },
    ],
  },
]

export function matchesSettingsSearch(
  query: string,
  ...parts: string[]
): boolean {
  const searchable =
    parts.join(' ').toLowerCase()

  return query
    .trim()
    .toLowerCase()
    .split(/\s+/)
    .filter(Boolean)
    .every((word) =>
      searchable.includes(word),
    )
}

function matchingGroups(query: string) {
  return GROUPS
    .map((group) => ({
      ...group,

      settings: group.settings.filter(
        (setting) =>
          matchesSettingsSearch(
            query,
            'text editor',
            group.title,
            setting.title,
            setting.description,
            setting.keywords ?? '',
          ),
      ),
    }))
    .filter(
      (group) =>
        group.settings.length > 0,
    )
}

export function hasEditorSettingsMatches(
  query: string,
): boolean {
  return matchingGroups(query).length > 0
}

function formatOption(
  value: string | number,
): string {
  const text = String(value)

  return text.charAt(0).toUpperCase() +
    text.slice(1)
}

function SelectControl<
  T extends string | number,
>({
  label,
  value,
  options,
  onChange,
}: {
  label: string
  value: T
  options: readonly T[]
  onChange: (value: T) => void
}) {
  return (
    <select
      className="rs-editor-setting-select"
      aria-label={label}
      value={String(value)}
      onChange={(event) => {
        const selected =
          event.currentTarget.value

        const next = options.find(
          (option) =>
            String(option) === selected,
        )

        if (next !== undefined) {
          onChange(next)
        }
      }}
    >
      {options.map((option) => (
        <option
          key={option}
          value={String(option)}
        >
          {formatOption(option)}
        </option>
      ))}
    </select>
  )
}

function ToggleControl({
  label,
  checked,
  onChange,
}: {
  label: string
  checked: boolean
  onChange: (checked: boolean) => void
}) {
  return (
    <input
      type="checkbox"
      className="rs-editor-setting-checkbox"
      aria-label={label}
      checked={checked}
      onChange={(event) =>
        onChange(
          event.currentTarget.checked,
        )
      }
    />
  )
}

function RangeControl({
  label,
  value,
  min,
  max,
  onChange,
}: {
  label: string
  value: number
  min: number
  max: number
  onChange: (value: number) => void
}) {
  return (
    <div className="rs-editor-setting-range">
      <input
        type="range"
        aria-label={label}
        min={min}
        max={max}
        step={1}
        value={value}
        onChange={(event) =>
          onChange(
            Number(event.currentTarget.value),
          )
        }
      />

      <output>
        {value} px
      </output>
    </div>
  )
}

export function EditorPreferencesPanel({
  preferences,
  query,
  onChange,
  onReset,
}: Props) {
  const groups = matchingGroups(query)

  function renderControl(
    setting: Setting,
  ): ReactNode {
    const label = setting.title

    switch (setting.key) {
      case 'fontFamily':
        return (
          <SelectControl
            label={label}
            value={preferences.fontFamily}
            options={FONT_FAMILIES}
            onChange={(fontFamily) =>
              onChange({ fontFamily })
            }
          />
        )

      case 'fontSize':
        return (
          <RangeControl
            label={label}
            value={preferences.fontSize}
            min={10}
            max={28}
            onChange={(fontSize) =>
              onChange({ fontSize })
            }
          />
        )

      case 'lineHeight':
        return (
          <RangeControl
            label={label}
            value={preferences.lineHeight}
            min={Math.max(
              16,
              preferences.fontSize + 2,
            )}
            max={48}
            onChange={(lineHeight) =>
              onChange({ lineHeight })
            }
          />
        )

      case 'fontLigatures':
        return (
          <ToggleControl
            label={label}
            checked={preferences.fontLigatures}
            onChange={(fontLigatures) =>
              onChange({ fontLigatures })
            }
          />
        )

      case 'minimap':
        return (
          <ToggleControl
            label={label}
            checked={preferences.minimap}
            onChange={(minimap) =>
              onChange({ minimap })
            }
          />
        )

      case 'lineNumbers':
        return (
          <ToggleControl
            label={label}
            checked={preferences.lineNumbers}
            onChange={(lineNumbers) =>
              onChange({ lineNumbers })
            }
          />
        )

      case 'wordWrap':
        return (
          <ToggleControl
            label={label}
            checked={preferences.wordWrap}
            onChange={(wordWrap) =>
              onChange({ wordWrap })
            }
          />
        )

      case 'tabSize':
        return (
          <SelectControl
            label={label}
            value={preferences.tabSize}
            options={TAB_SIZES}
            onChange={(tabSize) =>
              onChange({ tabSize })
            }
          />
        )

      case 'insertSpaces':
        return (
          <ToggleControl
            label={label}
            checked={preferences.insertSpaces}
            onChange={(insertSpaces) =>
              onChange({ insertSpaces })
            }
          />
        )

      case 'autoIndent':
        return (
          <SelectControl
            label={label}
            value={preferences.autoIndent}
            options={AUTO_INDENT_MODES}
            onChange={(autoIndent) =>
              onChange({ autoIndent })
            }
          />
        )

      case 'cursorStyle':
        return (
          <SelectControl
            label={label}
            value={preferences.cursorStyle}
            options={CURSOR_STYLES}
            onChange={(cursorStyle) =>
              onChange({ cursorStyle })
            }
          />
        )

      case 'cursorBlinking':
        return (
          <SelectControl
            label={label}
            value={preferences.cursorBlinking}
            options={CURSOR_BLINKING}
            onChange={(cursorBlinking) =>
              onChange({ cursorBlinking })
            }
          />
        )

      case 'renderWhitespace':
        return (
          <SelectControl
            label={label}
            value={preferences.renderWhitespace}
            options={WHITESPACE_MODES}
            onChange={(renderWhitespace) =>
              onChange({ renderWhitespace })
            }
          />
        )

      case 'indentationGuides':
        return (
          <ToggleControl
            label={label}
            checked={preferences.indentationGuides}
            onChange={(indentationGuides) =>
              onChange({ indentationGuides })
            }
          />
        )

      case 'bracketPairColorization':
        return (
          <ToggleControl
            label={label}
            checked={
              preferences.bracketPairColorization
            }
            onChange={(bracketPairColorization) =>
              onChange({
                bracketPairColorization,
              })
            }
          />
        )
    }
  }

  if (!groups.length) {
    return null
  }

  return (
    <section className="rs-editor-preferences">

      <div className="rs-editor-preferences-heading">
        <h2>Text Editor</h2>

        <button
          type="button"
          className="rs-settings-reset"
          onClick={onReset}
          title="Restore editor defaults without changing the theme"
        >
          Restore defaults
        </button>
      </div>

      {groups.map((group) => (
        <section
          key={group.title}
          className="rs-editor-setting-group"
        >
          <h3>{group.title}</h3>

          {group.settings.map((setting) => (
            <div
              key={setting.key}
              className="rs-editor-setting-row"
            >
              <div className="rs-editor-setting-info">
                <div className="rs-editor-setting-title">
                  {setting.title}
                </div>

                <p>
                  {setting.description}
                </p>
              </div>

              <div className="rs-editor-setting-control">
                {renderControl(setting)}
              </div>
            </div>
          ))}
        </section>
      ))}

    </section>
  )
}
