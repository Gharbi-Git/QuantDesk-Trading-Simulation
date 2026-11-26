export type ResearchLeaveGuard =
  () => Promise<boolean>

let currentGuard: ResearchLeaveGuard | null = null

let navigationPending = false

export function registerResearchLeaveGuard(
  guard: ResearchLeaveGuard,
): () => void {
  currentGuard = guard

  return () => {
    if (currentGuard === guard) {
      currentGuard = null
    }
  }
}

export function hasResearchLeaveGuard(): boolean {
  return currentGuard !== null
}

export async function requestResearchLeave():
  Promise<boolean> {
  // Prevent two competing navigation prompts.
  if (navigationPending) {
    return false
  }

  if (!currentGuard) {
    return true
  }

  navigationPending = true

  try {
    return await currentGuard()
  } catch {
    // If navigation protection fails,
    // stay inside the current workspace.
    return false
  } finally {
    navigationPending = false
  }
}