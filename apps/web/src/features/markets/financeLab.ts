// Pure research calculations. Never used for execution or account settlement.
export type Right='Call'|'Put'
export type Model={spot:number;strike:number;years:number;rate:number;dividend:number;volatility:number;right:Right}
const finite=(...xs:number[])=>xs.every(Number.isFinite)
const pdf=(x:number)=>Math.exp(-x*x/2)/Math.sqrt(2*Math.PI)
// Abramowitz-Stegun normal CDF approximation, absolute error < 8e-8.
export function cdf(x:number):number {const z=Math.abs(x),t=1/(1+0.2316419*z);const p=1-pdf(z)*t*(0.319381530+t*(-0.356563782+t*(1.781477937+t*(-1.821255978+t*1.330274429))));return x===0?.5:x<0?1-p:p}
export function blackScholes(m:Model){
 const {spot:s,strike:k,years:t,rate:r,dividend:q,volatility:v,right}=m
 if(!finite(s,k,t,r,q,v)||s<=0||k<=0||s>1e9||k>1e9||t<=0||t>50||Math.abs(r)>1||q<0||q>1||v<=0||v>5||!['Call','Put'].includes(right))return null
 const root=Math.sqrt(t),ds=Math.exp(-q*t),dk=Math.exp(-r*t),d1=(Math.log(s/k)+(r-q+v*v/2)*t)/(v*root),d2=d1-v*root
 const call=right==='Call',sign=call?1:-1,price=Math.max(0,sign*(s*ds*cdf(sign*d1)-k*dk*cdf(sign*d2)))
 const delta=sign*ds*cdf(sign*d1),gamma=ds*pdf(d1)/(s*v*root),vega=s*ds*pdf(d1)*root/100
 const theta=(-s*ds*pdf(d1)*v/(2*root)-sign*r*k*dk*cdf(sign*d2)+sign*q*s*ds*cdf(sign*d1))/365
 const rho=sign*k*t*dk*cdf(sign*d2)/100
 return finite(price,delta,gamma,vega,theta,rho)?{price,delta,gamma,vega,theta,rho,d1,d2}:null
}
export function impliedVolatility(m:Omit<Model,'volatility'>,premium:number):number|null {
 const {spot:s,strike:k,years:t,rate:r,dividend:q,right}=m
 if(!blackScholes({...m,volatility:.2})||!finite(premium)||premium<=0)return null
 const a=s*Math.exp(-q*t),b=k*Math.exp(-r*t),lower=Math.max(0,right==='Call'?a-b:b-a),upper=right==='Call'?a:b
 if(premium<=lower||premium>=upper)return null
 let lo=1e-6,hi=5;const price=(volatility:number)=>blackScholes({...m,volatility})!.price
 if(premium<price(lo)||premium>price(hi))return null
 for(let i=0;i<80;i++){const mid=(lo+hi)/2;if(price(mid)<premium)lo=mid;else hi=mid}
 const vol=(lo+hi)/2;return Math.abs(price(vol)-premium)<=Math.max(1e-7,premium*1e-7)?vol:null
}
export type Leg={right:Right;strike:number;premium:number;quantity:number}
export function strategy(legs:Leg[],multiplier:number){
 if(!legs.length||legs.length>8||!Number.isInteger(multiplier)||multiplier<1||multiplier>10000||legs.some(l=>!finite(l.strike,l.premium,l.quantity)||l.strike<=0||l.strike>1e9||l.premium<0||l.premium>1e9||!Number.isInteger(l.quantity)||!l.quantity||Math.abs(l.quantity)>100||!['Call','Put'].includes(l.right)))return null
 const pnl=(s:number)=>legs.reduce((a,l)=>a+l.quantity*multiplier*(Math.max(0,l.right==='Call'?s-l.strike:l.strike-s)-l.premium),0)
 const strikes=[0,...new Set(legs.map(l=>l.strike))].sort((a,b)=>a-b),points=strikes.map(s=>({s,p:pnl(s)})),slope=legs.filter(l=>l.right==='Call').reduce((a,l)=>a+l.quantity*multiplier,0)
 const roots:number[]=[],zeroRanges:{from:number;to:number|null}[]=[];const zero=(x:number)=>Math.abs(x)<1e-7
 for(let i=0;i<points.length;i++){const a=points[i],b=points[i+1];if(zero(a.p))roots.push(a.s);if(b){if(zero(a.p)&&zero(b.p))zeroRanges.push({from:a.s,to:b.s});else if(a.p*b.p<0)roots.push(a.s-a.p*(b.s-a.s)/(b.p-a.p))}else if(slope!==0){const root=a.s-a.p/slope;if(root>a.s)roots.push(root)}else if(zero(a.p))zeroRanges.push({from:a.s,to:null})}
 return {pnl,roots:[...new Set(roots)].sort((a,b)=>a-b),zeroRanges,points,netDebit:legs.reduce((a,l)=>a+l.quantity*l.premium*multiplier,0),maxProfit:slope>0?null:Math.max(...points.map(p=>p.p)),minProfit:slope<0?null:Math.min(...points.map(p=>p.p))}
}
export type Bond={face:number;coupon:number;years:number;frequency:number;yieldRate:number}
export function bond(m:Bond){
 const {face,coupon,years,frequency:f,yieldRate:y}=m
 if(!finite(face,coupon,years,f,y)||face<=0||face>1e9||coupon<0||coupon>1||!Number.isInteger(years)||years<1||years>50||![1,2,4].includes(f)||y<-.9*f||y>5)return null
 const n=years*f,rate=y/f,flows=Array.from({length:n},(_,i)=>{const k=i+1,amount=face*coupon/f+(k===n?face:0);return {period:k,time:k/f,amount,pv:amount/(1+rate)**k}}),price=flows.reduce((a,b)=>a+b.pv,0)
 const macaulay=flows.reduce((a,b)=>a+b.time*b.pv,0)/price,modified=macaulay/(1+rate),convexity=flows.reduce((a,b)=>a+b.period*(b.period+1)*b.pv,0)/(price*f*f*(1+rate)**2)
 return finite(price,macaulay,modified,convexity)&&price>0?{price,macaulay,modified,convexity,dv01:price*modified*.0001,flows}:null
}
export function yieldToMaturity(m:Omit<Bond,'yieldRate'>,price:number):number|null {
 if(!finite(price)||price<=0||!bond({...m,yieldRate:0}))return null
 let lo=-.9*m.frequency,hi=5;const p=(yieldRate:number)=>bond({...m,yieldRate})?.price??Infinity
 if(price>p(lo)||price<p(hi))return null
 for(let i=0;i<100;i++){const mid=(lo+hi)/2;if(p(mid)>price)lo=mid;else hi=mid}
 const result=(lo+hi)/2;return Math.abs(p(result)-price)<=Math.max(1e-6,price*1e-8)?result:null
}
export const ratio=(n:number|null|undefined,d:number|null|undefined)=>n!=null&&d!=null&&finite(n,d)&&d>0?n/d:null
