import {
  useEffect,
  useState,
  useSyncExternalStore,
} from 'react'

import {
  researchExecutionApi,
} from '../../api/researchExecutionApi'

import type {
  ExecutionResult,
} from '../../api/researchExecutionEvidence'

import {
  createExecutionResultController,
  formatExecutionMetricValue,
  sameExecutionResultTarget,
} from '../../types/executionResult'

import type {
  ExecutionResultTarget,
} from '../../types/executionResult'

import {
  formatExecutionDiagnosticLocation,
} from '../../types/executionConsole'


import { ExecutionPlotsPanel } from './ExecutionPlotsPanel'
import './execution-result-panel.css'

type Detail = readonly [
  string,
  string | number | null | undefined,
]

function Details({
  items,
}: {
  items: readonly Detail[]
}) {
  return (
    <dl className="rs-result-details">
      {items.map(([label, value]) => (
        <div
          key={label}
          className="rs-result-detail"
        >
          <dt>
            {label}
          </dt>

          <dd>
            {value === undefined ||
            value === null
              ? 'Not reported'
              : String(value)}
          </dd>
        </div>
      ))}
    </dl>
  )
}

function evidenceStatus(
  value: {
    status: string
    reason?: string
  },
): string {
  return value.status +
    (
      value.reason
        ? ' · ' + value.reason
        : ''
    )
}

