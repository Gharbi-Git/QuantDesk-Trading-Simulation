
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
  rememberActiveProject,
  restoreActiveProject,
} from '../types/session'

import type {
  ResearchProject,
} from '../types/projects'

import './research-studio.css'

const ResearchWorkbenchPage = lazy(
  () => import('./ResearchWorkbenchPage'),
)

type ResearchStudioProps = {
  ownerId: string | null
  onExit: () => void
}

function clearActiveProject(ownerId: string) {
  try {
    rememberActiveProject(
      sessionStorage,
      ownerId,
      null,
    )
  } catch {
    // Session restoration is optional.
  }
}

export default function ResearchStudioPage({
  ownerId,
  onExit,
}: ResearchStudioProps) {
  const [activeProject, setActiveProject] =
    useState<ResearchProject | null>(() => {
      if (!ownerId) return null

      try {
        return restoreActiveProject(
          localStorage,
          sessionStorage,
          ownerId,
        )
      } catch {
        return null
      }
    })

  useEffect(() => {
    if (!ownerId) return

    if (!activeProject) {
      clearActiveProject(ownerId)
      return
    }

    try {
      rememberActiveProject(
        sessionStorage,
        ownerId,
        activeProject.id,
      )
    } catch {
      // Continue without automatic project recovery.
    }

    try {
      recordProjectOpened(
        localStorage,
        ownerId,
        activeProject.id,
      )
    } catch {
      // Continue without recent-project metadata.
    }
  }, [ownerId, activeProject])

  useEffect(() => {
    if (!ownerId) return

    function clearIfOutsideResearch() {
      if (
        ownerId &&
        window.location.hash !== '#research'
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

  function openProject(project: ResearchProject) {
    if (ownerId) {
      try {
        rememberActiveProject(
          sessionStorage,
          ownerId,
          project.id,
        )
      } catch {
        // The project can still be opened.
      }
    }

    setActiveProject(project)
  }

  function returnToProjects() {
    if (ownerId) {
      clearActiveProject(ownerId)
    }

    setActiveProject(null)
  }

  function exitResearchStudio() {
    if (ownerId) {
      clearActiveProject(ownerId)
    }

    onExit()
  }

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

  if (!activeProject) {
    return (
      <ProjectManager
        key={ownerId}
        ownerId={ownerId}
        onOpen={openProject}
        onExit={exitResearchStudio}
      />
    )
  }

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
        key={`${ownerId}:${activeProject.id}`}
        ownerId={ownerId}
        project={activeProject}
        onExit={returnToProjects}
      />
    </Suspense>
  )
}
