
import { useEffect, useRef } from 'react'
import type { PointerEvent, KeyboardEvent } from 'react'

type ResizeHandleProps = {
  axis: 'horizontal' | 'vertical'
  label: string
  value: number
  min: number
  max: number
  onResize: (value: number) => void
}

export function ResizeHandle({
  axis,
  label,
  value,
  min,
  max,
  onResize,
}: ResizeHandleProps) {
  const drag = useRef<{
    position: number
    size: number
  } | null>(null)

  const horizontal = axis === 'horizontal'
  const frame = useRef<number | null>(null)
  const pending = useRef<number | null>(null)
  const resizeRef = useRef(onResize)
  useEffect(() => { resizeRef.current = onResize }, [onResize])
  useEffect(() => () => {
    if (frame.current !== null) cancelAnimationFrame(frame.current)
  }, [])

  function resize(next: number) {
    onResize(Math.max(min, Math.min(max, next)))
  }

  function handlePointerDown(
    event: PointerEvent<HTMLDivElement>,
  ) {
    if (event.button !== 0) return

    event.preventDefault()

    drag.current = {
      position: horizontal ? event.clientX : event.clientY,
      size: value,
    }

    event.currentTarget.focus()
    event.currentTarget.setPointerCapture(event.pointerId)
    event.currentTarget.classList.add('rs-resizing')
  }

  function handlePointerMove(
    event: PointerEvent<HTMLDivElement>,
  ) {
    if (!drag.current) return

    const position = horizontal
      ? event.clientX
      : event.clientY

    const delta = position - drag.current.position

    pending.current = Math.max(min, Math.min(max, drag.current.size + (horizontal ? delta : -delta)))
    if (frame.current === null) frame.current = requestAnimationFrame(() => {
      frame.current = null
      if (pending.current !== null) resizeRef.current(pending.current)
      pending.current = null
    })
  }

  function stopDragging() {
    drag.current = null
    if (frame.current !== null) cancelAnimationFrame(frame.current)
    frame.current = null
    if (pending.current !== null) resizeRef.current(pending.current)
    pending.current = null
  }

  function handleKeyDown(
    event: KeyboardEvent<HTMLDivElement>,
  ) {
    const step = event.shiftKey ? 40 : 10

    if (event.key === 'Home') {
      event.preventDefault()
      resize(min)
      return
    }

    if (event.key === 'End') {
      event.preventDefault()
      resize(max)
      return
    }

    const increase = horizontal ? 'ArrowRight' : 'ArrowUp'
    const decrease = horizontal ? 'ArrowLeft' : 'ArrowDown'

    if (event.key === increase) {
      event.preventDefault()
      resize(value + step)
    } else if (event.key === decrease) {
      event.preventDefault()
      resize(value - step)
    }
  }

  return (
    <div
      className={`rs-resize-handle ${
        horizontal ? 'rs-resize-x' : 'rs-resize-y'
      }`}
      role="separator"
      tabIndex={0}
      aria-label={label}
      aria-orientation={horizontal ? 'vertical' : 'horizontal'}
      aria-valuemin={min}
      aria-valuemax={max}
      aria-valuenow={value}
      onPointerDown={handlePointerDown}
      onPointerMove={handlePointerMove}
      onPointerUp={(event) => {
        stopDragging()
        event.currentTarget.classList.remove('rs-resizing')
      }}
      onPointerCancel={(event) => {
        stopDragging()
        event.currentTarget.classList.remove('rs-resizing')
      }}
      onLostPointerCapture={(event) => {
        stopDragging()
        event.currentTarget.classList.remove('rs-resizing')
      }}
      onKeyDown={handleKeyDown}
    />
  )
}
