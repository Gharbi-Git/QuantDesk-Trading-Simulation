// Test-only projections; full nested validation is the independent Python schema validator.
declare function require(id: string): any;
declare const process: { argv: string[] };
type Json = null | boolean | number | string | Json[] | { [key: string]: Json };
type JsonObject = { [key: string]: Json };
type WireCase = { name: string; schema: string; payload: string };

interface ArtifactAvailabilityMessage {
  contractVersion: "1.0";
  executionId: string;
  artifactId: string;
  status: "AVAILABLE" | "EXPIRED" | "REVOKED";
  reason?: "CONTENT_EXPIRED" | "CONTENT_REVOKED";
}

interface ErrorMessage {
  contractVersion: "1.0";
  error: JsonObject;
}

interface EventPageMessage {
  contractVersion: "1.0";
  executionId: string;
  events: Json[];
  earliestAvailableSequence: number;
  latestSequence: number;
  nextAfterSequence: number;
  hasMore: boolean;
}

interface EventMessage {
  contractVersion: "1.0";
  executionId: string;
  eventSequence: number;
  occurredAt: string;
  type: "STATE_CHANGED" | "STDOUT" | "STDERR" | "PROGRESS" | "DIAGNOSTIC" | "OUTPUT_TRUNCATED" | "RESULT_AVAILABLE" | "EXECUTION_COMPLETED";
  payload: JsonObject;
}

interface ReceiptMessage {
  contractVersion: "1.0";
  executionId: string;
  state: "QUEUED" | "PREPARING" | "RUNNING" | "STOPPING" | "FINALIZING" | "RECONCILING" | "SUCCEEDED" | "FAILED" | "CANCELLED" | "TIMED_OUT";
  submittedAt: string;
}

interface ResultMessage {
  contractVersion: "1.0";
  executionId: string;
  resultId: string;
  state: "SUCCEEDED" | "FAILED" | "CANCELLED" | "TIMED_OUT";
  submittedAt: string;
  completedAt: string;
  process: JsonObject;
  output: JsonObject;
  diagnostics: Json[];
  structuredResults: JsonObject;
  artifacts: JsonObject;
  resourceUsage: JsonObject;
  reproducibility: JsonObject;
  stopReason?: "USER_CANCELLED" | "DEADLINE_EXCEEDED" | "RESOURCE_LIMIT" | "POLICY_REVOKED" | "INFRASTRUCTURE_FAILURE";
  error?: JsonObject;
}

interface StatusMessage {
  contractVersion: "1.0";
  executionId: string;
  state: "QUEUED" | "PREPARING" | "RUNNING" | "STOPPING" | "FINALIZING" | "RECONCILING" | "SUCCEEDED" | "FAILED" | "CANCELLED" | "TIMED_OUT";
  stateRevision: number;
  submittedAt: string;
  stateChangedAt: string;
  latestEventSequence: number;
  startedAt?: string;
  completedAt?: string;
  stopReason?: "USER_CANCELLED" | "DEADLINE_EXCEEDED" | "RESOURCE_LIMIT" | "POLICY_REVOKED" | "INFRASTRUCTURE_FAILURE";
  stopRequestedAt?: string;
  resultId?: string;
  error?: JsonObject;
}

interface SubmissionMessage {
  contractVersion: "1.0";
  projectId: string;
  expectedRevision: string;
  entryPointFileId: string;
  mode: "SCRIPT" | "RESEARCH" | "MODEL" | "BACKTEST" | "SIMULATION";
  environmentProfileId?: string;
  resourceProfileId?: string;
  parameters?: JsonObject;
  datasets?: Json[];
}

interface ClaimRequestMessage {
  contractVersion: "1.0";
  claimId: string;
  workerId: string;
  capabilities: Json[];
}

interface ClaimResponseMessage {
  contractVersion: "1.0";
  claimId: string;
  serverTime: string;
  disposition: "NO_JOB" | "CLAIMED";
  job?: JsonObject;
}

interface JobMessage {
  contractVersion: "1.0";
  executionId: string;
  ownerId: string;
  attemptId: string;
  workerId: string;
  fenceGeneration: number;
  dispatchedAt: string;
  leaseExpiresAt: string;
  preparationDeadlineAt: string;
  executionDeadlineAt: string;
  specification: JsonObject;
}

interface LeaseRequestMessage {
  contractVersion: "1.0";
  executionId: string;
  attemptId: string;
  fenceGeneration: number;
  renewalId: string;
}

