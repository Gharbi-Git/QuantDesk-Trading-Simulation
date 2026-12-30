import {describe,expect,it} from 'vitest'
import {validTicket,money,percent,ticketError,sessionFromHash,validConfiguration} from './simulationApi'
describe('simulation ticket presentation',()=>{
  it('accepts bounded integer shares and cent prices',()=>{expect(validTicket('30','100.05')).toBe(true);expect(validTicket('1','0.01')).toBe(true)})
  it('rejects missing, nonfinite, fractional shares and excessive precision',()=>{for(const [q,p] of [['','100'],['1',''],['0','100'],['1001','100'],['1.1','100'],['1','0'],['1','100.001'],['1','Infinity'],['1','10001']])expect(validTicket(q,p)).toBe(false)})
  it('formats financial results',()=>{expect(money(9998.5)).toBe('$9,998.50');expect(percent(-.015)).toBe('-0.01%');expect(percent(0)).toBe('+0.00%')})
})

describe('dynamic desk guards',()=>{
  const a={availableCash:1000.5,availableShares:10}, book=[{price:100.05,quantity:5}]
  it('blocks cash and share oversubscription before calling the API',()=>{
    expect(ticketError('Buy','11','100.05',a,'Limit',book)).toContain('Insufficient')
    expect(ticketError('Sell','11','100.05',a,'Limit',book)).toContain('Only 10')
    expect(ticketError('Buy','10','100.05',a,'Limit',book)).toBe('')
    expect(ticketError('Sell','1','100.05',{...a,availableShares:0},'Limit',book)).toContain('Only 0')
  })
  it('distinguishes nonexecutable IOC protection from a valid resting limit',()=>{
    expect(ticketError('Sell','10','10000',a,'ProtectedMarket',book)).toContain('No displayed liquidity')
    expect(ticketError('Sell','10','10000',a,'Limit',book)).toBe('')
    expect(ticketError('Buy','10','100.05',a,'ProtectedMarket',book)).toBe('')
  })
  it('restores only well-formed session routes',()=>{const id='12345678-1234-1234-1234-123456789abc';expect(sessionFromHash('#simulation/'+id)).toBe(id);expect(sessionFromHash('#simulation')).toBeNull();expect(sessionFromHash('#simulation/evil')).toBeNull()})
  it('validates capital, clock and simulation duration',()=>{expect(validConfiguration('25000','30','5','gbm-v1')).toBe(true);expect(validConfiguration('25000','61','5','gbm-v1')).toBe(false);expect(validConfiguration('99','30','5','gbm-v1')).toBe(false);expect(validConfiguration('100.001','30','5','gbm-v1')).toBe(false);expect(validConfiguration('100','30','0','log-ou-v1')).toBe(true)})
})
