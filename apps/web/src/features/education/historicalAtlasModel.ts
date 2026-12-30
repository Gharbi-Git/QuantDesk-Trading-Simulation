export function wheelTarget(previous:number,index:number,count:number){if(!Number.isInteger(index)||index<0||index>=count||!Number.isInteger(count)||count<1)throw new Error('Invalid wheel sector');return Math.ceil(previous/360)*360+1440+((360-index*360/count)%360)}
export function wheelIndex(rotation:number,count:number){return Math.round(((360-rotation%360)%360)/(360/count))%count}
export function remainingSeconds(deadline:string|null|undefined,now:number){return deadline?Math.max(0,Math.ceil((Date.parse(deadline)-now)/1000)):null}
