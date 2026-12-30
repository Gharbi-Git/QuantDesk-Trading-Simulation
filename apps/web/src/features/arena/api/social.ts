import { ArenaHttpError, createLobbyApi } from './lobbyApi'

export type SocialPlayer = {userId:string;nickname:string}
export type SocialContact = SocialPlayer & {id:string;incoming:boolean;state:'Pending'|'Accepted';presence:string}
export type SocialInvitation = SocialPlayer & {id:string;incoming:boolean;state:'Pending'|'Accepted'|'Declined'|'Withdrawn'|'Expired';kind:'Challenge'|'Rematch';rulesVersion:string;expiresAtUtc:string;matchId:string|null;roomActive:boolean}
export type SocialInbox = {serverNowUtc:string;contacts:SocialContact[];invitations:SocialInvitation[]}
export type SocialChange = {state:string;matchId:string|null}
export function pendingCount(inbox:SocialInbox|null) {
  return (inbox?.contacts.filter(x=>x.incoming&&x.state==='Pending').length??0)+(inbox?.invitations.filter(x=>x.incoming&&x.state==='Pending').length??0)
}
export function createSocialApi(fetcher:typeof fetch=fetch) {
  const root='/api/arena/social'
  async function get<T>(path:string, signal:AbortSignal, body?:object):Promise<T> {
    const headers:Record<string,string>={Accept:'application/json'}
    if(body!==undefined) {
      const tokenResponse=await fetcher('/api/auth/csrf',{credentials:'same-origin',cache:'no-store',redirect:'error',signal})
      if(!tokenResponse.ok)throw new ArenaHttpError(tokenResponse.status)
      const {csrfToken}=await tokenResponse.json() as {csrfToken?:string}
      if(!csrfToken)throw new Error('Missing CSRF token. Request not sent.')
      headers['X-CSRF-TOKEN']=csrfToken;headers['Content-Type']='application/json'
    }
    const response=await fetcher(root+path,{credentials:'same-origin',cache:'no-store',redirect:'error',signal,headers,method:body===undefined?'GET':'POST',...(body===undefined?{}:{body:JSON.stringify(body)})})
    if(!response.ok) {
      let detail:string|undefined
      try {const data=await response.json();if(typeof data.error==='string'&&data.error.length<=300)detail=data.error}catch{/* status fallback */}
      throw new ArenaHttpError(response.status,detail)
    }
    if(!response.headers.get('content-type')?.includes('application/json'))throw new Error('Unexpected social response.')
    return await response.json() as T
  }
  return {
    inbox:(signal:AbortSignal)=>get<SocialInbox>('/inbox',signal),
    search:(nickname:string,signal:AbortSignal)=>get<SocialPlayer[]>(`/players?nickname=${encodeURIComponent(nickname.trim())}`,signal),
    requestContact:(requestId:string,recipientId:string,signal:AbortSignal)=>get<SocialChange>('/contacts',signal,{requestId,recipientId}),
    contactDecision:(id:string,action:'accept'|'decline'|'withdraw'|'remove',signal:AbortSignal)=>get<SocialChange>(`/contacts/${encodeURIComponent(id)}/decision`,signal,{action}),
    requestChallenge:(requestId:string,recipientId:string,rulesVersion:string,signal:AbortSignal)=>get<SocialChange>('/challenges',signal,{requestId,recipientId,rulesVersion}),
    challengeDecision:(id:string,action:'accept'|'decline'|'withdraw',signal:AbortSignal)=>get<SocialChange>(`/challenges/${encodeURIComponent(id)}/decision`,signal,{action}),
    rematchDecision:(id:string,accept:boolean,signal:AbortSignal)=>createLobbyApi(fetcher).consentRematch(id,accept,signal),
  }
}
