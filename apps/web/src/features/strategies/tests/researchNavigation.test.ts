import { describe, expect, it } from 'vitest'

import {
  hasResearchLeaveGuard,
  registerResearchLeaveGuard,
  requestResearchLeave,
} from '../types/researchNavigation'

describe('Research Studio navigation protection', () => {
  it('allows navigation when no guard is registered', async () => {
    expect(hasResearchLeaveGuard()).toBe(false)

    expect(
      await requestResearchLeave(),
    ).toBe(true)
  })

  it('allows navigation when the guard approves', async () => {
    const cleanup = registerResearchLeaveGuard(
      async () => true,
    )

    try {
      expect(hasResearchLeaveGuard()).toBe(true)

      expect(
        await requestResearchLeave(),
      ).toBe(true)
    } finally {
      cleanup()
    }
  })

  it('prevents navigation when the user cancels', async () => {
    const cleanup = registerResearchLeaveGuard(
      async () => false,
    )

    try {
      expect(
        await requestResearchLeave(),
      ).toBe(false)
    } finally {
      cleanup()
    }
  })

  it('prevents navigation when the guard fails', async () => {
    const cleanup = registerResearchLeaveGuard(
      async () => {
        throw new Error('Unable to save')
      },
    )

    try {
      expect(
        await requestResearchLeave(),
      ).toBe(false)
    } finally {
      cleanup()
    }
  })

  it('does not remove a newer guard during stale cleanup', async () => {
    const cleanupOld = registerResearchLeaveGuard(
      async () => false,
    )

    const cleanupNew = registerResearchLeaveGuard(
      async () => true,
    )

    try {
      cleanupOld()

      expect(hasResearchLeaveGuard()).toBe(true)

      expect(
        await requestResearchLeave(),
      ).toBe(true)
    } finally {
      cleanupNew()
    }
  })

  it('prevents simultaneous navigation requests', async () => {
    let resolveDecision:
      (allowed: boolean) => void = () => {}

    const decision = new Promise<boolean>(
      (resolve) => {
        resolveDecision = resolve
      },
    )

    const cleanup = registerResearchLeaveGuard(
      () => decision,
    )

    const first = requestResearchLeave()

    try {
      expect(
        await requestResearchLeave(),
      ).toBe(false)

      resolveDecision(true)

      expect(await first).toBe(true)
    } finally {
      resolveDecision(false)
      await first
      cleanup()
    }
  })

  it('allows normal navigation after guard removal', async () => {
    const cleanup = registerResearchLeaveGuard(
      async () => false,
    )

    cleanup()

    expect(hasResearchLeaveGuard()).toBe(false)

    expect(
      await requestResearchLeave(),
    ).toBe(true)
  })
})