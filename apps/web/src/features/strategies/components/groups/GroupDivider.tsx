
import type {
  SplitDirection,
} from '../../types/editorGroups'

type Props = {
  direction: SplitDirection
  ratio: number
  onResize: (ratio: number) => void
}

export function GroupDivider({
  direction,
  ratio,
  onResize,
}: Props) {
  const horizontal = direction === 'right'

  function resize(value: number) {
    onResize(
      Math.min(80, Math.max(20, value)),
    )
  }

  return (
    <div
      className={[
        'rs-group-divider',
        horizontal
          ? 'rs-group-divider-horizontal'
          : 'rs-group-divider-vertical',
      ].join(' ')}
      role="separator"
      tabIndex={0}
      aria-label="Resize editor groups"
      aria-orientation={
        horizontal ? 'vertical' : 'horizontal'
      }
      aria-valuemin={20}
      aria-valuemax={80}
      aria-valuenow={Math.round(ratio)}

      onPointerDown={(event) => {
        if (event.button !== 0) return

        event.preventDefault()

        event.currentTarget.setPointerCapture(
          event.pointerId,
        )
      }}

      onPointerMove={(event) => {
        if (
          !event.currentTarget.hasPointerCapture(
            event.pointerId,
          )
        ) {
          return
        }

        const bounds =
          event.currentTarget.parentElement
            ?.getBoundingClientRect()

        if (!bounds) return

        const size =
          horizontal ? bounds.width : bounds.height

        if (size <= 0) return

        const offset = horizontal
          ? event.clientX - bounds.left
          : event.clientY - bounds.top

        resize(offset / size * 100)
      }}

      onPointerUp={(event) => {
        if (
          event.currentTarget.hasPointerCapture(
            event.pointerId,
          )
        ) {
          event.currentTarget.releasePointerCapture(
            event.pointerId,
          )
        }
      }}

      onDoubleClick={() => resize(50)}

      onKeyDown={(event) => {
        const increase = horizontal
          ? event.key === 'ArrowRight'
          : event.key === 'ArrowDown'

        const decrease = horizontal
          ? event.key === 'ArrowLeft'
          : event.key === 'ArrowUp'

        if (increase || decrease) {
          event.preventDefault()
          resize(ratio + (increase ? 5 : -5))
        }

        if (event.key === 'Home') {
          event.preventDefault()
          resize(20)
        }

        if (event.key === 'End') {
          event.preventDefault()
          resize(80)
        }
      }}
    />
  )
}
