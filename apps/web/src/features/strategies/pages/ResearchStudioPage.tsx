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
  createServerResearchReference,
  rememberResearchSelection,
  researchSelectionKey,
  resolveResearchSelection,
  restoreResearchSelection,
} from '../types/researchProjectTarget'

import type {
  ResearchStudioSelection,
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
    rememberResearchSelection(
      sessionStorage,
      ownerId,
      null,
    )
  } catch {
    // Session restoration is optional.
  }
}

function initializeSelection(
  ownerId: string,
): ResearchStudioSelection | null {
  try {
    return restoreResearchSelection(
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
  const [selectedProject, setSelectedProject] =
    useState<ResearchStudioSelection | null>(
      () => initializeSelection(ownerId),
    )

  const activeProject = resolveResearchSelection(
    ownerId,
    selectedProject,
  )

  // ==========================================================
  // 4. Persist the active project reference
  // ==========================================================

  useEffect(() => {
    try {
      rememberResearchSelection(
        sessionStorage,
        ownerId,
        activeProject,
      )
    } catch {
      // Continue without automatic project recovery.
    }

    // Only local projects participate in the
    // existing local recent-project metadata.
    if (
      !activeProject
      || activeProject.storage !== 'local'
    ) {
      return
    }

    try {
      recordProjectOpened(
        localStorage,
        ownerId,
        activeProject.project.id,
      )
    } catch {
      // Recent-project metadata is optional.
    }
  }, [ownerId, activeProject])

  // ==========================================================
  // 5. Research Studio navigation lifecycle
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

      // Do not clear the active project merely
      // because this component is being unmounted.
      //
      // Browser refresh and React StrictMode
      // must preserve the active project reference.
      clearIfOutsideResearch()
    }
  }, [ownerId])

  // ==========================================================
  // 6. Select a project
  // ==========================================================

  function selectProject(
    selection: ResearchStudioSelection,
  ): void {
    const resolved = resolveResearchSelection(
      ownerId,
      selection,
    )

    if (!resolved) {
      return
    }

    try {
      rememberResearchSelection(
        sessionStorage,
        ownerId,
        resolved,
      )
    } catch {
      // The project can still be opened.
    }

    setSelectedProject(resolved)
  }

  // ==========================================================
  // 7. Open a local project
  // ==========================================================

  function openLocalProject(
    project: ResearchProject,
  ): void {
    selectProject(
      createLocalResearchTarget(
        ownerId,
        project,
      ),
    )
  }

  // ==========================================================
  // 8. Open a server project
  // ==========================================================

  function openServerProject(
    project: ResearchProjectResponse,
  ): void {
    selectProject(
      createServerResearchReference(
        ownerId,
        project.id,
      ),
    )
  }

  // ==========================================================
  // 9. Explicit navigation exits
  // ==========================================================

  function returnToProjects(): void {
    clearActiveProject(ownerId)
    setSelectedProject(null)
  }

  function exitResearchStudio(): void {
    clearActiveProject(ownerId)
    onExit()
  }

  // ==========================================================
  // 10. Project management
  // ==========================================================

  if (!activeProject) {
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
      {activeProject.storage === 'server' ? (
        <ServerResearchWorkbenchPage
          key={researchSelectionKey(activeProject)}
          ownerId={ownerId}
          projectId={activeProject.projectId}
          onExit={returnToProjects}
        />
      ) : (
        <ResearchWorkbenchPage
          key={researchSelectionKey(activeProject)}
          ownerId={ownerId}
          project={activeProject.project}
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