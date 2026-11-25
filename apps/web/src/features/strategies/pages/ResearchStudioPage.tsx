
import {
  lazy,
  Suspense,
  useState,
} from 'react'

import { ArrowLeft } from 'lucide-react'

import {
  ProjectManager,
} from '../components/projects/ProjectManager'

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

export default function ResearchStudioPage({
  ownerId,
  onExit,
}: ResearchStudioProps) {
  const [activeProject, setActiveProject] =
    useState<ResearchProject | null>(null)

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

  if (!activeProject) {
    return (
      <ProjectManager
        key={ownerId}
        ownerId={ownerId}
        onOpen={setActiveProject}
        onExit={onExit}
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
        onExit={() => setActiveProject(null)}
      />
    </Suspense>
  )
}
