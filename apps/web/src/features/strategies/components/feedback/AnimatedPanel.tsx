import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'

import './research-motion.css'

type Props = {
  open: boolean
  axis: 'horizontal' | 'vertical'
  size: number
  children: ReactNode
}

export function AnimatedPanel({
  open,
  axis,
  size,
  children,
}: Props) {
  const [resizing, setResizing] = useState(false)

  useEffect(() => {
    function isSeparator(target: EventTarget | null) {
      return (
        target instanceof Element &&
        Boolean(target.closest('[role="separator"]'))
      )
    }

    function pointerDown(event: PointerEvent) {
      if (isSeparator(event.target)) {
        setResizing(true)
      }
    }

    function stopResizing() {
      setResizing(false)
    }

    function keyDown(event: KeyboardEvent) {
      if (
        isSeparator(event.target) &&
        [
          'ArrowLeft',
          'ArrowRight',
          'ArrowUp',
          'ArrowDown',
          'Home',
          'End',
        ].includes(event.key)
      ) {
        setResizing(true)
      }
    }

    window.addEventListener('pointerdown', pointerDown, true)
    window.addEventListener('pointerup', stopResizing, true)
    window.addEventListener('pointercancel', stopResizing, true)
    window.addEventListener('keydown', keyDown, true)
    window.addEventListener('keyup', stopResizing, true)
    window.addEventListener('blur', stopResizing)

    return () => {
      window.removeEventListener('pointerdown', pointerDown, true)
      window.removeEventListener('pointerup', stopResizing, true)
      window.removeEventListener('pointercancel', stopResizing, true)
      window.removeEventListener('keydown', keyDown, true)
      window.removeEventListener('keyup', stopResizing, true)
      window.removeEventListener('blur', stopResizing)
    }
  }, [])

  const horizontal = axis === 'horizontal'

  return (
    <div
      className={[
        'qd-animated-panel',
        horizontal
          ? 'qd-animated-horizontal'
          : 'qd-animated-vertical',
        open
          ? 'qd-panel-open'
          : 'qd-panel-closed',
      ].join(' ')}
      data-resizing={resizing ? 'true' : 'false'}
      aria-hidden={!open}
      inert={!open}
      style={
        horizontal
          ? { width: open ? size : 0 }
          : { height: open ? size : 0 }
      }
    >
      <div
        className="qd-animated-panel-content"
        style={
          horizontal
            ? {
                width: size,
                flexBasis: size,
              }
            : {
                height: size,
                flexBasis: size,
              }
        }
      >
        {children}
      </div>
    </div>
  )
}