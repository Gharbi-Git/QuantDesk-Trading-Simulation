import { describe, it, expect } from 'vitest'
import { decodeServerWorkspaceNodes, encodeServerWorkspaceNodes } from '../api/researchWorkspaceAdapter'
import { prepareNativeWorkspaceFile, nativeFileBytes, insertNativeFileAtPath } from '../types/nativeWorkspaceFiles'
import { isRunnablePythonFile } from '../types/runConfigurations'
import { areMergeNodesEqual } from '../types/workspaceMerge'
import type { WorkspaceFile } from '../types/workspace'

describe('native workspace files', () => {
  const bytes = Uint8Array.of(0, 255, 80, 65, 82, 49)
  const file: WorkspaceFile = { id:'file', parentId:'data', kind:'file', ...prepareNativeWorkspaceFile('prices.parquet', bytes) }
  const folder = {id:'data',parentId:null,kind:'folder' as const,name:'data'}
  it('retains the real filename and native bytes across workspace transport', () => {
    expect(file.name).toBe('prices.parquet')
    const wire = encodeServerWorkspaceNodes([folder,file])
    expect(wire[1].kind).toBe('binary')
    const restored = decodeServerWorkspaceNodes(wire)[1] as WorkspaceFile
    expect(restored.binary).toBe(true)
    expect(nativeFileBytes(restored)).toEqual(bytes)
  })
  it('preserves text byte content and CRLF', () => {
    const original = new TextEncoder().encode('a,b\r\n1,2\r\n')
    expect(prepareNativeWorkspaceFile('x.csv',original)).toEqual({name:'x.csv',content:'a,b\r\n1,2\r\n'})
  })
  it('handles empty binary and refuses noncanonical base64', () => {
    expect(nativeFileBytes({binary:true,content:''})).toEqual(new Uint8Array())
    expect(()=>nativeFileBytes({binary:true,content:'AB=='})).toThrow()
  })
  it('does not execute binary content renamed to Python', () => {
    expect(isRunnablePythonFile({...file,name:'run.py'})).toBe(false)
  })
  it('does not compare binary transport bytes as equivalent source text', () => {
    const text={...file,binary:undefined}
    expect(areMergeNodesEqual(file,text)).toBe(false)
  })
})

describe('historical export path import', () => {
  it('preserves parent directories and does not overwrite', () => {
    const id = (() => {let n=0; return () => 'new-' + (++n)})()
    const original = [{id:'data',parentId:null,kind:'folder' as const,name:'data'}]
    const result = insertNativeFileAtPath(original, 'data/prices.csv', {content:'x\n1'}, id)
    expect(result.nodes[1]).toMatchObject({name:'prices.csv',parentId:'data',kind:'file'})
    expect(original).toHaveLength(1)
    expect(()=>insertNativeFileAtPath(result.nodes,'data/prices.csv',{content:'different'},id)).toThrow()
    expect(()=>insertNativeFileAtPath(original,'../prices.csv',{content:'x'},id)).toThrow()
  })
  it('creates missing folders atomically in a new tree', () => {
    let n=0
    const result=insertNativeFileAtPath([], 'models/data/prices.parquet', {content:'AP8=',binary:true},()=>String(++n))
    expect(result.nodes).toEqual([
      {id:'1',parentId:null,kind:'folder',name:'models'},
      {id:'2',parentId:'1',kind:'folder',name:'data'},
      {id:'3',parentId:'2',kind:'file',name:'prices.parquet',content:'AP8=',binary:true},
    ])
  })
})