function ResultEvidence({
  result, active,
}: {
  result: ExecutionResult
  active: boolean
}) {
  const {
    process,
    output,
    resourceUsage,
    structuredResults,
    artifacts,
    reproducibility,
  } = result

  const source =
    reproducibility.source

  const error =
    'error' in result
      ? result.error
      : undefined

  const stopReason =
    'stopReason' in result
      ? result.stopReason
      : undefined

  return (
    <div className="rs-result-view">
      <div className="rs-result-overview">
        <div className="rs-result-heading">
          <h3>{source.entryPointPath}</h3>
          <span className="rs-result-state" data-state={result.state}>{result.state}</span>
        </div>
        <div className="rs-result-kpis">
          <div><span>End-to-end time</span><strong>{(Math.max(0,Date.parse(result.completedAt)-Date.parse(result.submittedAt))/1000).toFixed(2)} s</strong></div>
          <div><span>CPU time</span><strong>{resourceUsage.cpuTimeMs === undefined ? 'Not reported' : resourceUsage.cpuTimeMs + ' ms'}</strong></div>
          <div><span>Output captured</span><strong>{(output.stdout.capturedBytes + output.stderr.capturedBytes).toLocaleString()} B</strong></div>
          <div><span>Execution mode</span><strong>{reproducibility.mode}</strong></div>
        </div>
        {stopReason && <p className="rs-output-muted">Stop reason: {stopReason}</p>}
        {error && <p className="rs-result-error">{error.code}: {error.message}</p>}
      </div>
      {result.workspacePublication && <section className="rs-result-section">
        <div className="rs-result-heading"><h3>Project files</h3>
          <span className="rs-result-state">{result.workspacePublication.status}</span></div>
        <p>Working directory: {result.workspacePublication.workingDirectory || 'Project root'}</p>
        <p role="status">{({
          PUBLISHED: 'Changes saved in a new project revision. Open the files in Explorer.',
          UNCHANGED: 'No project files changed.',
          CONFLICT: 'The project changed during execution. The run did not overwrite it.',
          REJECTED: 'Generated workspace exceeded its limits or contained unsupported entries. No changes saved.',
          UNAVAILABLE: 'The worker could not verify a complete workspace capture. No changes saved.',
          NOT_APPLICABLE: 'Only successfully settled runs can publish workspace changes.',
        })[result.workspacePublication.status]}</p>
        {result.workspacePublication.status === 'CONFLICT' && result.workspacePublication.candidateExpiresAt &&
          <a className="rs-evidence-button" href={`/api/research/executions/${result.executionId}/workspace-candidate`}>
            Download conflict workspace ZIP (available for 24 hours)
          </a>}
      </section>}
      <ExecutionPlotsPanel key={result.resultId} result={result} active={active} />
      <details className="rs-result-technical">
        <summary>Execution evidence & reproducibility</summary>
        <div className="rs-result-view">
      <section className="rs-result-section">
        <div className="rs-result-heading">
          <h3>
            Execution result
          </h3>

          <span
            className="rs-result-state"
            data-state={result.state}
          >
            {result.state}
          </span>
        </div>

        <Details
          items={[
            ['Execution ID', result.executionId],
            ['Result ID', result.resultId],
            ['Contract version', result.contractVersion],
            ['Submitted', result.submittedAt],
            ['Completed', result.completedAt],
            ['Total elapsed (ms)', Math.max(0, Date.parse(result.completedAt) - Date.parse(result.submittedAt))],
            ['Stop reason', stopReason ?? 'None'],
          ]}
        />

        {error && (
          <div className="rs-result-error">
            <strong>
              {error.code}
            </strong>

            <span>
              {error.message}
            </span>
          </div>
        )}
      </section>

      <section className="rs-result-section">
        <h3>
          Process and resource usage
        </h3>

        <Details
          items={[
            [
              'Process launched',
              process.launched === null
                ? 'Unknown'
                : process.launched
                  ? 'Yes'
                  : 'No',
            ],
            [
              'Process started',
              'startedAt' in process
                ? process.startedAt
                : undefined,
            ],
            [
              'Process exited',
              'exitedAt' in process
                ? process.exitedAt
                : undefined,
            ],
            [
              'Exit code',
              'exitCode' in process
                ? process.exitCode
                : undefined,
            ],
            [
              'Termination signal',
              'terminationSignal' in process
                ? process.terminationSignal
                : undefined,
            ],
            [
              'Wall time (ms)',
              resourceUsage.wallTimeMs,
            ],
            [
              'CPU time (ms)',
              resourceUsage.cpuTimeMs,
            ],
            [
              'Peak memory (bytes)',
              resourceUsage.peakMemoryBytes,
            ],
            [
              'Peak writable storage (bytes)',
              resourceUsage.peakWritableBytes,
            ],
          ]}
        />
      </section>

      <section className="rs-result-section">
        <h3>
          Output collection
        </h3>

        <Details
          items={[
            [
              'Collection status',
              evidenceStatus(output),
            ],
            [
              'stdout captured (bytes)',
              output.stdout.capturedBytes,
            ],
            [
              'stdout discarded (bytes)',
              output.stdout.discardedBytes,
            ],
            [
              'stderr captured (bytes)',
              output.stderr.capturedBytes,
            ],
            [
              'stderr discarded (bytes)',
              output.stderr.discardedBytes,
            ],
          ]}
        />

        {(
          output.status === 'PARTIAL' ||
          output.status === 'UNAVAILABLE'
        ) && (
          <div className="rs-evidence-truncation">
            Output collection is incomplete.
            The Output tab may not contain all
            generated process output.
          </div>
        )}
      </section>


      <section className="rs-result-section">
        <h3>
          Structured research results
        </h3>

        <Details
          items={[
            [
              'Collection status',
              evidenceStatus(
                structuredResults,
              ),
            ],
          ]}
        />

        {structuredResults.metrics.length > 0 && (
          <>
            <h4>
              Metrics
            </h4>

            <div className="rs-result-metrics">
              {structuredResults.metrics.map(
                (metric) => (
                  <div
                    key={metric.metricId}
                    className="rs-result-metric"
                  >
                    <div>
                      {metric.name}
                    </div>

                    <strong>
                      {formatExecutionMetricValue(
                        metric.value,
                      )}

                      {' '}

                      {metric.unit}

                      {metric.currency &&
                        metric.currency !== metric.unit
                          ? ' (' + metric.currency + ')'
                          : ''}
                    </strong>

                    {metric.description && (
                      <span className="rs-output-muted">
                        {metric.description}
                      </span>
                    )}

                    <span className="rs-output-muted">
                      Source: {metric.origin}
                    </span>
                  </div>
                ),
              )}
            </div>
          </>
        )}

        {structuredResults.tables.length > 0 && (
          <>
            <h4>
              Table metadata
            </h4>

            {structuredResults.tables.map(
              (table) => (
                <div
                  key={table.tableId}
                  className="rs-result-record"
                >
                  <strong>
                    {table.name}
                  </strong>

                  <Details
                    items={[
                      [
                        'Table ID',
                        table.tableId,
                      ],
                      [
                        'Artifact ID',
                        table.artifactId,
                      ],
                      [
                        'Row count',
                        table.rowCount,
                      ],
                    ]}
                  />

                  {table.columns &&
                    table.columns.length > 0 && (
                      <div className="rs-result-columns">
                        {table.columns.map(
                          (column, index) => (
                            <span
                              key={
                                column.name + ':' + index
                              }
                            >
                              {column.name}
                              {' · '}
                              {column.logicalType}
                            </span>
                          ),
                        )}
                      </div>
                    )}
                </div>
              ),
            )}
          </>
        )}

        {structuredResults.charts.length > 0 && (
          <>
            <h4>
              Chart metadata
            </h4>

            {structuredResults.charts.map(
              (chart) => (
                <div
                  key={chart.chartId}
                  className="rs-result-record"
                >
                  <strong>
                    {chart.name}
                  </strong>

                  <Details
                    items={[
                      [
                        'Chart ID',
                        chart.chartId,
                      ],
                      [
                        'Artifact ID',
                        chart.artifactId,
                      ],
                      [
                        'Description',
                        chart.description,
                      ],
                    ]}
                  />
                </div>
              ),
            )}
          </>
        )}

        {structuredResults.metrics.length === 0 &&
          structuredResults.tables.length === 0 &&
          structuredResults.charts.length === 0 && (
            <div className="rs-output-muted">
              No structured entries were returned.
            </div>
          )}
      </section>

      <section className="rs-result-section">
        <h3>
          Artifacts
        </h3>

        <Details
          items={[
            [
              'Collection status',
              evidenceStatus(artifacts),
            ],
            [
              'Artifact count',
              artifacts.entries.length,
            ],
          ]}
        />

        {artifacts.entries.map(
          (artifact) => (
            <div
              key={artifact.artifactId}
              className="rs-result-record"
            >
              <strong>
                {artifact.displayName}
              </strong>

              <Details
                items={[
                  [
                    'Artifact ID',
                    artifact.artifactId,
                  ],
                  [
                    'Relative path',
                    artifact.relativePath,
                  ],
                  [
                    'Media type',
                    artifact.mediaType,
                  ],
                  [
                    'Size (bytes)',
                    artifact.sizeBytes,
                  ],
                  [
                    'Content digest',
                    artifact.contentDigest,
                  ],
                  [
                    'Created',
                    artifact.createdAt,
                  ],
                ]}
              />
            </div>
          ),
        )}

        {artifacts.entries.length > 0 && (
          <div className="rs-output-muted">
            Artifact metadata is available.
            Content access is not integrated
            into this view.
          </div>
        )}
      </section>

      <section className="rs-result-section">
        <h3>
          Terminal diagnostics
        </h3>

        {result.diagnostics.length === 0
          ? (
              <div className="rs-output-muted">
                No structured terminal diagnostics
                were returned.
              </div>
            )
          : result.diagnostics.map(
              (diagnostic, index) => (
                <div
                  key={
                    diagnostic.diagnosticId + ':' + index
                  }
                  className="rs-evidence-problem"
                  data-severity={diagnostic.severity}
                >
                  <strong>
                    {diagnostic.severity}
                    {' · '}
                    {diagnostic.code}
                  </strong>

                  <pre className="rs-evidence-text">
                    {diagnostic.message}
                  </pre>

                  <span className="rs-output-muted">
                    Origin: {diagnostic.origin}
                  </span>

                  {
                    formatExecutionDiagnosticLocation(
                      diagnostic,
                    ) && (
                      <span className="rs-output-muted">
                        Source:{' '}
                        {
                          formatExecutionDiagnosticLocation(
                            diagnostic,
                          )
                        }
                      </span>
                    )
                  }
                </div>
              ),
            )}
      </section>

      <section className="rs-result-section">
        <h3>
          Reproducibility
        </h3>

        <Details
          items={[
            [
              'Execution mode',
              reproducibility.mode,
            ],
            [
              'Project ID',
              source.projectId,
            ],
            [
              'Revision ID',
              source.revisionId,
            ],
            [
              'Snapshot ID',
              source.snapshotId,
            ],
            [
              'Source archive digest',
              source.archiveDigest,
            ],
            [
              'Entry point file ID',
              source.entryPointFileId,
            ],
            [
              'Entry point path',
              source.entryPointPath,
            ],
            [
              'Environment profile',
              reproducibility.environment.profileId,
            ],
            [
              'Environment ID',
              reproducibility.environment.environmentId,
            ],
            [
              'Environment version',
              reproducibility.environment.version,
            ],
            [
              'Environment digest',
              reproducibility.environment.digest,
            ],
            [
              'Python version',
              reproducibility.environment.pythonVersion,
            ],
            [
              'Resource profile',
              reproducibility.resources.profileId,
            ],
            [
              'Resource policy',
              reproducibility.resources.policyVersion,
            ],
            [
              'Parameter count',
              Object.keys(
                reproducibility.parameters,
              ).length,
            ],
            [
              'Dataset count',
              reproducibility.datasets.length,
            ],
          ]}
        />

        <details className="rs-result-limits">
          <summary>
            Configured resource limits
          </summary>

          <Details
            items={
              Object.entries(
                reproducibility.resources.limits,
              ).map(
                ([name, value]): Detail => [
                  name,
                  String(value),
                ],
              )
            }
          />
        </details>
      </section>
        </div>
      </details>
    </div>
  )
}