interface LeaseResponseMessage {
  contractVersion: "1.0";
  executionId: string;
  attemptId: string;
  fenceGeneration: number;
  renewalId: string;
  serverTime: string;
  leaseExpiresAt: string;
  authority: "RUN_ALLOWED" | "FINALIZE_ONLY" | "STOP_ONLY";
  stopDirective?: JsonObject;
  finalizationDeadlineAt?: string;
}

interface RecoveryEvidenceMessage {
  contractVersion: "1.0";
  recoveryId: string;
  executionId: string;
  originalAttemptId: string;
  originalFenceGeneration: number;
  cleanupEvidence: JsonObject;
}

interface ReportReceiptMessage {
  contractVersion: "1.0";
  executionId: string;
  attemptId: string;
  fenceGeneration: number;
  reportId: string;
  reportSequence: number;
  acceptedAt: string;
  disposition: "ACCEPTED" | "TERMINAL_COMMITTED";
  resultId?: string;
}

interface SpecificationMessage {
  mode: "SCRIPT" | "RESEARCH" | "MODEL" | "BACKTEST" | "SIMULATION";
  source: JsonObject;
  environment: JsonObject;
  resources: JsonObject;
  parameters: JsonObject;
  datasets: Json[];
  requiredCapabilities: Json[];
}

interface StopAckMessage {
  contractVersion: "1.0";
  executionId: string;
  attemptId: string;
  fenceGeneration: number;
  directiveStateRevision: number;
  acknowledgedAt: string;
}

interface UserResultsMessage {
  metrics?: Json[];
  tables?: Json[];
  charts?: Json[];
}

interface WorkerErrorMessage {
  contractVersion: "1.0";
  error: JsonObject;
}

interface WorkerReportMessage {
  contractVersion: "1.0";
  executionId: string;
  attemptId: string;
  fenceGeneration: number;
  reportId: string;
  reportSequence: number;
  observedAt?: string;
  type: "PROCESS_STARTED" | "PROCESS_EXITED" | "STOP_OBSERVED" | "STDOUT" | "STDERR" | "PROGRESS" | "DIAGNOSTIC" | "OUTPUT_TRUNCATED" | "FINALIZATION_OBSERVED" | "TERMINAL_PROPOSAL";
  payload: JsonObject;
}

