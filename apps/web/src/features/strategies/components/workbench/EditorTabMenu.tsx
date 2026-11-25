
import {
  useEffect,
  useRef,
  useState,
} from 'react'

import {
  FilePlus,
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
  hasTabs: boolean
  onCreate: (name: string) => void
  onClose: () => void
  onCloseOthers: () => void
  onCloseAll: () => void
  onSave: () => void
  onDismiss: () => void
}

export function EditorTabMenu({
  position,
  hasTabs,
  onCreate,
  onClose,
  onCloseOthers,
  onCloseAll,
  onSave,
  onDismiss,
}: Props) {
  const menuRef = useRef<HTMLDivElement>(null)
  const firstButtonRef = useRef<HTMLButtonElement>(null)

  const [creating, setCreating] = useState(false)
  const [name, setName] = useState('')
  const [error, setError] = useState('')

  useEffect(() => {
    firstButtonRef.current?.focus()
  }, [])

  useEffect(() => {
    function outsideClick(event: PointerEvent) {
      if (
        event.target instanceof Node &&
        !menuRef.current?.contains(event.target)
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
            window.innerHeight - 250,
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

            try {
              onCreate(name)
              onDismiss()
            } catch (exception) {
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
              autoFocus
              required
              maxLength={120}
              value={name}
              placeholder="strategy.py"
              spellCheck={false}
              autoComplete="off"
              autoCorrect="off"
              autoCapitalize="none"
              onChange={(event) => {
                setName(event.target.value)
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
            ref={firstButtonRef}
            onClick={() => setCreating(true)}
          >
            <FilePlus size={15} />
            <span>New File...</span>
          </button>

          {hasTabs && (
            <div className="rs-context-divider" />
          )}

          {position.fileId && (
            <>
              <button onClick={() => run(onClose)}>
                <X size={15} />
                <span>Close</span>
              </button>

              <button
                onClick={() => run(onCloseOthers)}
              >
                <span className="rs-context-icon-space" />
                <span>Close Others</span>
              </button>
            </>
          )}

          {hasTabs && (
            <>
              <button
                onClick={() => run(onCloseAll)}
              >
                <span className="rs-context-icon-space" />
                <span>Close All</span>
              </button>

              <div className="rs-context-divider" />
            </>
          )}

          <button onClick={() => run(onSave)}>
            <Save size={15} />
            <span>Save Workspace</span>
          </button>
        </>
      )}
    </div>
  )
}
