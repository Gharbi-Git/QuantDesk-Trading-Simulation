import {expect,test} from 'vitest'
import {renderToStaticMarkup} from 'react-dom/server'
import {featureHelp} from '../arena/api/featureHelp'
import {groups,lessonFromHash,lessonHref,lessonIds,lessons,searchLessons} from './catalog'
import {LessonArticle} from './EducationCenter'
import {FinancialHelp,LessonHelpContent} from './FinancialHelp'
import {OptionHoldings} from '../portfolio/components/OptionHoldings'
test('every existing help topic is retained in the canonical catalogue',()=>{for(const [id,help] of Object.entries(featureHelp)){expect(lessons[id as keyof typeof lessons]).toMatchObject(help)}})
test('every lesson has complete content and a valid unique deep link',()=>{expect(new Set(lessonIds).size).toBe(lessonIds.length);for(const id of lessonIds){expect(lessonFromHash(lessonHref(id))).toBe(id);expect(groups).toContain(lessons[id].group);for(const v of Object.values(lessons[id]))expect(v.trim()).not.toBe('')}})
test('search is case-insensitive, combines terms and supports categories',()=>{expect(searchLessons('  LONG CALL ','Options')).toContain('call');expect(searchLessons('volatility','Quantitative analysis')).toContain('volatility');expect(searchLessons('nonexistent qd phrase')).toEqual([]);expect(searchLessons('','Options').every(id=>lessons[id].group==='Options')).toBe(true)})
test('invalid deep links are not resolved as lessons',()=>{for(const hash of ['#education','#education/unknown','#education/__proto__','#arena','#education/call/extra'])expect(lessonFromHash(hash)).toBeNull()})
test('contextual help opens exact lesson in separate tab without order controls',()=>{const markup=renderToStaticMarkup(<LessonHelpContent topic="microprice"/>);expect(markup).toContain('href="./#education/microprice"');expect(markup).toContain('target="_blank"');expect(markup).toContain('rel="noopener noreferrer"');expect(markup).toContain('Reading does not place orders');expect(renderToStaticMarkup(<FinancialHelp topic="microprice"/>)).toContain('Information: Microprice')})
test('options lessons mark live trading unavailable; no fixture holdings are seeded',()=>{const markup=renderToStaticMarkup(<LessonArticle topic="call"/>);expect(markup).toContain('Live options trading not yet enabled');expect(markup).toContain('Illustrative values only');const empty=renderToStaticMarkup(<OptionHoldings rows={[]} marketValue={0} currency="USD"/>);expect(empty).toContain('No options positions yet');expect(empty).toContain('./#education/call');expect(empty).not.toContain('fixture-call')})