interface Envelopes {
  "artifact-availability": ArtifactAvailabilityMessage;
  "error": ErrorMessage;
  "event-page": EventPageMessage;
  "event": EventMessage;
  "receipt": ReceiptMessage;
  "result": ResultMessage;
  "status": StatusMessage;
  "submission": SubmissionMessage;
  "claim-request": ClaimRequestMessage;
  "claim-response": ClaimResponseMessage;
  "job": JobMessage;
  "lease-request": LeaseRequestMessage;
  "lease-response": LeaseResponseMessage;
  "recovery-evidence": RecoveryEvidenceMessage;
  "report-receipt": ReportReceiptMessage;
  "specification": SpecificationMessage;
  "stop-ack": StopAckMessage;
  "user-results": UserResultsMessage;
  "worker-error": WorkerErrorMessage;
  "worker-report": WorkerReportMessage;
}
type Field = { kind: string; required: boolean; values?: readonly string[] };
const shapes: Record<keyof Envelopes, Record<string, Field>> = {
  "artifact-availability": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    artifactId: {"kind": "string", "required": true},
    status: {"kind": "string", "required": true, "values": ["AVAILABLE", "EXPIRED", "REVOKED"]},
    reason: {"kind": "string", "required": false, "values": ["CONTENT_EXPIRED", "CONTENT_REVOKED"]},
  },
  "error": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    error: {"kind": "object", "required": true},
  },
  "event-page": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    events: {"kind": "array", "required": true},
    earliestAvailableSequence: {"kind": "integer", "required": true},
    latestSequence: {"kind": "integer", "required": true},
    nextAfterSequence: {"kind": "integer", "required": true},
    hasMore: {"kind": "boolean", "required": true},
  },
  "event": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    eventSequence: {"kind": "integer", "required": true},
    occurredAt: {"kind": "string", "required": true},
    type: {"kind": "string", "required": true, "values": ["STATE_CHANGED", "STDOUT", "STDERR", "PROGRESS", "DIAGNOSTIC", "OUTPUT_TRUNCATED", "RESULT_AVAILABLE", "EXECUTION_COMPLETED"]},
    payload: {"kind": "object", "required": true},
  },
  "receipt": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    state: {"kind": "string", "required": true, "values": ["QUEUED", "PREPARING", "RUNNING", "STOPPING", "FINALIZING", "RECONCILING", "SUCCEEDED", "FAILED", "CANCELLED", "TIMED_OUT"]},
    submittedAt: {"kind": "string", "required": true},
  },
  "result": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    resultId: {"kind": "string", "required": true},
    state: {"kind": "string", "required": true, "values": ["SUCCEEDED", "FAILED", "CANCELLED", "TIMED_OUT"]},
    submittedAt: {"kind": "string", "required": true},
    completedAt: {"kind": "string", "required": true},
    process: {"kind": "object", "required": true},
    output: {"kind": "object", "required": true},
    diagnostics: {"kind": "array", "required": true},
    structuredResults: {"kind": "object", "required": true},
    artifacts: {"kind": "object", "required": true},
    resourceUsage: {"kind": "object", "required": true},
    reproducibility: {"kind": "object", "required": true},
    stopReason: {"kind": "string", "required": false, "values": ["USER_CANCELLED", "DEADLINE_EXCEEDED", "RESOURCE_LIMIT", "POLICY_REVOKED", "INFRASTRUCTURE_FAILURE"]},
    error: {"kind": "object", "required": false},
  },
  "status": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    state: {"kind": "string", "required": true, "values": ["QUEUED", "PREPARING", "RUNNING", "STOPPING", "FINALIZING", "RECONCILING", "SUCCEEDED", "FAILED", "CANCELLED", "TIMED_OUT"]},
    stateRevision: {"kind": "integer", "required": true},
    submittedAt: {"kind": "string", "required": true},
    stateChangedAt: {"kind": "string", "required": true},
    latestEventSequence: {"kind": "integer", "required": true},
    startedAt: {"kind": "string", "required": false},
    completedAt: {"kind": "string", "required": false},
    stopReason: {"kind": "string", "required": false, "values": ["USER_CANCELLED", "DEADLINE_EXCEEDED", "RESOURCE_LIMIT", "POLICY_REVOKED", "INFRASTRUCTURE_FAILURE"]},
    stopRequestedAt: {"kind": "string", "required": false},
    resultId: {"kind": "string", "required": false},
    error: {"kind": "object", "required": false},
  },
  "submission": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    projectId: {"kind": "string", "required": true},
    expectedRevision: {"kind": "string", "required": true},
    entryPointFileId: {"kind": "string", "required": true},
    mode: {"kind": "string", "required": true, "values": ["SCRIPT", "RESEARCH", "MODEL", "BACKTEST", "SIMULATION"]},
    environmentProfileId: {"kind": "string", "required": false},
    resourceProfileId: {"kind": "string", "required": false},
    parameters: {"kind": "object", "required": false},
    datasets: {"kind": "array", "required": false},
  },
  "claim-request": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    claimId: {"kind": "string", "required": true},
    workerId: {"kind": "string", "required": true},
    capabilities: {"kind": "array", "required": true},
  },
  "claim-response": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    claimId: {"kind": "string", "required": true},
    serverTime: {"kind": "string", "required": true},
    disposition: {"kind": "string", "required": true, "values": ["NO_JOB", "CLAIMED"]},
    job: {"kind": "object", "required": false},
  },
  "job": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    ownerId: {"kind": "string", "required": true},
    attemptId: {"kind": "string", "required": true},
    workerId: {"kind": "string", "required": true},
    fenceGeneration: {"kind": "integer", "required": true},
    dispatchedAt: {"kind": "string", "required": true},
    leaseExpiresAt: {"kind": "string", "required": true},
    preparationDeadlineAt: {"kind": "string", "required": true},
    executionDeadlineAt: {"kind": "string", "required": true},
    specification: {"kind": "object", "required": true},
  },
  "lease-request": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    attemptId: {"kind": "string", "required": true},
    fenceGeneration: {"kind": "integer", "required": true},
    renewalId: {"kind": "string", "required": true},
  },
  "lease-response": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    attemptId: {"kind": "string", "required": true},
    fenceGeneration: {"kind": "integer", "required": true},
    renewalId: {"kind": "string", "required": true},
    serverTime: {"kind": "string", "required": true},
    leaseExpiresAt: {"kind": "string", "required": true},
    authority: {"kind": "string", "required": true, "values": ["RUN_ALLOWED", "FINALIZE_ONLY", "STOP_ONLY"]},
    stopDirective: {"kind": "object", "required": false},
    finalizationDeadlineAt: {"kind": "string", "required": false},
  },
  "recovery-evidence": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    recoveryId: {"kind": "string", "required": true},
    executionId: {"kind": "string", "required": true},
    originalAttemptId: {"kind": "string", "required": true},
    originalFenceGeneration: {"kind": "integer", "required": true},
    cleanupEvidence: {"kind": "object", "required": true},
  },
  "report-receipt": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    attemptId: {"kind": "string", "required": true},
    fenceGeneration: {"kind": "integer", "required": true},
    reportId: {"kind": "string", "required": true},
    reportSequence: {"kind": "integer", "required": true},
    acceptedAt: {"kind": "string", "required": true},
    disposition: {"kind": "string", "required": true, "values": ["ACCEPTED", "TERMINAL_COMMITTED"]},
    resultId: {"kind": "string", "required": false},
  },
  "specification": {
    mode: {"kind": "string", "required": true, "values": ["SCRIPT", "RESEARCH", "MODEL", "BACKTEST", "SIMULATION"]},
    source: {"kind": "object", "required": true},
    environment: {"kind": "object", "required": true},
    resources: {"kind": "object", "required": true},
    parameters: {"kind": "object", "required": true},
    datasets: {"kind": "array", "required": true},
    requiredCapabilities: {"kind": "array", "required": true},
  },
  "stop-ack": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    attemptId: {"kind": "string", "required": true},
    fenceGeneration: {"kind": "integer", "required": true},
    directiveStateRevision: {"kind": "integer", "required": true},
    acknowledgedAt: {"kind": "string", "required": true},
  },
  "user-results": {
    metrics: {"kind": "array", "required": false},
    tables: {"kind": "array", "required": false},
    charts: {"kind": "array", "required": false},
  },
  "worker-error": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    error: {"kind": "object", "required": true},
  },
  "worker-report": {
    contractVersion: {"kind": "string", "required": true, "values": ["1.0"]},
    executionId: {"kind": "string", "required": true},
    attemptId: {"kind": "string", "required": true},
    fenceGeneration: {"kind": "integer", "required": true},
    reportId: {"kind": "string", "required": true},
    reportSequence: {"kind": "integer", "required": true},
    observedAt: {"kind": "string", "required": false},
    type: {"kind": "string", "required": true, "values": ["PROCESS_STARTED", "PROCESS_EXITED", "STOP_OBSERVED", "STDOUT", "STDERR", "PROGRESS", "DIAGNOSTIC", "OUTPUT_TRUNCATED", "FINALIZATION_OBSERVED", "TERMINAL_PROPOSAL"]},
    payload: {"kind": "object", "required": true},
  },
};
function decode<K extends keyof Envelopes>(kind: K, text: string): Envelopes[K] {
  const value: unknown = JSON.parse(text);
  if (value === null || typeof value !== "object" || Array.isArray(value)) throw new Error("Invalid envelope");
  const object = value as Record<string, unknown>;
  const fields = shapes[kind];
  if (!fields) throw new Error("Unknown schema");
  for (const key of Object.keys(object)) {
    if (!Object.prototype.hasOwnProperty.call(fields, key)) throw new Error("Unknown property: " + key);
  }
  for (const [key, field] of Object.entries(fields)) {
    if (!Object.prototype.hasOwnProperty.call(object, key)) {
      if (field.required) throw new Error("Missing property: " + key);
      continue;
    }
    const v = object[key];
    const ok = field.kind === "integer" ? typeof v === "number" && Number.isSafeInteger(v)
      : field.kind === "number" ? typeof v === "number" && Number.isFinite(v)
      : field.kind === "array" ? Array.isArray(v)
      : field.kind === "object" ? v !== null && typeof v === "object" && !Array.isArray(v)
      : typeof v === field.kind;
    if (!ok || (field.values && !field.values.includes(v as string))) throw new Error("Invalid property: " + key);
  }
  return value as Envelopes[K];
}
const fs = require("node:fs");
const [input, output] = process.argv.slice(2);
if (!input || !output) throw new Error("Expected input and output paths");
const cases: WireCase[] = JSON.parse(fs.readFileSync(input, "utf8"));
const result = cases.map(c => {
  if (!Object.prototype.hasOwnProperty.call(shapes, c.schema)) throw new Error("Unknown message: " + c.schema);
  return { ...c, payload: JSON.stringify(decode(c.schema as keyof Envelopes, c.payload)) };
});
fs.writeFileSync(output, JSON.stringify(result), "utf8");
