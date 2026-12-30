import {lessonHref,lessons,searchLessons} from './catalog'
import type {LessonId} from './catalog'
import './education.css'
export function LessonArticle({topic}:{topic:LessonId}){
 const l=lessons[topic]
 return <article className="qd-lesson-article" aria-labelledby="qd-lesson-title"><span className="eyebrow">{l.group}</span><h2 id="qd-lesson-title">{l.title}</h2><p className="qd-lesson-availability">{l.availability==='Accounting foundation'?'Accounting foundation · Live options trading not yet enabled':l.availability==='Concept only'?'Educational concept · Not enabled in current Arena':`Application: ${l.availability}`}</p><h3>What it means</h3><p>{l.meaning}</p><h3>Financial relationship</h3><p className="qd-lesson-formula">{l.formula}</p><h3>Worked example</h3><p>{l.example}</p><h3>Interpretation and limitations</h3><p>{l.limits}</p><p className="muted">Illustrative values only. Lessons never change accounts, prices or orders.</p><h3>Related lessons</h3><div className="qd-related-lessons">{searchLessons('',l.group).filter(id=>id!==topic).map(id=><a key={id} href={lessonHref(id)}>{lessons[id].title}</a>)}</div></article>
}
