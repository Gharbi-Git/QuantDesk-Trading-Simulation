import {ArenaProfilePrivacy,ArenaOpponentProfile,ArenaRematchControls} from './ArenaSocial'
import {ArenaFeatureInfo} from './ArenaFeatureInfo'
import { useEffect, useState, useRef } from 'react'
import {requiresRejoin} from '../api/rejoin'
import type {EntryChoice} from '../api/rejoin'
import { mayConfirm, mayLeave } from '../api/lobbyApi'
import { privatePresets, presetFor, invitation, parseInvitation, choosePrivatePreset } from '../api/privateRules'
import { roomScreen } from '../api/roomScreen'
import { useArenaLobby } from '../hooks/useArenaLobby'
import { ArenaGuide } from './ArenaGuide'
import { ArenaMatchStage, ArenaResultStage } from './ArenaMatchStage'
import { guideSeen, rememberGuide } from '../api/arenaGuide'
import './arena-lobby.css'

const money = (amount: number, currency: string) => new Intl.NumberFormat('en-US', { style: 'currency', currency, maximumFractionDigits: 0 }).format(amount)
const duration = (seconds: number) => `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`
function Swords() { return <svg width="30" height="30" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" aria-hidden="true"><path d="m4 3 13 13M20 3 7 16M4 14l6 6m4-6 6 6M5 19l-2 2m16-2 2 2" /></svg> }
function Avatar({ empty, name }: { empty?: boolean; name: string }) { return <div className={`arena-avatar${empty ? ' arena-avatar-empty' : ''}`} aria-hidden="true">{empty ? <svg width="25" height="25" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.4"><circle cx="12" cy="8" r="3"/><path d="M5 20v-2a7 7 0 0 1 14 0v2"/></svg> : name.trim().slice(0, 1).toUpperCase() || '?'}</div> }
function Elapsed({ since }: { since: string }) {
  const [now, setNow] = useState(Date.now)
  useEffect(() => { const interval = window.setInterval(() => setNow(Date.now()), 1000); return () => window.clearInterval(interval) }, [])
  const start = Date.parse(since)
  return <span className="arena-elapsed">{Number.isFinite(start) ? duration(Math.max(0, Math.floor((now - start) / 1000))) : '—'}</span>
}

export function ArenaLobby({ owner, liveRevision, liveConnected, onExit }: { owner: string; liveRevision: number; liveConnected: boolean; onExit: () => void }) {
  const monitor = new URLSearchParams(window.location.search).get('arenaMonitor')==='1'
  const [entry,setEntry]=useState<EntryChoice>('unresolved')
  const { snapshot, busy, readError, actionError, reload, act } = useArenaLobby(owner, liveRevision, !monitor && entry==='entered',!monitor)
  const rules = snapshot?.rules
  const match = snapshot?.match
  const ticket = snapshot?.ticket
  const room = snapshot?.room
  const actualScreen = snapshot ? roomScreen(snapshot) : null
  const rejoin = requiresRejoin(match,entry,monitor)
  const settling = !!match && (match.state==='Finalizing' || (match.state==='Running' && !!match.forfeiture))
  const waitingNew = (entry==='new' && actualScreen!=='home') || (!monitor && entry==='unresolved' && settling)
  const screen = rejoin || waitingNew ? 'home' : actualScreen
  const rejoinDialog=useRef<HTMLDialogElement>(null)
  useEffect(()=>{if(rejoin){if(!rejoinDialog.current?.open)rejoinDialog.current?.showModal()}else rejoinDialog.current?.close()},[rejoin])
  useEffect(()=>{if(snapshot && entry==='unresolved' && !rejoin)setEntry(settling?'new':'entered')},[snapshot,entry,rejoin,settling])
  useEffect(()=>{if(entry==='new' && actualScreen==='home')setEntry('entered')},[entry,actualScreen])
  const [inviteCode, setInviteCode] = useState('')
  const [privateVersion,setPrivateVersion] = useState('')
  const presets = rules ? privatePresets(rules) : []
  const selectedPreset = rules ? presetFor(rules,privateVersion) ?? presetFor(rules,rules.rulesVersion) : undefined
  const incoming = rules ? parseInvitation(inviteCode,rules) : null
  const incomingPreset = incoming && rules ? presetFor(rules,incoming.rulesVersion) : undefined
  const ticketPreset = ticket && rules ? presetFor(rules,ticket.rulesVersion) : undefined
  const shareCode = ticket?.privateRoomCode && rules ? invitation(ticket.privateRoomCode,ticket.rulesVersion,rules) : ''
  const [copied, setCopied] = useState(false)
  const [guideOverride, setGuideOverride] = useState<string | null>(null)
  const [guideDismissed, setGuideDismissed] = useState<string | null>(null)
  const showGuide = !rejoin && !waitingNew && screen === 'home' && !!rules && (guideOverride === rules.rulesVersion || (guideDismissed !== rules.rulesVersion && !guideSeen(localStorage, owner, rules.rulesVersion)))
  const blocked = busy || !!readError || rejoin || waitingNew
  const bothReady = room?.participants.every(p => p.ready) ?? false
  const mine = room?.participants.find(p => p.isYou)
  const phase = snapshot?.readiness?.state ?? match?.state
  const notice = readError || actionError
  if(monitor && screen!=='trading' && screen!=='finalizing' && screen!=='finished') return <section className="arena-lobby"><h2>Arena monitor</h2><p>Waiting for your active trading session. Use the primary window to join or start.</p><button type="button" onClick={()=>window.close()}>Close monitor</button></section>
  return <section className="arena-lobby" data-screen={showGuide ? 'guide' : screen ?? 'loading'} aria-label="Trading Arena">
    <header className="arena-heading">
      <div className="arena-heading-title"><span className="arena-heading-icon"><Swords /></span><div><h2>{screen === 'room' ? 'Match room' : 'Trading Arena'}</h2><p>Competitive trading · PvP</p></div></div>
      <div className="arena-statusbar"><span className="arena-connection"><i className={liveConnected ? 'arena-dot live' : 'arena-dot'} />{liveConnected ? 'Live updates' : 'Polling updates'}</span><button type="button" className="arena-refresh" onClick={reload} disabled={busy} title="Refresh status" aria-label="Refresh Arena status">↻</button></div>
    </header>
    {notice && <div className="arena-notice" role="alert">{notice}<button type="button" className="button button-secondary" onClick={reload} disabled={busy}>Retry</button></div>}
    {!snapshot && !notice && <div className="arena-shell arena-center" role="status"><span className="arena-spinner" />Connecting to Arena…</div>}
    {snapshot && rules && <>
      {showGuide && <ArenaGuide key={rules.rulesVersion} rules={rules} onEnter={() => { rememberGuide(localStorage, owner, rules.rulesVersion); setGuideDismissed(rules.rulesVersion); setGuideOverride(null) }} />}
      {screen === 'home' && !showGuide && <section className="arena-shell arena-home" aria-labelledby="arena-mode-title">
        <div className="arena-mode-intro"><div className="arena-mode-label">COMPETITIVE DUEL / PVP</div><h3 id="arena-mode-title">Player vs Player<span>.</span></h3><p>One opponent. One shared market. Put your strategy to the test and finish with the highest portfolio equity.</p><div className="arena-mode-emblem" aria-hidden="true"><Swords /></div></div>
        <div className="arena-mode-details"><span className="arena-mode-label">PUBLIC MATCHMAKING · FIXED RULES</span>
        <div className="arena-rule-strip"><div><span>Starting capital</span><strong>{money(rules.startingCash, rules.currency)}</strong></div><div><span>Duration</span><strong>{duration(rules.tradingSeconds)}</strong></div><div><span>Players</span><strong>2</strong></div></div>
        <button type="button" className="button button-primary arena-primary" disabled={blocked} onClick={() => void act('join')}>{busy ? 'Joining…' : 'Find match'}</button>
        {rules.privateRoomsEnabled && <div className="arena-private-entry"><span className="arena-mode-label">PLAY WITH A FRIEND</span> <ArenaFeatureInfo topic="rules" brief/>
          <h4>Configure your duel.</h4><fieldset className="arena-preset-field" disabled={blocked}><legend>Competition duration</legend><div className="arena-preset-options">{[...new Set(presets.map(p=>p.tradingSeconds))].sort((a,b)=>a-b).map(seconds=><label key={seconds}><input type="radio" name="arena-duration" checked={selectedPreset?.tradingSeconds===seconds} onChange={()=>{const p=choosePrivatePreset(presets,selectedPreset,'tradingSeconds',seconds);if(p)setPrivateVersion(p.rulesVersion)}}/><span>{seconds/60} min</span></label>)}</div></fieldset>
          <fieldset className="arena-preset-field" disabled={blocked}><legend>Starting capital per player</legend><div className="arena-preset-options">{[...new Set(presets.map(p=>p.startingCash))].sort((a,b)=>a-b).map(amount=><label key={amount}><input type="radio" name="arena-capital" checked={selectedPreset?.startingCash===amount} disabled={!presets.some(p=>p.startingCash===amount&&p.tradingSeconds===selectedPreset?.tradingSeconds)} onChange={()=>{const p=choosePrivatePreset(presets,selectedPreset,'startingCash',amount);if(p)setPrivateVersion(p.rulesVersion)}}/><span>{money(amount,rules.currency)}</span></label>)}</div></fieldset>
          {selectedPreset&&<dl className="arena-private-summary"><div><dt>Duration</dt><dd>{duration(selectedPreset.tradingSeconds)}</dd></div><div><dt>Per player</dt><dd>{money(selectedPreset.startingCash,rules.currency)}</dd></div><div><dt>Total virtual funding</dt><dd>{money(2*selectedPreset.startingCash,rules.currency)}</dd></div><div><dt>Winning criterion</dt><dd>Highest final equity</dd></div></dl>}
          <button type="button" className="button button-secondary" disabled={blocked||!selectedPreset} onClick={()=>void act('private-create',undefined,selectedPreset?.rulesVersion)}>Create private room</button>
          <label htmlFor="arena-invite-code">Have an invite code?</label><div className="arena-invite-row"><input id="arena-invite-code" value={inviteCode} onChange={e=>setInviteCode(e.target.value)} placeholder="Paste room code" maxLength={166} autoComplete="off"/><button type="button" className="button button-secondary" disabled={blocked||!incoming} onClick={()=>void act('private-join',inviteCode)}>Join room</button></div>{incomingPreset&&<small>Invite settings: {duration(incomingPreset.tradingSeconds)} · {money(incomingPreset.startingCash,rules.currency)} per player. Confirm in the room before starting.</small>}</div>}
        {rules.opponentProfilesEnabled && !monitor && <ArenaProfilePrivacy/>}<small>Virtual funds only · Your personal portfolio is unaffected</small>
        <button type="button" className="arena-guide-link" disabled={blocked} onClick={() => setGuideOverride(rules.rulesVersion)}>How to play &amp; competition rules</button></div>
      </section>}
      {rejoin && match && <dialog ref={rejoinDialog} className="arena-info-dialog" onCancel={e=>e.preventDefault()} aria-labelledby="arena-rejoin-title"><div className="arena-info-inner"><h3 id="arena-rejoin-title">Rejoin previous session?</h3><p>You have an existing competition. {money(match.startingCash,match.currency)} per player · {duration(match.tradingSeconds??rules.tradingSeconds)}.</p><p>Rejoin to continue, or forfeit to enter a new competition.</p><div className="arena-return-actions"><button type="button" className="button button-primary" onClick={()=>setEntry('entered')}>Rejoin previous session</button><button type="button" className="button button-secondary" disabled={busy||!!readError||(!match.forfeiture&&match.state!=='Running'&&match.state!=='Finalizing')} onClick={()=>{if(!window.confirm('Forfeit your existing competition? This decision is permanent.'))return;setEntry('new');if(match.state==='Running'&&!match.forfeiture)void act('surrender')}}>{match.forfeiture||match.state==='Finalizing'?'New match after settlement':'Forfeit and start new match'}</button></div><small>One active competition per account. New matchmaking opens after the existing financial settlement.</small></div></dialog>}
      {waitingNew&&match&&<div className="arena-notice" role="status"><div><strong>{match.state==='Completed'?'Previous match settled':match.forfeiture?'Previous match forfeited — settlement pending':'Previous match still active'}</strong><p>{match.state==='Completed'?'You can start a new competition.':'Outstanding orders are being reconciled. New matchmaking opens when settlement is verified.'}</p></div>{actualScreen==='finished'?<><button type="button" className="button button-primary" disabled={busy||!!readError} onClick={()=>void act('clear')}>Continue to new match</button><button type="button" className="button button-secondary" onClick={()=>setEntry('entered')}>View results</button></>:<><button type="button" className="button button-secondary" onClick={()=>setEntry('entered')}>View previous match</button>{match.state==='Running'&&!match.forfeiture&&<button type="button" className="button button-primary" disabled={busy||!!readError} onClick={()=>void act('surrender')}>Retry surrender</button>}</>}</div>}
      {screen === 'search'  && ticket && <section className="arena-shell arena-center arena-search" aria-labelledby="arena-search-title">
        <div className="arena-search-indicator"><Swords /><span /></div>
        <h3 id="arena-search-title">{ticket.privateRoomCode?'Private room':'Finding an opponent'}</h3><div className="arena-search-time"><Elapsed since={ticket.enqueuedAtUtc} /></div>
        <div className="arena-versus"><div className="arena-seat"><Avatar name="You"/><strong>You</strong><span className="arena-seat-status ready">Joined</span></div><span className="arena-vs">VS</span><div className="arena-seat arena-seat-empty"><Avatar empty name=""/><strong>Searching…</strong><span className="arena-seat-status">Open slot</span></div></div>
        <button type="button" className="button button-secondary arena-primary" disabled={blocked} onClick={() => void act('cancel')}>{busy ? 'Please wait…' : 'Cancel search'}</button>
        {ticket.privateRoomCode && <div className="arena-private-entry"><label htmlFor="arena-share-code">Share this single-use room code with your opponent</label><div className="arena-invite-row"><input id="arena-share-code" readOnly value={shareCode} onFocus={e=>e.currentTarget.select()}/><button type="button" className="button button-secondary" onClick={()=>{void navigator.clipboard.writeText(shareCode).then(()=>setCopied(true)).catch(()=>setCopied(false))}}>{copied?'Copied':'Copy'}</button></div>{ticketPreset&&<small>{duration(ticketPreset.tradingSeconds)} · {money(ticketPreset.startingCash,rules.currency)} per player</small>}</div>}
        <small role="status">Waiting for another player. The room opens automatically. Searches expire after {Math.floor((rules.searchTimeoutSeconds??600)/60)} minutes.</small>
      </section>}
      {screen === 'recover' && <section className="arena-shell arena-center"><h3>Reconnect to matchmaking</h3><p>Your previous request is saved.</p><button type="button" className="button button-primary arena-primary" disabled={blocked} onClick={() => void act('join')}>Recover match</button></section>}
      {rules.opponentProfilesEnabled && match && !monitor && ['room','trading','preparing','finished'].includes(screen??'') && <ArenaOpponentProfile key={`opponent-${match.matchId}`} matchId={match.matchId}/>}
      {screen === 'room' && match && <section className="arena-shell arena-room" aria-label="Player room">
        <div className="arena-room-header"><div><span className="arena-mode-label">PVP DUEL</span><h3>{phase === 'Waiting' ? 'Opponent found' : phase === 'Running' ? 'Match in progress' : phase === 'Warmup' || phase === 'Countdown' ? 'Preparing market' : 'Match room'}</h3></div><span className="arena-room-count"><i className="arena-dot live" />2 / 2 joined</span></div>
        <div className="arena-versus">{(() => {
          const seats = match.participants.map(p => {
            const member = room?.participants.find(r => r.slot === p.slot)
            const consent = snapshot.readiness?.participants.find(r => r.slot === p.slot)?.confirmed
            return { ...p, name: member?.displayName ?? (p.isYou ? 'You' : 'Opponent'), ready: member?.ready ?? consent ?? p.isReady }
          }).sort((a, b) => Number(b.isYou) - Number(a.isYou))
          const seat = (p: typeof seats[number]) => <div className={`arena-seat${p.ready ? ' arena-seat-ready' : ''}`} key={p.slot}><Avatar name={p.name}/><strong title={p.name}>{p.name}</strong><span className="arena-seat-role">{p.isYou ? 'You' : 'Opponent'}</span><span className={`arena-seat-status${p.ready ? ' ready' : ''}`}><i className={`arena-dot${p.ready ? ' live' : ''}`} />{p.ready ? 'Ready' : 'Not ready'}</span></div>
          return <>{seat(seats[0])}<span className="arena-vs">VS</span>{seat(seats[1])}</>
        })()}</div>
        <div className="arena-room-summary"><span>{money(match.startingCash, match.currency)} / player</span><span>{duration(match.tradingSeconds??ticketPreset?.tradingSeconds??rules.tradingSeconds)} duration</span><span>Virtual market</span></div>
        {phase === 'Waiting' && <div className="arena-room-controls">
          <p className="arena-room-message" role="status">{bothReady ? 'Both players ready.' : 'Waiting for both players to get ready.'}</p>
          <div className="arena-actions">
            {room && mine && <button type="button" className={`button ${mine.ready ? 'button-secondary' : 'button-primary'}`} disabled={blocked} onClick={() => void act(mine.ready ? 'unready' : 'ready')}>{mine.ready ? 'Not ready' : 'Ready'}</button>}
            {!room && snapshot.readiness && <button type="button" className="button button-primary" disabled={blocked || !mayConfirm(snapshot)} onClick={() => void act('confirm')}>{snapshot.readiness.yourConfirmed ? 'Ready ✓' : 'Ready'}</button>}
            <button type="button" className="button button-primary arena-start" disabled={blocked || !bothReady || !room?.startEnabled} onClick={() => void act('start')}>{busy ? 'Please wait…' : 'Start match'}</button>
            {mayLeave(snapshot) && <button type="button" className="button button-secondary arena-leave" disabled={blocked} onClick={() => void act('cancel')}>Leave room</button>}
          </div>
          <small>Rooms expire after {Math.floor((rules.roomTimeoutSeconds??300)/60)} minutes if not started.</small><small>{!room?.startEnabled ? 'Market service unavailable. Contact the local operator.' : bothReady ? 'Either player can start the duel. Virtual capital is allocated once.' : 'Confirm when you are ready.'}</small>
        </div>}
        {phase !== 'Waiting' && <p role="status">{phase === 'Running' ? 'Trading terminal integration is pending.' : `Server status: ${phase}.`}</p>}
      </section>}
      {match && (screen === 'preparing' || screen === 'trading' || screen === 'finalizing') && <ArenaMatchStage key={`stage-${match.matchId}`} match={match} tradingEnabled={rules.tradingEnabled} owner={owner} onExit={()=>{setEntry('unresolved');onExit()}} onSurrender={monitor||busy||!!readError||!rules.roomEnabled?undefined:()=>void act('surrender')} lobbyStale={!!readError} />}
      {screen === 'finished' && <section className={`arena-shell arena-center arena-finish${match?.state === 'Completed' ? ' arena-finish-completed' : ''}`}><div className="arena-finish-header"><div><span className="arena-mode-label">COMPETITION CLOSED</span><h3>{match?.state === 'Completed' ? 'Match complete' : ticket?.state === 'Cancelled' ? 'Search cancelled' : 'Room closed'}</h3><p>{match?.state === 'Completed' ? 'Your competition has ended.' : match?.yourAccountId ? 'Market preparation was cancelled. Your personal portfolio is unchanged.' : 'You can find another opponent.'}</p></div></div>{match?.state==='Completed' && snapshot.rematch && !monitor && <ArenaRematchControls view={snapshot.rematch} busy={blocked} onAccept={()=>void act('rematch')} onDecline={()=>void act('decline-rematch')}/>} {match?.state === 'Completed' && <ArenaResultStage key={`result-${match.matchId}`} matchId={match.matchId}/>}<button type="button" className="button button-primary arena-primary" disabled={blocked} onClick={()=>{if(monitor){window.close();return}void act('clear')}}>{monitor?'Close monitor':'Back to Arena'}</button></section>}
    </>}
  </section>
}
