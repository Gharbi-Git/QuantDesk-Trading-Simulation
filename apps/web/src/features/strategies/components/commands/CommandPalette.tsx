
import {
  useEffect,
  useId,
  useRef,
  useState,
} from 'react'

import {
  Command,
  FileCode2,
  Search,
  X,
} from 'lucide-react'

import {
  rankPaletteItems,
} from '../../types/commands'

import type {
  PaletteItem,
  PaletteMode,
} from '../../types/commands'

import './command-palette.css'

type Props = {
  mode: PaletteMode
  items: PaletteItem[]
  onPick: (id: string) => void
  onDismiss: () => void
}

export function CommandPalette({
  mode,
  items,
  onPick,
  onDismiss,
}: Props) {
  const [query, setQuery] = useState('')
  const [selectedIndex, setSelectedIndex] = useState(0)

  const dialogRef = useRef<HTMLDialogElement>(null)
  const inputRef = useRef<HTMLInputElement>(null)

  const listId = useId()

  const normalizedQuery =
    mode === 'commands'
      ? query.replace(/^\s*>\s*/, '')
      : query

  const results = rankPaletteItems(
    items,
    normalizedQuery,
  )

  const activeIndex = Math.min(
    selectedIndex,
    Math.max(0, results.length - 1),
  )

  const activeItem = results[activeIndex]

  const title =
    mode === 'commands'
      ? 'Command palette'
      : 'Quick open file'

  useEffect(() => {
    const dialog = dialogRef.current

    if (!dialog) return

    if (!dialog.open) {
      dialog.showModal()
    }

    inputRef.current?.focus()

    return () => {
      if (dialog.open) {
        dialog.close()
      }
    }
  }, [])

  useEffect(() => {
    if (!activeItem) return

    document
      .getElementById(
        `${listId}-${activeIndex}`,
      )
      ?.scrollIntoView({
        block: 'nearest',
      })
  }, [listId, activeIndex, activeItem])

  function moveSelection(
    direction: 1 | -1,
  ) {
    if (results.length === 0) return

    setSelectedIndex(
      (activeIndex +
        direction +
        results.length) %
        results.length,
    )
  }

  return (
    <dialog
      ref={dialogRef}
      className="rs-command-dialog"
      aria-label={title}
      onCancel={(event) => {
        event.preventDefault()
        onDismiss()
      }}
      onClick={(event) => {
        if (
          event.target === event.currentTarget
        ) {
          onDismiss()
        }
      }}
    >
      <div className="rs-command-content">

        <div className="rs-command-heading">
          <span>{title}</span>

          <button
            type="button"
            className="rs-command-close"
            aria-label="Close command palette"
            title="Close (Esc)"
            onClick={onDismiss}
          >
            <X size={16} />
          </button>
        </div>

        <div className="rs-command-input">

          {mode === 'commands'
            ? <Command size={17} />
            : <Search size={17} />}

          <input
            ref={inputRef}
            value={query}
            role="combobox"
            aria-label={title}
            aria-autocomplete="list"
            aria-expanded={true}
            aria-controls={listId}
            aria-activedescendant={
              activeItem
                ? `${listId}-${activeIndex}`
                : undefined
            }
            autoComplete="off"
            spellCheck={false}
            placeholder={
              mode === 'commands'
                ? 'Search commands...'
                : 'Search files by name or path...'
            }
            onChange={(event) => {
              setQuery(event.target.value)
              setSelectedIndex(0)
            }}
            onKeyDown={(event) => {
              if (event.nativeEvent.isComposing) {
                return
              }

              switch (event.key) {
                case 'ArrowDown':
                  event.preventDefault()
                  moveSelection(1)
                  break

                case 'ArrowUp':
                  event.preventDefault()
                  moveSelection(-1)
                  break

                case 'Enter':
                  event.preventDefault()

                  if (activeItem) {
                    onPick(activeItem.id)
                  }

                  break

                case 'Escape':
                  event.preventDefault()
                  onDismiss()
                  break
              }
            }}
          />

          <kbd>Esc</kbd>

        </div>

        <div
          className="rs-command-results"
          id={listId}
          role="listbox"
          aria-label={
            mode === 'commands'
              ? 'Available commands'
              : 'Matching project files'
          }
        >
          {results.map((item, index) => (
            <button
              key={item.id}
              id={`${listId}-${index}`}
              type="button"
              role="option"
              tabIndex={-1}
              aria-selected={
                activeIndex === index
              }
              className={`rs-command-item ${
                activeIndex === index
                  ? 'rs-command-item-active'
                  : ''
              }`}
              onClick={() => onPick(item.id)}
            >
              <span className="rs-command-item-icon">
                {mode === 'commands'
                  ? <Command size={15} />
                  : <FileCode2 size={17} />}
              </span>

              <span className="rs-command-item-text">
                <span className="rs-command-item-label">
                  {item.label}
                </span>

                {item.detail && (
                  <span className="rs-command-item-detail">
                    {item.detail}
                  </span>
                )}
              </span>

              {item.shortcut && (
                <kbd>{item.shortcut}</kbd>
              )}
            </button>
          ))}

          {results.length === 0 && (
            <div
              className="rs-command-empty"
              role="status"
            >
              {mode === 'commands'
                ? 'No matching commands.'
                : 'No matching files.'}
            </div>
          )}

        </div>

        <div className="rs-command-footer">
          <span>↑ ↓ Navigate</span>
          <span>Enter Select</span>
          <span>Esc Close</span>

          <span className="rs-command-count">
            {results.length}{' '}
            {results.length === 1
              ? 'result'
              : 'results'}
          </span>
        </div>

      </div>
    </dialog>
  )
}
