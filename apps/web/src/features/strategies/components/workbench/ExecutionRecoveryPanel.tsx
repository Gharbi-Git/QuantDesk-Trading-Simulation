import {
  describeExecutionRecovery,
} from '../../types/executionRecovery'

import type {
  ExecutionRecoveryState,
} from '../../types/executionRecovery'

import './execution-recovery-panel.css'


type Props = {
  recovery: ExecutionRecoveryState
  onRefresh: () => void
  onRecover: (executionId: string) => void
}


export function ExecutionRecoveryPanel({
  recovery,
  onRefresh,
  onRecover,
}: Props) {
  const notice =
    describeExecutionRecovery(recovery)

  if (!notice) {
    return null
  }

  return (
    <section
      className="rs-execution-recovery"
      aria-label="Execution recovery"
    >
      <span role="status">
        {notice}
      </span>

      {recovery.phase === 'ready'
        && recovery.candidates.length > 0 && (
          <select
            aria-label="Recover an outstanding execution"
            value=""
            onChange={event => {
              if (event.target.value) {
                onRecover(event.target.value)
              }
            }}
          >
            <option value="" disabled>
              Select execution to recover
            </option>

            {recovery.candidates.map(candidate => (
              <option
                key={candidate.status.executionId}
                value={candidate.status.executionId}
              >
                {candidate.entryPointPath}
                {' · '}
                {candidate.status.state}
                {' · '}
                {candidate.status.executionId}
              </option>
            ))}
          </select>
        )}

      {recovery.phase !== 'idle'
        && recovery.phase !== 'checking' && (
          <button
            type="button"
            onClick={onRefresh}
          >
            Refresh recovery
          </button>
        )}
    </section>
  )
}