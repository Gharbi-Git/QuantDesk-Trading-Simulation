import { describe, expect, it } from 'vitest'
import { bytesToBase64, decodeFileBase64, isParquetContainer, parseGeneratedFiles, prepareProjectInput,
  readGeneratedFiles, validGeneratedPath, MAX_GENERATED_FILE_BYTES } from '../types/researchGeneratedFiles'
import { FILE_PREFIX, readableConsoleText } from '../types/researchConsolePresentation'
import type { ExecutionEventPage, ExecutionResult } from '../api/researchExecutionEvidence'

const bytes = (s: string) => new TextEncoder().encode(s)
const line = (path: string, data = bytes('day,price\n1,100\n')) =>
  FILE_PREFIX + JSON.stringify({path,base64:bytesToBase64(data)}) + '\n'
// This is a *container signature* fixture, deliberately not a real Parquet file.
const parquet = Uint8Array.from([80,65,82,49,0,1,0,0,0,80,65,82,49])
describe('bounded run file exports',()=>{
  it('keeps bytes and nested paths',()=>{
    const result=parseGeneratedFiles(line('reports/nav.csv'))
    expect(result.rejected).toBe(0)
    expect(result.files[0]).toEqual({path:'reports/nav.csv',kind:'csv',bytes:bytes('day,price\n1,100\n')})
  })
  it.each(['../bad.csv','/root.csv','C:/bad.csv','a\\b.csv','a/../b.csv','CON.csv','a//b.csv','a/b/c/d.csv','abc.','a/.hidden.csv'])('rejects %s',path=>{
    expect(validGeneratedPath(path)).toBe(false)
    expect(parseGeneratedFiles(line(path)).files).toHaveLength(0)
  })
  it('rejects case-insensitive duplicates and file-folder collisions',()=>{
    const result=parseGeneratedFiles(line('result.csv')+line('RESULT.csv')+line('result.csv/nested.csv'))
    expect(result.rejected).toBe(2)
    expect(result.files).toHaveLength(1)
  })
  it('validates format, canonical base64 and bounds',()=>{
    expect(parseGeneratedFiles(line('a.csv',Uint8Array.of(0xff))).rejected).toBe(1)
    expect(parseGeneratedFiles(line('a.exe')).rejected).toBe(1)
    expect(parseGeneratedFiles(line('a.png')).rejected).toBe(1)
    expect(()=>decodeFileBase64('YR==')).toThrow()
    expect(()=>decodeFileBase64(bytesToBase64(new Uint8Array(MAX_GENERATED_FILE_BYTES+1)))).toThrow()
  })
  it('enforces total export size and file count',()=>{
    const large=new Uint8Array(MAX_GENERATED_FILE_BYTES).fill(65)
    expect(parseGeneratedFiles(line('a.csv',large)+line('b.csv',large)+line('c.csv',large)).files).toHaveLength(2)
    expect(parseGeneratedFiles(Array.from({length:10},(_,i)=>line('a'+i+'.csv')).join('')).files).toHaveLength(8)
  })
  it('preserves binary Parquet bytes and rejects malformed footer lengths',()=>{
    expect(isParquetContainer(parquet)).toBe(true)
    expect(parseGeneratedFiles(line('data.pqt',parquet)).files[0].bytes).toEqual(parquet)
    const broken=parquet.slice();broken[5]=255
    expect(isParquetContainer(broken)).toBe(false)
    expect(parseGeneratedFiles(line('data.parquet',broken)).rejected).toBe(1)
  })
  it('imports exact text and explicitly encoded binary inputs',()=>{
    expect(prepareProjectInput('data.csv',bytes('day,price\r\n1,100\r\n'))).toEqual({name:'data.csv',content:'day,price\r\n1,100\r\n'})
    expect(prepareProjectInput('data.parquet',parquet)).toEqual({name:'data.parquet.qdb64',content:bytesToBase64(parquet)+'\n'})
    expect(()=>prepareProjectInput('data.parquet',bytes('bad'))).toThrow()
    expect(()=>prepareProjectInput('a.exe',bytes('bad'))).toThrow()
    expect(()=>prepareProjectInput('huge.csv',new Uint8Array(1024*1024+1))).toThrow()
  })
  it('only accepts complete, matching successful execution evidence',async()=>{
    const stdout=line('data.csv')
    const id='11111111-1111-4111-8111-111111111111'
    const resultId='22222222-2222-4222-8222-222222222222'
    const completedAt='2026-12-23T12:00:00Z'
    const result={executionId:id,resultId,state:'SUCCEEDED',completedAt,output:{status:'COMPLETE',stdout:{capturedBytes:bytes(stdout).length,discardedBytes:0}}} as ExecutionResult
    const page={executionId:id,earliestAvailableSequence:1,latestSequence:2,nextAfterSequence:2,hasMore:false,events:[
      {executionId:id,eventSequence:1,type:'STDOUT',payload:{text:stdout}},
      {executionId:id,eventSequence:2,type:'EXECUTION_COMPLETED',payload:{resultId,state:'SUCCEEDED',completedAt}},
    ]} as ExecutionEventPage
    const signal=new AbortController().signal
    await expect(readGeneratedFiles(result,async()=>page,signal)).resolves.toMatchObject({rejected:0,files:[{path:'data.csv'}]})
    await expect(readGeneratedFiles({...result,state:'FAILED'} as ExecutionResult,async()=>page,signal)).rejects.toThrow()
    await expect(readGeneratedFiles({...result,resultId:id},async()=>page,signal)).rejects.toThrow()
    await expect(readGeneratedFiles({...result,output:{...result.output,status:'PARTIAL'}} as ExecutionResult,async()=>page,signal)).rejects.toThrow()
  })
  it('redacts file transport from normal console display without changing raw output',()=>{
    const frame=line('data.csv')
    const block={kind:'stdout',text:frame} as Parameters<typeof readableConsoleText>[0]
    expect(readableConsoleText(block,'stdout')).not.toContain(FILE_PREFIX)
    expect(readableConsoleText(block,'all')).toBe(frame)
  })
})
