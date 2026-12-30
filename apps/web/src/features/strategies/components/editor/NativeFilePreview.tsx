import { useEffect, useMemo, useState } from 'react'
import { File, Download } from 'lucide-react'
import type { WorkspaceFile } from '../../types/workspace'
import { nativeFileBytes } from '../../types/nativeWorkspaceFiles'
import { decodeResearchPng } from '../../types/researchPlots'
import { downloadResearchBlob } from '../../types/researchDownload'

export function NativeFilePreview({file}: {file: WorkspaceFile}) {
  const bytes = useMemo(() => nativeFileBytes(file), [file])
  const [url, setUrl] = useState<string | null>(null)
  useEffect(() => {
    setUrl(null)
    if (!/\.png$/i.test(file.name)) return
    let objectUrl: string | null = null
    try {
      // Existing bounded PNG validator rejects unsafe/oversized images.
      const image = decodeResearchPng(file.content)
      objectUrl = URL.createObjectURL(new Blob([image], {type:'image/png'}))
      setUrl(objectUrl)
    } catch { /* show download instead of decoding arbitrary binary */ }
    return () => { if (objectUrl) URL.revokeObjectURL(objectUrl) }
  }, [file.name, file.content])
  return <section style={{padding:24, overflow:'auto', height:'100%'}}>
    <div style={{display:'flex',alignItems:'center',gap:10}}>
      <File size={24}/><strong>{file.name}</strong>
      <span style={{opacity:.7}}>{bytes.byteLength.toLocaleString()} bytes</span>
      <button type="button" className="rs-tool-button" onClick={() => downloadResearchBlob(new Blob([bytes], {type:'application/octet-stream'}), file.name)}>
        <Download size={16}/> Download
      </button>
    </div>
    {url ? <img src={url} alt={file.name} style={{maxWidth:'100%',marginTop:24,objectFit:'contain'}}/> :
      <p style={{opacity:.7,marginTop:24}}>Native binary file. Download the original bytes or open it from Python in this project.</p>}
  </section>
}
