import { expect, test } from 'vitest'
import lobby from '../pages/ArenaLobby.tsx?raw'
import profile from '../../../app/PlayerProfileEditor.tsx?raw'

// Source-level guards for the actual JSX siblings that collided during the
// live-to-results transition. Stable keys must still reset on a new match.
test('opponent profile, live stage and result use distinct stable match keys', () => {
  expect(lobby).toContain('ArenaOpponentProfile key={`opponent-${match.matchId}`}')
  expect(lobby).toContain('ArenaMatchStage key={`stage-${match.matchId}`}')
  expect(lobby).toContain('ArenaResultStage key={`result-${match.matchId}`}')
  expect(lobby).not.toContain('key={match.matchId}')
})
test('rematch controls are above the report, not below analytics', () => {
  const controls = lobby.indexOf('<ArenaRematchControls ')
  const report = lobby.indexOf('<ArenaResultStage ')
  expect(controls).toBeGreaterThan(0)
  expect(report).toBeGreaterThan(controls)
})
test('nickname HTML pattern works with the browser v flag', () => {
  const pattern = profile.match(/pattern=\{String\.raw`([^`]+)`\}/)?.[1]
  expect(pattern).toBeDefined()
  const regex = new RegExp(`^(?:${pattern})$`, 'v')
  for (const valid of ['abc', 'A-Z_0.9', '777thatbaddie777', 'x'.repeat(32)]) expect(regex.test(valid)).toBe(true)
  for (const invalid of ['ab', 'x'.repeat(33), 'abc def', 'abc@def', 'abc/def', 'éabc']) expect(regex.test(invalid)).toBe(false)
})
