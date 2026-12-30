import { resolveWorkbenchShortcut } from './commands'
import type { WorkbenchAction } from './commands'

export const SHORTCUT_DEFINITIONS = [
  { action: 'commands', label: 'Open command palette', defaultLabel: 'Ctrl+Shift+P / Alt+Shift+P' },
  { action: 'quick-open', label: 'Quick open file', defaultLabel: 'Alt+P' },
  { action: 'save', label: 'Save workspace', defaultLabel: 'Ctrl+S' },
  { action: 'search', label: 'Find in workspace', defaultLabel: 'Ctrl+Shift+F / Alt+Shift+F' },
  { action: 'show-libraries', label: 'Open Library Manager', defaultLabel: 'Unassigned' },
  { action: 'sidebar', label: 'Toggle sidebar', defaultLabel: 'Alt+B' },
  { action: 'output', label: 'Toggle output', defaultLabel: 'Alt+J' },
  { action: 'focus', label: 'Toggle focus mode', defaultLabel: 'Alt+Shift+Z' },
  { action: 'close-tab', label: 'Close active tab', defaultLabel: 'Alt+Shift+W' },
  { action: 'next-tab', label: 'Next editor tab', defaultLabel: 'Alt+Right' },
  { action: 'previous-tab', label: 'Previous editor tab', defaultLabel: 'Alt+Left' },
  { action: 'go-to-line', label: 'Go to line', defaultLabel: 'Ctrl+G / Alt+G' },
  { action: 'reveal-file', label: 'Reveal file in Explorer', defaultLabel: 'Alt+Shift+E' },
  { action: 'reopen-tab', label: 'Reopen closed tab', defaultLabel: 'Alt+Shift+R' },
  { action: 'toggle-pin', label: 'Toggle pinned tab', defaultLabel: 'Unassigned' },
  { action: 'close-right', label: 'Close tabs to the right', defaultLabel: 'Unassigned' },
  { action: 'split-right', label: 'Split editor right', defaultLabel: 'Unassigned' },
  { action: 'split-down', label: 'Split editor down', defaultLabel: 'Unassigned' },
  { action: 'focus-other-group', label: 'Focus other editor group', defaultLabel: 'Unassigned' },
  { action: 'move-other-group', label: 'Move tab to other group', defaultLabel: 'Unassigned' },
  { action: 'close-group', label: 'Close editor group', defaultLabel: 'Unassigned' },
  { action: 'run-file', label: 'Run Python file', defaultLabel: 'Unassigned' },
  { action: 'run-project', label: 'Run configuration', defaultLabel: 'Unassigned' },
  { action: 'edit-run-configurations', label: 'Edit Run Configurations', defaultLabel: 'Unassigned' },
  { action: 'stop-execution', label: 'Stop execution', defaultLabel: 'Unassigned' },
] as const satisfies readonly {
  action: WorkbenchAction
  label: string
  defaultLabel: string
}[]

export type ConfigurableAction =
  typeof SHORTCUT_DEFINITIONS[number]['action']

export type ShortcutOverrides =
  Partial<Record<ConfigurableAction, string>>

type KeyEvent = Pick<
  KeyboardEvent,
  'key' | 'altKey' | 'shiftKey' | 'ctrlKey' | 'metaKey'
>

export function isConfigurableAction(
  value: unknown,
): value is ConfigurableAction {
  return SHORTCUT_DEFINITIONS.some(
    (definition) => definition.action === value,
  )
}

export function captureCustomShortcut(
  event: KeyEvent,
): string | null {
  if (
    !event.altKey ||
    !event.shiftKey ||
    event.ctrlKey ||
    event.metaKey ||
    !/^[a-z]$/i.test(event.key)
  ) {
    return null
  }

  return `Alt+Shift+${event.key.toUpperCase()}`
}

export function normalizeShortcutBinding(
  value: unknown,
): string | null {
  if (typeof value !== 'string') {
    return null
  }

  const match = /^alt\+shift\+([a-z])$/i.exec(
    value.trim().replace(/\s+/g, ''),
  )

  return match
    ? `Alt+Shift+${match[1].toUpperCase()}`
    : null
}

function defaultActionForBinding(
  binding: string,
): WorkbenchAction | null {
  const key = binding.slice(-1)

  // Reuse the existing resolver rather than
  // maintaining a second default shortcut engine.
  const event = {
    key,
    code: `Key${key}`,
    altKey: true,
    shiftKey: true,
    ctrlKey: false,
    metaKey: false,
    repeat: false,
    isComposing: false,
    getModifierState: () => false,
  } as unknown as KeyboardEvent

  return resolveWorkbenchShortcut(event)
}

export function validateShortcutBinding(
  action: ConfigurableAction,
  value: unknown,
  overrides: ShortcutOverrides,
): string | null {
  const binding = normalizeShortcutBinding(value)

  if (!binding) {
    return 'Use Alt+Shift followed by a letter.'
  }

  for (const definition of SHORTCUT_DEFINITIONS) {
    if (
      definition.action !== action &&
      overrides[definition.action] === binding
    ) {
      return `Already assigned to ${definition.label}.`
    }
  }

  const defaultAction =
    defaultActionForBinding(binding)

  if (defaultAction && defaultAction !== action) {
    const definition = SHORTCUT_DEFINITIONS.find(
      (item) => item.action === defaultAction,
    )

    return `Reserved for ${definition?.label ?? defaultAction}.`
  }

  return null
}

export function normalizeShortcutOverrides(
  value: unknown,
): ShortcutOverrides {
  if (
    !value ||
    typeof value !== 'object' ||
    Array.isArray(value)
  ) {
    return {}
  }

  const raw = value as Record<string, unknown>
  const result: ShortcutOverrides = {}

  for (const definition of SHORTCUT_DEFINITIONS) {
    const action = definition.action

    const binding = normalizeShortcutBinding(
      raw[action],
    )

    if (
      binding &&
      !validateShortcutBinding(
        action,
        binding,
        result,
      )
    ) {
      result[action] = binding
    }
  }

  return result
}

export function updateShortcutOverride(
  overrides: ShortcutOverrides,
  action: ConfigurableAction,
  binding: string | null,
): ShortcutOverrides {
  const next = { ...overrides }

  if (binding === null) {
    delete next[action]
    return next
  }

  const normalized = normalizeShortcutBinding(binding)

  const error = validateShortcutBinding(
    action,
    normalized,
    overrides,
  )

  if (error || !normalized) {
    throw new Error(error ?? 'Invalid shortcut.')
  }

  next[action] = normalized

  return next
}

export function getShortcutLabel(
  action: ConfigurableAction,
  overrides: ShortcutOverrides,
): string {
  return overrides[action] ??
    SHORTCUT_DEFINITIONS.find(
      (definition) => definition.action === action,
    )?.defaultLabel ??
    'Unassigned'
}

export function resolveConfiguredShortcut(
  event: KeyboardEvent,
  overrides: ShortcutOverrides,
): WorkbenchAction | null {
  if (
    event.isComposing ||
    event.getModifierState?.('AltGraph')
  ) {
    return null
  }

  const binding = captureCustomShortcut(event)

  if (binding) {
    for (const definition of SHORTCUT_DEFINITIONS) {
      if (
        overrides[definition.action] === binding
      ) {
        return definition.action
      }
    }
  }

  const defaultAction =
    resolveWorkbenchShortcut(event)

  // A customized action no longer responds
  // to its original default bindings.
  if (
    defaultAction &&
    isConfigurableAction(defaultAction) &&
    overrides[defaultAction]
  ) {
    return null
  }

  return defaultAction
}