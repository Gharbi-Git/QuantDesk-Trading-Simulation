import { useEffect, useMemo, useState } from 'react'
import { FileText, Package, RefreshCw } from 'lucide-react'
import { inspectDependencyManifest } from '../../types/libraryManager'
import { classifyDeclaration } from '../../types/researchLibraryCatalog'
import type { LibraryCatalog } from '../../types/researchLibraryCatalog'
import { getResearchLibraryCatalog } from '../../api/researchLibraryApi'
import { downloadResearchBlob } from '../../types/researchDownload'
import type { WorkspaceNode } from '../../types/workspace'
import './library-manager.css'

type Props = { nodes: WorkspaceNode[]; onOpenFile: (id: string) => void; onCreateRequirements?: () => void }

export function LibraryManager({ nodes, onOpenFile, onCreateRequirements }: Props) {
  const manifest = useMemo(() => inspectDependencyManifest(nodes), [nodes])
  const [catalog, setCatalog] = useState<LibraryCatalog | null>(null)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [refresh, setRefresh] = useState(0)
  const [query, setQuery] = useState('')
  const [onlyDeclared, setOnlyDeclared] = useState(false)
  const [selection, setSelection] = useState('python-default')

  useEffect(() => {
    const controller = new AbortController()
    let disposed = false
    setCatalog(null)
    setError('')
    const timer = window.setTimeout(() => controller.abort(), 15000)
    getResearchLibraryCatalog(controller.signal).then(value => {
      if (!controller.signal.aborted) setCatalog(value)
    }).catch(() => {
      if (!controller.signal.aborted) setError('Could not read the approved environment catalog.')
    }).finally(() => {
      window.clearTimeout(timer)
      if (controller.signal.aborted && !disposed) setError('Environment catalog request timed out.')
    })
    return () => { disposed = true; window.clearTimeout(timer); controller.abort() }
  }, [refresh])

  const profile = catalog?.profiles.find(p => p.profileId === selection) ?? catalog?.profiles[0]
  const declared = new Set(manifest.kind === 'file' ? manifest.declarations.map(d => /^([a-zA-Z0-9][a-zA-Z0-9._-]*)/.exec(d.text)?.[1].toLowerCase().replace(/[-_.]+/g, '-')).filter(Boolean) : [])
  const packages = profile?.packages.filter(p => (p.name + ' ' + p.version).includes(query.trim().toLowerCase()) && (!onlyDeclared || declared.has(p.name))) ?? []
  async function copy(text: string) {
    try { await navigator.clipboard.writeText(text); setNotice('Copied. Paste into requirements.txt and save.') }
    catch { setNotice('Clipboard unavailable. Select the pin manually or download the lock pins.') }
  }
  return (
    <div className="rs-library-manager" aria-label="Library Manager">
      <div className="rs-panel-heading">Library Manager</div>
      <section className="rs-library-section">
        <div className="rs-library-section-heading">
          <h3>Approved environment</h3>
          <button type="button" className="rs-library-open-file" title="Refresh catalog" aria-label="Refresh library catalog" onClick={() => setRefresh(v => v + 1)}><RefreshCw size={14} /></button>
        </div>
        {error ? <p role="alert">{error}</p> : !catalog ? <p role="status">Loading approved environments…</p> : !profile ? <p>No approved environments configured.</p> : <>
          <label className="rs-library-select-label">Inspect profile
            <select className="rs-library-search" value={profile.profileId} onChange={event => { setSelection(event.target.value); setNotice('') }}>
              {catalog.profiles.map(p => <option key={p.profileId} value={p.profileId}>{p.profileId}</option>)}
            </select>
          </label>
          <div className="rs-library-runtime"><Package size={20} /><div><strong>Python {profile.pythonVersion}</strong><p>{profile.environmentId} · {profile.version}</p></div></div>
          <p className="rs-library-status" data-verified={profile.inventoryStatus === 'VERIFIED_LOCK'}>{profile.inventoryStatus === 'VERIFIED_LOCK' ? 'Verified lock' : 'Dependency inventory unavailable'}</p>
          <p>{profile.dispatchConfigured ? 'Configured for native dispatch' : 'Not configured for native dispatch'}</p>
          <details><summary>Immutable environment digest</summary><code>{profile.digest}</code></details>
          <p>Inventory inspection does not change the execution profile or confirm worker readiness.</p>
        </>}
      </section>

      <section className="rs-library-section">
        <h3>Approved packages {profile?.inventoryStatus === 'VERIFIED_LOCK' ? '(' + profile.packages.length + ')' : ''}</h3>
        {profile?.inventoryStatus === 'VERIFIED_LOCK' ? <>
          <input className="rs-library-search" type="search" aria-label="Search approved packages" placeholder="Find packages" value={query} onChange={event => setQuery(event.target.value)} />
          <label className="rs-library-filter"><input type="checkbox" checked={onlyDeclared} onChange={e=>setOnlyDeclared(e.target.checked)}/> Declared in project only</label>
          <div className="rs-library-package-list">
            {packages.map(p => <div className="rs-library-package" key={p.name}>
              <div><strong>{p.name}</strong><code>{p.version}</code>{declared.has(p.name)&&<small>Declared</small>}</div>
              <button type="button" className="rs-library-open-file" onClick={() => void copy(p.name + '==' + p.version)}>Copy pin</button>
            </div>)}
            {!packages.length && <p>No matching approved packages.</p>}
          </div>
          <button type="button" className="rs-library-open-file" onClick={() => downloadResearchBlob(new Blob([profile.packages.map(p => p.name + '==' + p.version).join('\n') + '\n'], { type: 'text/plain' }), 'approved-requirements.txt')}>Download lock pins</button>
          <p role="status">{notice}</p>
        </> : <p>Verified package information is not available for this profile.</p>}
      </section>

      <section className="rs-library-section">
        <h3>Project requirements</h3>
        {manifest.kind === 'missing' ? <>{onCreateRequirements ? <button className="rs-library-open-file" type="button" onClick={onCreateRequirements}>Create requirements.txt</button> : <p>Create a root requirements.txt in Explorer.</p>}</> : manifest.kind === 'not-file' ? <p>requirements.txt must be a file.</p> : <>
          <button type="button" className="rs-library-open-file" onClick={() => onOpenFile(manifest.fileId)}><FileText size={15} /> requirements.txt</button>
          {!manifest.declarations.length && <p>No dependency declarations.</p>}
          <ul className="rs-library-declarations">{manifest.declarations.slice(0, 200).map(({ line, text }) => <li key={line}>
            <span className="rs-library-line">{line}</span><div><code>{text}</code><p>{classifyDeclaration(text, profile)}</p></div>
          </li>)}</ul>
          {manifest.declarations.length > 200 && <p>First 200 lines shown. Open the file for all declarations.</p>}
        </>}
        <p>Declarations alone do not install packages. Only administrator-approved immutable environments execute; no pip or network access during a run.</p>
      </section>
    </div>
  )
}
