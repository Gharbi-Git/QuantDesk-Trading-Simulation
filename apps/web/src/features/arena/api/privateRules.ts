import type { ArenaPrivatePreset, ArenaRules } from '../types/lobby'
const uuid = (value:string) => /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value) && value !== '00000000-0000-0000-0000-000000000000'
export function privatePresets(rules: ArenaRules): ArenaPrivatePreset[] {
  const base = {rulesVersion:rules.rulesVersion,startingCash:rules.startingCash,tradingSeconds:rules.tradingSeconds}
  if (rules.privatePresets === undefined || (!rules.privateRoomsEnabled && Array.isArray(rules.privatePresets) && rules.privatePresets.length===0)) return [base]
  const presets = rules.privatePresets
  if (!Array.isArray(presets) || presets.length < 1 || presets.length > 9 || presets.some(p => !p || typeof p.rulesVersion !== 'string' || !/^[a-z0-9-]{1,128}$/.test(p.rulesVersion) || ![5000,10000,25000].includes(p.startingCash) || ![300,600,900].includes(p.tradingSeconds)) || new Set(presets.map(p=>p.rulesVersion)).size !== presets.length || !presets.some(p=>p.rulesVersion===base.rulesVersion&&p.startingCash===base.startingCash&&p.tradingSeconds===base.tradingSeconds)) throw new Error('Invalid private competition rules.')
  return presets
}
export function presetFor(rules:ArenaRules, version:string) { return privatePresets(rules).find(p=>p.rulesVersion===version) }
export function invitation(code:string, version:string, rules:ArenaRules):string {
  if(!uuid(code)||!presetFor(rules,version)) throw new Error('Invalid private room invitation.')
  return version===rules.rulesVersion?code:`${code}~${version}`
}
export function parseInvitation(raw:string,rules:ArenaRules):{code:string;rulesVersion:string}|null {
  const parts=raw.trim().split('~'); const code=parts[0].toLowerCase(); const version=parts[1]??rules.rulesVersion
  if(parts.length>2||!uuid(code)||!presetFor(rules,version))return null
  return {code,rulesVersion:version}
}
export function matchRulesAgree(rules:ArenaRules, match:{rulesVersion:string;startingCash:number;tradingSeconds?:number;currency:string}):boolean {
  const preset=presetFor(rules,match.rulesVersion)
  return !!preset&&match.currency===rules.currency&&match.startingCash===preset.startingCash&&(match.tradingSeconds===preset.tradingSeconds||(match.rulesVersion===rules.rulesVersion&&match.tradingSeconds===undefined))
}

// Preserve the other dimension where possible; never synthesize an unapproved rule ID.
export function choosePrivatePreset(presets: ArenaPrivatePreset[], current: ArenaPrivatePreset | undefined, dimension: 'tradingSeconds' | 'startingCash', value: number) {
  const choices=presets.filter(p=>p[dimension]===value)
  const other=dimension==='tradingSeconds'?'startingCash':'tradingSeconds'
  return choices.find(p=>p[other]===current?.[other])??choices[0]
}
