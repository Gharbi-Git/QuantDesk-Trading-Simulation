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
  createServerResearchTarget,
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

import type {
  ResearchProjectResponse,
} from '../api/researchContracts'

import './research-studio.css'

// ============================================================
// 1. Lazy-loaded workbench entry points
// ============================================================

const ResearchWorkbenchPage = lazy(
  () => import('./ResearchWorkbenchPage'),
)

const ServerResearchWorkbenchPage = lazy(
  () =>
    import('./ResearchWorkbenchPage').then(
      (module) => ({
        default: module.ServerResearchWorkbenchPage,
      }),
    ),
)

type ResearchStudioProps = {
  ownerId: string | null
  onExit: () => void
}

type AuthenticatedResearchStudioProps = {
  ownerId: string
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
  ownerId: string,
): ResearchProjectTarget | null {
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
// 3. Authenticated Research Studio
// ============================================================

function AuthenticatedResearchStudio({
  ownerId,
  onExit,
}: AuthenticatedResearchStudioProps) {
  const [selectedTarget, setSelectedTarget] =
    useState<ResearchProjectTarget | null>(
      () => initializeTarget(ownerId),
    )

  const activeTarget = resolveResearchTarget(
    ownerId,
    selectedTarget,
  )

  // ==========================================================
  // 4. Local session compatibility
  // ==========================================================

  useEffect(() => {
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
  }, [ownerId, activeTarget])

  // ==========================================================
  // 5. Clear active session when leaving Research Studio
  // ==========================================================

  useEffect(() => {
    function clearIfOutsideResearch(): void {
      if (window.location.hash !== '#research') {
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
  // 6. Select a storage-aware project
  // ==========================================================

  function selectTarget(
    target: ResearchProjectTarget,
  ): void {
    const resolved = resolveResearchTarget(
      ownerId,
      target,
    )

    if (!resolved) {
      return
    }

    try {
      rememberResearchTarget(
        sessionStorage,
        ownerId,
        resolved,
      )
    } catch {
      // The project can still be opened.
    }

    setSelectedTarget(resolved)
  }

  // ==========================================================
  // 7. Local project navigation
  // ==========================================================

  function openLocalProject(
    project: ResearchProject,
  ): void {
    selectTarget(
      createLocalResearchTarget(
        ownerId,
        project,
      ),
    )
  }

  // ==========================================================
  // 8. Server project navigation
  // ==========================================================

  function openServerProject(
    project: ResearchProjectResponse,
  ): void {
    selectTarget(
      createServerResearchTarget(
        ownerId,
        project,
      ),
    )
  }

  // ==========================================================
  // 9. Return to the dashboard
  // ==========================================================

  function returnToProjects(): void {
    clearActiveProject(ownerId)
    setSelectedTarget(null)
  }

  function exitResearchStudio(): void {
    clearActiveProject(ownerId)
    onExit()
  }

  // ==========================================================
  // 10. Project management
  // ==========================================================

  if (!activeTarget) {
    return (
      <ProjectManager
        key={ownerId}
        ownerId={ownerId}
        onOpen={openLocalProject}
        onOpenServer={openServerProject}
        onExit={exitResearchStudio}
      />
    )
  }

  // ==========================================================
  // 11. Storage-specific workbench routing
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
      {activeTarget.storage === 'server' ? (
        <ServerResearchWorkbenchPage
          key={researchTargetKey(activeTarget)}
          ownerId={ownerId}
          projectId={activeTarget.project.id}
          onExit={returnToProjects}
        />
      ) : (
        <ResearchWorkbenchPage
          key={researchTargetKey(activeTarget)}
          ownerId={ownerId}
          project={activeTarget.project}
          onExit={returnToProjects}
        />
      )}
    </Suspense>
  )
}

// ============================================================
// 12. Account availability and isolation
// ============================================================

export default function ResearchStudioPage({
  ownerId,
  onExit,
}: ResearchStudioProps) {
  if (!ownerId) {
    return (
      <div className="research-studio">
        <header className="rs-titlebar">
          <button
            className="rs-back-button"
            onClick={onExit}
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

  return (
    <AuthenticatedResearchStudio
      key={ownerId}
      ownerId={ownerId}
      onExit={onExit}
    />
  )
}