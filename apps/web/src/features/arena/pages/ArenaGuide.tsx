import { useState } from 'react'
import type { ArenaRules } from '../types/lobby'

export function ArenaGuide({ rules, onEnter }: { rules: ArenaRules; onEnter: () => void }) {
  const [step, setStep] = useState(0)
  const capital = new Intl.NumberFormat('en-US', { style: 'currency', currency: rules.currency, maximumFractionDigits: 0 }).format(rules.startingCash)
  const minutes = `${Math.floor(rules.tradingSeconds / 60)}:${String(rules.tradingSeconds % 60).padStart(2, '0')}`
  const slides = [
    { eyebrow: 'THE ARENA', title: 'Trade to compete.', detail: 'Challenge another trader in a shared simulated market. Your decisions, timing and risk management determine your performance.', items: [['Equal footing', `The standard duel gives each player ${capital} of independent virtual capital. Private rooms offer reviewed alternative settings.`], ['Your portfolio stays yours', 'Competition balances are separate from your personal portfolio. No real money is involved.']] },
    { eyebrow: 'HOW TO PLAY', title: 'From lobby to market.', detail: 'Find a match, wait for an opponent, then mark yourself ready. Both players must be ready before a match can start.', items: [['One shared market', 'When the exchange is prepared, both players receive the same scheduled countdown.'], ['Trade with limit orders', 'Choose buy or sell, enter quantity and limit price. Orders may rest, fill partially or be rejected.']] },
    { eyebrow: 'THE RULES', title: 'Make every trade count.', detail: `The standard duel lasts ${minutes}; private rooms show their agreed duration and capital before ready. The winner is the player with the higher final virtual equity (cash plus marked holdings). Equal equity is a draw.`, items: [['Manage your risk', 'No borrowing, leverage or short selling. Reserved cash and shares cannot be reused.'], ['Finish fairly', 'The server closes trading at the deadline, reconciles orders and calculates results.']] },
  ]
  const slide = slides[step]
  return <section className="arena-shell arena-guide" aria-label="Arena tutorial">
    <nav className="arena-guide-nav" aria-label="Tutorial progress">{['The Arena','How to play','Competition rules'].map((title, i) => <button key={title} type="button" aria-current={step === i ? 'step' : undefined} className={step === i ? 'current' : ''} onClick={() => setStep(i)}>{title}</button>)}</nav>
    <div className="arena-guide-body">
      <div className="arena-guide-story"><span className="arena-mode-label">{slide.eyebrow}</span><h3>{slide.title}</h3><p>{slide.detail}</p><div className="arena-guide-art" aria-hidden="true"><svg viewBox="0 0 480 180" fill="none"><path d="M0 150H480M0 100H480M0 50H480M80 0V180M160 0V180M240 0V180M320 0V180M400 0V180" stroke="currentColor" opacity=".13"/><path d="M0 150L60 120 90 140 145 85 185 110 238 55 280 85 330 30 370 65 425 15 480 45" stroke="currentColor" strokeWidth="1.5" opacity=".7"/><path d="M0 150L60 120 90 140 145 85 185 110 238 55 280 85 330 30 370 65 425 15 480 45V180H0Z" fill="currentColor" opacity=".06"/></svg><span>Q / ARENA</span></div></div>
      <div className="arena-guide-items"><span className="arena-mode-label">What you need to know</span>{slide.items.map(([title, text]) => <div key={title}><strong>{title}</strong><p>{text}</p></div>)}<div className="arena-guide-facts"><span>{capital} standard / player</span><span>{minutes} standard duel</span><span>Virtual only</span></div></div>
    </div>
    <div className="arena-guide-footer"><small>{rules.tradingEnabled ? 'Virtual competition · Server-controlled rules' : 'Matchmaking is available; the trading phase is not enabled yet.'}</small><div className="arena-actions"><button type="button" className="button button-secondary" onClick={step === 0 ? onEnter : () => setStep(step - 1)}>{step === 0 ? 'Skip tutorial' : 'Back'}</button><button type="button" className="button button-primary" onClick={step === slides.length - 1 ? onEnter : () => setStep(step + 1)}>{step === slides.length - 1 ? 'Enter Arena' : 'Continue →'}</button></div></div>
  </section>
}
