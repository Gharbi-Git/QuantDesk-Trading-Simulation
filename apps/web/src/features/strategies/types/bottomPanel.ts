export const BOTTOM_PANELS = [
  'output',
  'problems',
  'results',
  'runs',
] as const

export type BottomPanel = typeof BOTTOM_PANELS[number]

export function normalizeBottomPanel(
  value: unknown,
): BottomPanel {
  return BOTTOM_PANELS.find(
    (panel) => panel === value,
  ) ?? 'output'
}

export function nextBottomPanel(
  current: BottomPanel,
  key: string,
): BottomPanel | null {
  const index = BOTTOM_PANELS.indexOf(current)
  const count = BOTTOM_PANELS.length

  switch (key) {
    case 'ArrowRight':
      return BOTTOM_PANELS[(index + 1) % count]

    case 'ArrowLeft':
      return BOTTOM_PANELS[(index - 1 + count) % count]

    case 'Home':
      return BOTTOM_PANELS[0]

    case 'End':
      return BOTTOM_PANELS[count - 1]

    default:
      return null
  }
}
