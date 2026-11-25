
import {
  useEffect,
  useRef,
  useState,
} from 'react'

import {
  FilePlus,
  FolderOpen,
  Pin,
  PinOff,
  RotateCcw,
  Save,
  X,
} from 'lucide-react'

import './workbench-interactions.css'

export type TabMenuPosition = {
  x: number
  y: number
  fileId: string | null
}

type Props = {
  position: TabMenuPosition
  isPinned: boolean
  canReopen: boolean
  canCloseOthers: boolean
  canCloseRight: boolean
  canCloseAll: boolean
  onCreate: (name: string) => void
  onTogglePin: () => void
  onReveal: () => void
  onReopen: () => void
  onClose: () => void
  onCloseOthers: () => void
  onCloseRight: () => void
  onCloseAll: () => void
  onSave: () => void
  onDismiss: () => void
}

export function EditorTabMenu({
  position,
  isPinned,
  canReopen,
  canCloseOthers,
  canCloseRight,
  canCloseAll,
  onCreate,
  onTogglePin,
  onReveal,
  onReopen,
  onClose,
  onCloseOthers,
  onCloseRight,
  onCloseAll,
  onSave,
  onDismiss,
}: Props) {
  const menuRef =
    useRef<HTMLDivElement>(null)

  const firstButtonRef =
    useRef<HTMLButtonElement>(null)

  const submittingRef = useRef(false)

  const [creating, setCreating] =
    useState(false)

  const [name, setName] =
    useState('')

  const [error, setError] =
    useState('')

  useEffect(() => {
    firstButtonRef.current?.focus()
  }, [])

  useEffect(() => {
    function outsideClick(
      event: PointerEvent,
    ) {
      if (
        event.target instanceof Node &&
        !menuRef.current?.contains(
          event.target,
        )
      ) {
        onDismiss()
      }
    }

    window.addEventListener(
      'pointerdown',
      outsideClick,
      true,
    )

    return () => {
      window.removeEventListener(
        'pointerdown',
        outsideClick,
        true,
      )
    }
  }, [onDismiss])

  function run(action: () => void) {
    action()
    onDismiss()
  }

  return (
    <div
      ref={menuRef}
      className="rs-editor-context-menu"
      role="group"
      aria-label="Editor tab actions"
      style={{
        left: Math.max(
          8,
          Math.min(
            position.x,
            window.innerWidth - 288,
          ),
        ),

        top: Math.max(
          8,
          Math.min(
            position.y,
            window.innerHeight - 400,
          ),
        ),
      }}
      onContextMenu={(event) =>
        event.preventDefault()
      }
      onKeyDown={(event) => {
        if (event.key === 'Escape') {
          event.preventDefault()
          onDismiss()
        }
      }}
    >
      {creating ? (
        <form
          className="rs-tab-create-form"
          onSubmit={(event) => {
            event.preventDefault()

            if (submittingRef.current) {
              return
            }

            submittingRef.current = true

            try {
              onCreate(name)
              onDismiss()
            } catch (exception) {
              submittingRef.current = false

              setError(
                exception instanceof Error
                  ? exception.message
                  : 'Unable to create file.',
              )
            }
          }}
        >
          <label>
            New file

            <input
              type="text"
              autoFocus
              required
              maxLength={120}
              value={name}
              placeholder="strategy.py"
              spellCheck={false}
              autoComplete="off"
              autoCorrect="off"
              autoCapitalize="none"
              data-gramm="false"
              data-gramm_editor="false"
              data-enable-grammarly="false"
              onChange={(event) => {
                setName(
                  event.currentTarget.value,
                )
                setError('')
              }}
            />
          </label>

          {error && (
            <div
              className="rs-tab-create-error"
              role="alert"
            >
              {error}
            </div>
          )}

          <div className="rs-tab-create-actions">
            <button
              type="button"
              onClick={onDismiss}
            >
              Cancel
            </button>

            <button type="submit">
              Create
            </button>
          </div>
        </form>
      ) : (
        <>
          <button
            type="button"
            ref={firstButtonRef}
            onClick={() => setCreating(true)}
          >
            <FilePlus size={15} />
            <span>New File...</span>
          </button>

          {position.fileId && (
            <>
              <button
                type="button"
                onClick={() => run(onReveal)}
              >
                <FolderOpen size={15} />
                <span>Reveal in Explorer</span>
              </button>

              <button
                type="button"
                onClick={() => run(onTogglePin)}
              >
                {isPinned
                  ? <PinOff size={15} />
                  : <Pin size={15} />}

                <span>
                  {isPinned
                    ? 'Unpin Tab'
                    : 'Pin Tab'}
                </span>
              </button>
            </>
          )}

          <div className="rs-context-divider" />

          <button
            type="button"
            disabled={!canReopen}
            onClick={() => run(onReopen)}
          >
            <RotateCcw size={15} />

            <span>Reopen Closed Tab</span>
          </button>

          {position.fileId && (
            <>
              <button
                type="button"
                onClick={() => run(onClose)}
              >
                <X size={15} />
                <span>Close</span>
              </button>

              <button
                type="button"
                disabled={!canCloseOthers}
                onClick={() =>
                  run(onCloseOthers)
                }
              >
                <span className="rs-context-icon-space" />
                <span>Close Others</span>
              </button>

              <button
                type="button"
                disabled={!canCloseRight}
                onClick={() =>
                  run(onCloseRight)
                }
              >
                <span className="rs-context-icon-space" />
                <span>Close Tabs to the Right</span>
              </button>
            </>
          )}

          <button
            type="button"
            disabled={!canCloseAll}
            onClick={() => run(onCloseAll)}
          >
            <span className="rs-context-icon-space" />

            <span>Close All Unpinned Tabs</span>
          </button>

          <div className="rs-context-divider" />

          <button
            type="button"
            onClick={() => run(onSave)}
          >
            <Save size={15} />
            <span>Save Workspace</span>
          </button>
        </>
      )}
    </div>
  )
}
