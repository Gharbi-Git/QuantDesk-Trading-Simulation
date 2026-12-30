import {useEffect,useId,useRef,useState} from 'react'
import {createPortal} from 'react-dom'
import {lessonHref,lessons} from './catalog'
import type {LessonId} from './catalog'
import './education.css'
export function LessonHelpContent({topic,brief=false}:{topic:LessonId;brief?:boolean}){
 const info=lessons[topic]
 return <><p>{info.meaning}</p>{!brief&&<><h4>Formula</h4><p className="arena-info-formula">{info.formula}</p><h4>Example</h4><p>{info.example}</p><h4>Interpretation and limits</h4></>}<p>{info.limits}</p><a className="qd-lesson-link" href={`./${lessonHref(topic)}`} target="_blank" rel="noopener noreferrer">Read full lesson ↗ (new tab)</a><small>Reading does not place orders or pause a competition.</small></>
}
export function FinancialHelp({topic,brief=false}:{topic:LessonId;brief?:boolean}){
 const dialog=useRef<HTMLDialogElement>(null),trigger=useRef<HTMLButtonElement>(null),id=useId(),info=lessons[topic]
 const [open,setOpen]=useState(false)
 useEffect(()=>{if(open&&dialog.current&&!dialog.current.open)dialog.current.showModal()},[open])
 return <span className="arena-feature-info qd-financial-help"><button ref={trigger} type="button" className="arena-info-button" aria-label={`Information: ${info.title}`} title={`Information: ${info.title}`} aria-haspopup="dialog" aria-expanded={open} onClick={()=>setOpen(true)}>i</button>{open&&createPortal(<dialog ref={dialog} className="arena-info-dialog qd-financial-dialog" aria-labelledby={id} onClose={()=>{setOpen(false);trigger.current?.focus()}}><div className="arena-info-inner"><header><h3 id={id}>{info.title}</h3><button type="button" className="button button-secondary" onClick={()=>dialog.current?.close()} aria-label="Close information">Close</button></header><LessonHelpContent topic={topic} brief={brief}/></div></dialog>,document.body)}</span>
}