export function ExecutionResultPanel({
  target, active = true,
}: {
  target: ExecutionResultTarget | null
  active?: boolean
}) {
  const [controller] = useState(
    () => createExecutionResultController(
      researchExecutionApi,
    ),
  )

  const state = useSyncExternalStore(
    controller.subscribe,
    controller.getSnapshot,
    controller.getSnapshot,
  )

  useEffect(() => {
    void controller.load(target)

    return () => {
      controller.clear()
    }
  }, [controller, target])

  if (!target) {
    return (
      <div className="rs-execution-empty">
        <strong>
          No verified terminal result
        </strong>

        <span>
          Result evidence becomes available after
          execution settlement has been verified.
        </span>
      </div>
    )
  }

  if (
    state.phase === 'idle' ||
    !sameExecutionResultTarget(
      state.target,
      target,
    ) ||
    state.phase === 'loading'
  ) {
    return (
      <div
        className="rs-execution-empty"
        role="status"
      >
        Retrieving execution result evidence...
      </div>
    )
  }

if (state.phase === 'ready') {
  return (
    <>
      {
        target.verification ===
          'history-metadata' && (
          <div className="rs-output-muted">
            Historical result matched against the
            recorded execution identity, revision
            and entry point. The archive digest
            is reported by the result itself.
          </div>
        )
      }

      <ResultEvidence
        result={state.result}
        active={active}
      />
    </>
  )
}

  const message =
    state.phase === 'not-ready'
      ? 'The server reports that the result is not ready.'
      : state.reason === 'timeout'
        ? 'The result request timed out.'
        : state.reason === 'inconsistent-result'
          ? 'Result evidence does not match the verified execution and committed source.'
          : 'Unable to retrieve validated result evidence.'

  return (
    <div className="rs-execution-empty">
      <strong>
        Result evidence unavailable
      </strong>

      <span role="status">
        {message}
      </span>

      <span>
        Execution settlement is unchanged.
      </span>

      <div>
        <button
          type="button"
          className="rs-evidence-button"
          onClick={() => {
            void controller.retry(target)
          }}
        >
          Retry result retrieval
        </button>
      </div>
    </div>
  )
}
