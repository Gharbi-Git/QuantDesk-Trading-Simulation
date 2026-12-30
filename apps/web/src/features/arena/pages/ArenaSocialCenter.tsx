import { useEffect, useRef, useState } from 'react'
import { ArenaHttpError, createLobbyApi, lobbyError } from '../api/lobbyApi'
import { privatePresets } from '../api/privateRules'
import { createSocialApi, pendingCount } from '../api/social'
import type { SocialInbox, SocialPlayer, SocialInvitation } from '../api/social'
import type { ArenaPrivatePreset } from '../types/lobby'
import './arena-social.css'

const api=createSocialApi(), lobby=createLobbyApi()
export function ArenaSocialCenter({revision,onOpenArena,onChanged}:{revision:number;onOpenArena:()=>void;onChanged:()=>void}) {
  const [open,setOpen]=useState(false),[inbox,setInbox]=useState<SocialInbox|null>(null),[disabled,setDisabled]=useState(false)
  const [readError,setReadError]=useState(''),[actionError,setActionError]=useState(''),[message,setMessage]=useState('')
  const [receivedAt,setReceivedAt]=useState(0),[clock,setClock]=useState(Date.now())
  const [refresh,setRefresh]=useState(0),[busy,setBusy]=useState(false),[nickname,setNickname]=useState(''),[players,setPlayers]=useState<SocialPlayer[]>([])
  const [searched,setSearched]=useState(false),[presets,setPresets]=useState<ArenaPrivatePreset[]>([]),[version,setVersion]=useState('')
  const request=useRef<AbortController|null>(null)
  // Stable per attempt across uncertain responses. A committed request is discovered
  // by the inbox; no local Arena ticket is written by the notification center.
  const ids=useRef(new Map<string,string>())
  useEffect(()=>()=>request.current?.abort(),[])
  useEffect(()=>{
    const controller=new AbortController();let timer:ReturnType<typeof setTimeout>|undefined
    async function tick(){
      try {
        const data=await api.inbox(AbortSignal.any([controller.signal,AbortSignal.timeout(10000)]))
        if(!controller.signal.aborted){setInbox(data);setReceivedAt(Date.now());setClock(Date.now());setReadError('');setDisabled(false)}
      }catch(e){
        if(controller.signal.aborted)return
        if(e instanceof ArenaHttpError&&e.status===404){setDisabled(true);return}
        setReadError(lobbyError(e))
      }
      if(!controller.signal.aborted)timer=setTimeout(()=>void tick(),5000)
    }
    void tick();return()=>{controller.abort();clearTimeout(timer)}
  },[revision,refresh])
  useEffect(()=>{
    if(!open)return
    const timer=setInterval(()=>setClock(Date.now()),1000)
    return()=>clearInterval(timer)
  },[open])
  useEffect(()=>{
    if(!open)return
    const controller=new AbortController()
    void lobby.rules(AbortSignal.any([controller.signal,AbortSignal.timeout(10000)])).then(r=>{
      if(controller.signal.aborted)return
      setPresets(privatePresets(r));setVersion(v=>privatePresets(r).some(p=>p.rulesVersion===v)?v:r.rulesVersion)
    }).catch(e=>{if(!controller.signal.aborted)setActionError(lobbyError(e))})
    return()=>controller.abort()
  },[open])
  async function run(action:(signal:AbortSignal)=>Promise<void>,mutates=true){
    if(request.current)return
    const controller=new AbortController();request.current=controller;setBusy(true);setActionError('');setMessage('')
    try{await action(AbortSignal.any([controller.signal,AbortSignal.timeout(15000)]))}
    catch(e){if(!controller.signal.aborted)setActionError(lobbyError(e))}
    finally{if(!controller.signal.aborted){setBusy(false);if(mutates){setRefresh(v=>v+1);onChanged()}}if(request.current===controller)request.current=null}
  }
  function stableId(key:string){let id=ids.current.get(key);if(!id){id=crypto.randomUUID();ids.current.set(key,id)}return id}
  function send(player:SocialPlayer,kind:'contact'|'challenge'){
    const key=`${kind}:${player.userId}:${kind==='challenge'?version:''}`
    void run(async signal=>{
      const id=stableId(key)
      try {
        const result=kind==='contact'?await api.requestContact(id,player.userId,signal):await api.requestChallenge(id,player.userId,version,signal)
        ids.current.delete(key);setMessage(`${kind==='contact'?'Contact request':'Challenge'}: ${result.state}.`)
      } catch(e){if(e instanceof ArenaHttpError&&[400,403,404,409].includes(e.status))ids.current.delete(key);throw e}
    })
  }
  function decide(invite:SocialInvitation,action:'accept'|'decline'|'withdraw'){
    void run(async signal=>{
      if(invite.kind==='Rematch'){
        const result=await api.rematchDecision(invite.id,action==='accept',signal)
        setMessage(`Rematch: ${result.state}.`)
        if(result.state==='Created'&&result.nextTicket){setOpen(false);onOpenArena()}
      }else{
        const result=await api.challengeDecision(invite.id,action,signal)
        setMessage(`Challenge: ${result.state}.`)
        if(result.state==='Accepted'&&result.matchId){setOpen(false);onOpenArena()}
      }
    })
  }
  if(disabled)return null
  const count=pendingCount(inbox)
  const contacts=inbox?.contacts??[]
  const invites=inbox?.invitations??[]
  const pending=invites.filter(i=>i.state==='Pending')
  const recent=invites.filter(i=>i.state!=='Pending').slice(0,10)
  const ready=invites.find(i=>i.state==='Accepted'&&i.roomActive)
  const secondsLeft=(i:SocialInvitation)=>Math.max(0,Math.ceil((Date.parse(i.expiresAtUtc)-Date.parse(inbox?.serverNowUtc??'')-Math.max(0,clock-receivedAt))/1000))
  const presetLabel=(v:string)=>{const p=presets.find(x=>x.rulesVersion===v);return p?`$${p.startingCash.toLocaleString('en-US')} · ${p.tradingSeconds/60} min`:v}
  return <div className="qd-social">
    <button type="button" className="button button-secondary qd-social-trigger" aria-label={`Notifications and contacts, ${count} pending incoming requests${ready?", competition available":""}`} aria-expanded={open} onClick={()=>setOpen(v=>!v)}>
      <svg aria-hidden="true" viewBox="0 0 24 24" width="19" height="19" fill="none" stroke="currentColor" strokeWidth="1.7"><path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9M10 21h4"/></svg>
      <span>{ready?'Room ready':'Notifications'}</span>{count>0&&<span className="qd-social-count">{count}</span>}
    </button>
    {open&&<section className="qd-social-panel" aria-label="Notifications and trading contacts">
      <header className="qd-social-heading"><div><small>TRADING CONNECTIONS</small><h3>Invitations & contacts</h3></div><button type="button" className="button button-secondary" onClick={()=>setOpen(false)}>Close</button></header>
      {readError&&<p role="alert" className="qd-social-error">Inbox unavailable: {readError}</p>}
      {actionError&&<p role="alert" className="qd-social-error">{actionError}</p>}
      {message&&<p role="status">{message}</p>}
      {!inbox&&!readError&&<p>Loading invitations…</p>}
      {ready&&<article className="qd-social-item"><strong>Competition room ready · {ready.nickname}</strong><small>Both players consented. Open Arena to confirm readiness or resume the competition.</small><button type="button" className="button button-primary" onClick={()=>{setOpen(false);onOpenArena()}}>Open Arena</button></article>}
      <h4>Competition invitations</h4>
      {!pending.length&&<p className="muted">No pending challenges or rematches.</p>}
      {pending.map(i=><article key={`${i.kind}-${i.id}`} className="qd-social-item"><strong>{i.kind} · {i.nickname}</strong><small>{i.incoming?'Incoming request':'Awaiting opponent'} · {presetLabel(i.rulesVersion)}</small><small>Expires in {secondsLeft(i)}s</small><div className="qd-social-actions">{i.incoming?<><button type="button" className="button button-primary" disabled={busy||!!readError||secondsLeft(i)===0} onClick={()=>decide(i,'accept')}>Accept</button><button type="button" className="button button-secondary" disabled={busy||!!readError} onClick={()=>decide(i,'decline')}>Decline</button></>:<button type="button" className="button button-secondary" disabled={busy||!!readError} onClick={()=>decide(i,'withdraw')}>Withdraw</button>}</div></article>)}
      <h4>Contacts</h4>
      <label className="qd-social-label">Challenge preset<select value={version} disabled={busy} onChange={e=>setVersion(e.target.value)}>{presets.map(p=><option key={p.rulesVersion} value={p.rulesVersion}>{presetLabel(p.rulesVersion)}</option>)}</select></label>
      {!contacts.length&&<p className="muted">Find a trader to add a contact.</p>}
      {contacts.map(c=><article key={c.id} className="qd-social-item"><strong>{c.nickname}</strong><small>{c.state==='Accepted'?c.presence:c.incoming?'Incoming contact request':'Contact request sent'}</small><div className="qd-social-actions">
        {c.state==='Accepted'?<><button type="button" className="button button-primary" disabled={busy||!!readError||!version||c.presence==='Competing or queued'||pending.some(i=>i.kind==='Challenge'&&i.userId===c.userId)} onClick={()=>send(c,'challenge')}>Challenge</button><button type="button" className="button button-secondary" disabled={busy||!!readError} onClick={()=>{if(window.confirm(`Remove ${c.nickname} from contacts?`))void run(async s=>{await api.contactDecision(c.id,'remove',s)})}}>Remove</button></>: (c.incoming?(['accept','decline'] as const):(['withdraw'] as const)).map(action=><button type="button" key={action} className="button button-secondary" disabled={busy||!!readError} onClick={()=>void run(async s=>{await api.contactDecision(c.id,action,s)})}>{action[0].toUpperCase()+action.slice(1)}</button>)}
      </div></article>)}
      <h4>Find a trader</h4>
      <form className="qd-social-search" onSubmit={e=>{e.preventDefault();void run(async s=>{setPlayers(await api.search(nickname,s));setSearched(true)},false)}}><input aria-label="Public nickname" placeholder="Nickname (3+ characters)" value={nickname} disabled={busy} minLength={3} maxLength={32} required pattern={String.raw`[A-Za-z0-9_.\-]{3,32}`} onChange={e=>{setNickname(e.target.value);setPlayers([]);setSearched(false)}}/><button className="button button-secondary" disabled={busy||!!readError}>Search</button></form>
      {searched&&!players.length&&<p>No matching traders found.</p>}
      {players.map(p=><article key={p.userId} className="qd-social-item qd-social-player"><strong>{p.nickname}</strong><button type="button" className="button button-secondary" disabled={busy||!!readError||contacts.some(c=>c.userId===p.userId)} onClick={()=>send(p,'contact')}>{contacts.some(c=>c.userId===p.userId)?'Contact exists':'Add contact'}</button></article>)}
      {recent.length>0&&<><h4>Recent invitations</h4>{recent.map(i=><article key={`${i.kind}-${i.id}`} className="qd-social-item"><strong>{i.kind} · {i.nickname}</strong><small>{i.state}</small>{i.state==='Accepted'&&i.roomActive&&<button type="button" className="button button-secondary" onClick={()=>{setOpen(false);onOpenArena()}}>Open Arena</button>}</article>)}</>}
    </section>}
  </div>
}
