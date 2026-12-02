import {
  lazy,
  Suspense,
  useEffect,
  useState,
} from 'react'

import { ArrowLeft } from 'lucide-react'

import {
  ProjectManager,
} from '../components/projects/ProjectManager'

import {
  recordProjectOpened,
} from '../types/session'

import {
  createLocalResearchTarget,
  rememberResearchTarget,
  researchTargetKey,
  resolveResearchTarget,
  restoreLocalResearchTarget,
} from '../types/researchProjectTarget'

import type {
  ResearchProjectTarget,
} from '../types/researchProjectTarget'

import type {
  ResearchProject,
} from '../types/projects'

import './research-studio.css'

// ============================================================
// 1. Lazy-loaded research workbench
// ============================================================

const ResearchWorkbenchPage = lazy(
  () => import('./ResearchWorkbenchPage'),
)

type ResearchStudioProps = {
  ownerId: string | null
  onExit: () => void
}

// ============================================================
// 2. Session helpers
// ============================================================

function clearActiveProject(
  ownerId: string,
): void {
  try {
    rememberResearchTarget(
      sessionStorage,
      ownerId,
      null,
    )
  } catch {
    // Session restoration is optional.
  }
}

function initializeTarget(
  ownerId: string | null,
): ResearchProjectTarget | null {
  if (!ownerId) {
    return null
  }

  try {
    return restoreLocalResearchTarget(
      localStorage,
      sessionStorage,
      ownerId,
    )
  } catch {
    return null
  }
}

// ============================================================
// 3. Research Studio navigation
// ============================================================

export default function ResearchStudioPage({
  ownerId,
  onExit,
}: ResearchStudioProps) {
  const [selectedTarget, setSelectedTarget] =
    useState<ResearchProjectTarget | null>(
      () => initializeTarget(ownerId),
    )

  /**
   * Never mount a target belonging to a different
   * authenticated account.
   */
  const activeTarget = resolveResearchTarget(
    ownerId,
    selectedTarget,
  )

  // ==========================================================
  // 4. Remember active project and local activity
  // ==========================================================

  useEffect(() => {
    if (!ownerId) {
      return
    }

    // A stale target must not change another account's
    // active-project session.
    if (
      selectedTarget
      && selectedTarget.ownerId !== ownerId
    ) {
      setSelectedTarget(null)
      return
    }

    try {
      rememberResearchTarget(
        sessionStorage,
        ownerId,
        activeTarget,
      )
    } catch {
      // Continue without automatic project recovery.
    }

    if (
      !activeTarget
      || activeTarget.storage !== 'local'
    ) {
      return
    }

    try {
      recordProjectOpened(
        localStorage,
        ownerId,
        activeTarget.project.id,
      )
    } catch {
      // Continue without recent-project metadata.
    }
  }, [
    ownerId,
    selectedTarget,
    activeTarget,
  ])

  // ==========================================================
  // 5. Clear active session when leaving Research Studio
  // ==========================================================

  useEffect(() => {
    if (!ownerId) {
      return
    }

    function clearIfOutsideResearch() {
      if (
        ownerId
        && window.location.hash !== '#research'
      ) {
        clearActiveProject(ownerId)
      }
    }

    window.addEventListener(
      'hashchange',
      clearIfOutsideResearch,
    )

    return () => {
      window.removeEventListener(
        'hashchange',
        clearIfOutsideResearch,
      )

      clearIfOutsideResearch()
    }
  }, [ownerId])

  // ==========================================================
  // 6. Local project navigation
  // ==========================================================

  function openProject(
    project: ResearchProject,
  ): void {
    if (!ownerId) {
      return
    }

    const target = createLocalResearchTarget(
      ownerId,
      project,
    )

    try {
      rememberResearchTarget(
        sessionStorage,
        ownerId,
        target,
      )
    } catch {
      // The project can still be opened.
    }

    setSelectedTarget(target)
  }

  // ==========================================================
  // 7. Return to project management
  // ==========================================================

  function returnToProjects(): void {
    if (ownerId) {
      clearActiveProject(ownerId)
    }

    setSelectedTarget(null)
  }

  function exitResearchStudio(): void {
    if (ownerId) {
      clearActiveProject(ownerId)
    }

    onExit()
  }

  // ==========================================================
  // 8. Account availability
  // ==========================================================

  if (!ownerId) {
    return (
      <div className="research-studio">
        <header className="rs-titlebar">
          <button
            className="rs-back-button"
            onClick={exitResearchStudio}
          >
            <ArrowLeft size={16} />
            QuantDesk
          </button>
        </header>

        <div className="rs-empty-editor">
          <p>
            Your research account is not available.
          </p>
        </div>
      </div>
    )
  }

  // ==========================================================
  // 9. Project management dashboard
  // ==========================================================

  if (!activeTarget) {
    return (
      <ProjectManager
        key={ownerId}
        ownerId={ownerId}
        onOpen={openProject}
        onExit={exitResearchStudio}
      />
    )
  }

  // ==========================================================
  // 10. Server-backed project boundary
  // ==========================================================

  /**
   * Server-backed targets must never be forwarded to
   * the existing local-storage workbench.
   *
   * Phase 5.5 will introduce the actual server workspace
   * loading and persistence implementation.
   *
   * Server project selection remains disabled in the
   * dashboard during this checkpoint.
   */
  if (activeTarget.storage === 'server') {
    return (
      <div className="research-studio">
        <header className="rs-titlebar">
          <button
            className="rs-back-button"
            onClick={returnToProjects}
          >
            <ArrowLeft size={16} />
            Projects
          </button>

          <span className="rs-title-divider" />

          <span className="rs-title">
            {activeTarget.project.name}
          </span>
        </header>

        <div className="rs-empty-editor">
          <p role="status">
            Server workspace integration
            is not yet available.
          </p>

          <button
            type="button"
            className="rp-secondary"
            onClick={returnToProjects}
          >
            Return to projects
          </button>
        </div>
      </div>
    )
  }

  // ==========================================================
  // 11. Existing local research workbench
  // ==========================================================

  return (
    <Suspense
      fallback={
        <div className="research-studio">
          <div
            className="rs-empty-editor"
            role="status"
          >
            Opening research workspace...
          </div>
        </div>
      }
    >
      <ResearchWorkbenchPage
        key={researchTargetKey(activeTarget)}
        ownerId={ownerId}
        project={activeTarget.project}
        onExit={returnToProjects}
      />
    </Suspense>
  )
}