import {useEffect,useState} from 'react'
import {createLobbyApi,lobbyError} from '../api/lobbyApi'
import type {ArenaOpponent,ArenaVisibility,ArenaRematch} from '../types/lobby'
const api=createLobbyApi()
export function ArenaProfilePrivacy(){
 const [value,setValue]=useState<ArenaVisibility|null>(null),[error,setError]=useState(''),[busy,setBusy]=useState(false)
 useEffect(()=>{const c=new AbortController();api.profileVisibility(c.signal).then(setValue).catch(e=>{if(!c.signal.aborted)setError(lobbyError(e))});return()=>c.abort()},[])
 async function save(next:ArenaVisibility){setBusy(true);setError('');try{setValue(await api.setProfileVisibility(next,AbortSignal.timeout(10000)))}catch(e){setError(lobbyError(e))}finally{setBusy(false)}}
 return <details className="arena-social-privacy"><summary>Arena profile privacy</summary><p>Your public game nickname is visible to your opponent. Sharing a portrait or career record is optional.</p>{value&&<><label><input type="checkbox" checked={value.shareAvatar} disabled={busy} onChange={e=>void save({...value,shareAvatar:e.target.checked})}/> Share my avatar with match opponents</label><label><input type="checkbox" checked={value.shareCareer} disabled={busy} onChange={e=>void save({...value,shareCareer:e.target.checked})}/> Share my recent career statistics</label></>}{error&&<small role="alert">{error}</small>}</details>
}
export function ArenaOpponentProfile({matchId}:{matchId:string}){
 const [profile,setProfile]=useState<ArenaOpponent|null>(null)
 useEffect(()=>{setProfile(null);const c=new AbortController();let timer:ReturnType<typeof setTimeout>;async function tick(){try{const p=await api.opponent(matchId,AbortSignal.any([c.signal,AbortSignal.timeout(5000)]));if(!c.signal.aborted)setProfile(p)}catch{if(!c.signal.aborted)setProfile(null)}finally{if(!c.signal.aborted)timer=setTimeout(()=>void tick(),5000)}}void tick();return()=>{c.abort();clearTimeout(timer)}},[matchId])
 if(!profile)return null
 return <aside className="arena-opponent-profile" aria-label="Opponent profile">{profile.avatarAvailable?<img src={`/api/arena/matches/${encodeURIComponent(matchId)}/opponent/avatar`} alt="Opponent avatar" width={40} height={40} onError={e=>{e.currentTarget.hidden=true}}/>:<span className="arena-opponent-initial" aria-hidden="true">{profile.nickname.slice(0,1).toUpperCase()}</span>}<div><small>Opponent</small><strong>{profile.nickname}</strong>{profile.career&&<small>Last {profile.career.matches} completed duels · {profile.career.wins} W / {profile.career.losses} L / {profile.career.draws} D</small>}</div></aside>
}
export function ArenaRematchControls({view,busy,onAccept,onDecline}:{view:ArenaRematch;busy:boolean;onAccept:()=>void;onDecline:()=>void}){
 const open=view.state==='Available'||view.state==='Pending'
 return <div className={`arena-rematch-controls${view.state==='Pending' && !view.yourAccepted && view.opponentAccepted ? ' arena-rematch-incoming' : ''}`} role="status"><strong>{view.state==='Pending'?(view.yourAccepted?'Waiting for opponent to accept':'Opponent requested a rematch'):view.state==='Created'?'Rematch accepted by both players':view.state==='Declined'?'Rematch declined':view.state==='Expired'?'Rematch invitation expired':'Play another duel?'}</strong>{open&&<><p>Same opponent, same rules. Both players must consent, then confirm readiness in the new room. Invitations expire after two minutes. Keep this report available if you want to rematch.</p><div className="arena-actions"><button type="button" className="button button-primary" disabled={busy||view.yourAccepted} onClick={onAccept}>{view.yourAccepted?'Accepted':view.opponentAccepted?'Accept rematch':'Request rematch'}</button>{view.state==='Pending'&&<button type="button" className="button button-secondary" disabled={busy} onClick={onDecline}>{view.yourAccepted?'Withdraw request':'Decline'}</button>}</div></>}</div>
}
