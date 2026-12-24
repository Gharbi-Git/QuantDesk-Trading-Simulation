// ============================================================
// QuantDesk — Research Studio HTTP Contracts
// ============================================================
//
// These contracts represent the public HTTP interface exposed
// by QuantDesk.Api/Research.
//
// They are intentionally independent of:
//
// - React components
// - Local workspace persistence
// - Entity Framework entities
// - Database representations
// - Quantitative Execution Contract runtime messages
//
// The backend remains authoritative for business validation,
// ownership, authorization and concurrency.
//
// ============================================================


// ============================================================
// 1. Shared HTTP primitives
// ============================================================

export type ResearchGuid = string;

export type ResearchUtcDateTime = string;

export type ResearchJsonPrimitive =
    | string
    | number
    | boolean
    | null;

export type ResearchJsonValue =
    | ResearchJsonPrimitive
    | ResearchJsonObject
    | ResearchJsonValue[];

export interface ResearchJsonObject {
    [key: string]: ResearchJsonValue;
}


// ============================================================
// 2. Research project templates and blueprints
// ============================================================

/**
 * Currently selectable backend blueprints.
 */
export type ResearchBlueprintIdentifier =
    | "blank"
    | "exploratory"
    | "modular"
    | "experiment"
    | "pipeline";

/**
 * Previously supported templates.
 *
 * Existing persisted projects may still reference these
 * templates, but they cannot be selected for new projects.
 */
export type ResearchLegacyTemplateIdentifier =
    | "momentum"
    | "options";

/**
 * Complete set of supported persisted project templates.
 */
export type ResearchProjectTemplateIdentifier =
    | ResearchBlueprintIdentifier
    | ResearchLegacyTemplateIdentifier;

export type ResearchBlueprintComplexity =
    | "unrestricted"
    | "lightweight"
    | "intermediate"
    | "advanced";

export type ResearchWorkspaceNodeKind =
    | "file"
    | "folder";


// ============================================================
// 3. Research project request contracts
// ============================================================

export interface CreateResearchProjectRequest {
    name: string;
    template: ResearchBlueprintIdentifier;
    blueprintVersion?: string | null;
}

export interface RenameResearchProjectRequest {
    name: string;
    expectedVersion: number;
}

/**
 * DELETE query parameters.
 *
 * The expected version is transmitted as a query parameter,
 * not as a JSON request body.
 */
export interface DeleteResearchProjectQuery {
    expectedVersion: number;
}

export interface ResearchProjectListQuery {
    offset?: number;
    limit?: number;
}


// ============================================================
// 4. Research project response contracts
// ============================================================

export interface ResearchProjectResponse {
    id: ResearchGuid;
    name: string;
    template: ResearchProjectTemplateIdentifier;
    currentRevisionId: ResearchGuid | null;
    currentRevisionNumber: number;
    version: number;
    createdAtUtc: ResearchUtcDateTime;
    updatedAtUtc: ResearchUtcDateTime;
    blueprintVersion: string | null;
}

export interface ResearchProjectPageResponse {
    items: ResearchProjectResponse[];
    offset: number;
    limit: number;
    hasMore: boolean;
}


// ============================================================
// 5. Blueprint catalog response contracts
// ============================================================

export interface ResearchBlueprintNodeResponse {
    path: string;
    kind: ResearchWorkspaceNodeKind;
    description: string;
}

export interface ResearchBlueprintResponse {
    identifier: ResearchBlueprintIdentifier;
    version: string;
    displayName: string;
    description: string;
    complexity: ResearchBlueprintComplexity;
    recommendedApplications: string[];
    methodology: string[];
    nodes: ResearchBlueprintNodeResponse[];
    suggestedEntryPoint: string | null;
}

export interface ResearchBlueprintCatalogResponse {
    items: ResearchBlueprintResponse[];
}


// ============================================================
// 6. Workspace node contracts
// ============================================================

/**
 * Workspace node IDs are stable logical identifiers.
 *
 * They must not be confused with file paths or PostgreSQL
 * entity identifiers.
 */
export interface ResearchWorkspaceFileNode {
    id: string;
    parentId: string | null;
    name: string;
    kind: "file" | "binary";
    content: string;
}

export interface ResearchWorkspaceFolderNode {
    id: string;
    parentId: string | null;
    name: string;
    kind: "folder";
    content: null;
}

/**
 * Discriminated union representing valid workspace nodes.
 *
 * A file always contains textual content.
 * A folder always has null content.
 */
export type ResearchWorkspaceNodeResponse =
    | ResearchWorkspaceFileNode
    | ResearchWorkspaceFolderNode;

export interface ResearchWorkspaceContentResponse {
    nodes: ResearchWorkspaceNodeResponse[];
}


// ============================================================
// 7. Workspace revision response contracts
// ============================================================

export interface ResearchWorkspaceRevisionResponse {
    id: ResearchGuid;
    projectId: ResearchGuid;
    revisionNumber: number;
    formatVersion: string;
    archiveDigest: string;
    compressedSizeBytes: number;
    uncompressedSizeBytes: number;
    entryCount: number;
    createdAtUtc: ResearchUtcDateTime;
}

export interface ResearchWorkspaceResponse {
    project: ResearchProjectResponse;
    revision: ResearchWorkspaceRevisionResponse | null;
    workspace: ResearchWorkspaceContentResponse;
}


// ============================================================
// 8. Workspace save request contracts
// ============================================================

export interface ResearchWorkspaceFileNodeRequest {
    id: string;
    parentId: string | null;
    name: string;
    kind: "file" | "binary";
    content: string;
}

export interface ResearchWorkspaceFolderNodeRequest {
    id: string;
    parentId: string | null;
    name: string;
    kind: "folder";
    content: null;
}

export type ResearchWorkspaceNodeRequest =
    | ResearchWorkspaceFileNodeRequest
    | ResearchWorkspaceFolderNodeRequest;

export interface ResearchWorkspaceContentRequest {
    nodes: ResearchWorkspaceNodeRequest[];
}

/**
 * Saves the complete virtual workspace snapshot.
 *
 * expectedRevisionId protects against stale writes.
 *
 * A null expectedRevisionId represents a workspace without
 * an existing saved revision.
 */
export interface SaveResearchWorkspaceRequest {
    expectedRevisionId: ResearchGuid | null;
    workspace: ResearchWorkspaceContentRequest;
}


// ============================================================
// 9. Workspace save response contracts
// ============================================================

export interface ResearchWorkspaceSaveResponse {
    project: ResearchProjectResponse;
    revision: ResearchWorkspaceRevisionResponse;
    createdNewRevision: boolean;
}


// ============================================================
// 10. Workspace revision history contracts
// ============================================================

/**
 * Revision history uses cursor-based pagination.
 *
 * Unlike the project catalog, revision history does not use
 * offset-based pagination.
 */
export interface ResearchWorkspaceHistoryQuery {
    beforeRevisionNumber?: number;
    limit?: number;
}

export interface ResearchWorkspaceHistoryResponse {
    projectId: ResearchGuid;
    currentRevisionId: ResearchGuid | null;
    currentRevisionNumber: number;
    items: ResearchWorkspaceRevisionResponse[];
    limit: number;
    nextBeforeRevisionNumber: number | null;
    hasMore: boolean;
}

export interface HistoricalResearchWorkspaceResponse {
    revision: ResearchWorkspaceRevisionResponse;
    workspace: ResearchWorkspaceContentResponse;
}


// ============================================================
// 11. Run configuration wire representations
// ============================================================

/**
 * These lowercase values belong to the Research HTTP API.
 *
 * They must not be confused with the uppercase execution
 * modes defined by QEC runtime contracts.
 */
export type ResearchExecutionMode =
    | "script"
    | "research"
    | "model"
    | "backtest"
    | "simulation";

export type ResearchRunConfigurationEntryPointStatus =
    | "available"
    | "missing"
    | "not-python-file"
    | "no-saved-workspace";


// ============================================================
// 12. Run configuration request contracts
// ============================================================

export interface CreateResearchRunConfigurationRequest {
    name: string;
    entryPointFileId: string;
    mode: ResearchExecutionMode;
    expectedRevisionId: ResearchGuid;
    environmentProfileId?: string | null;
    resourceProfileId?: string | null;
    parameters?: ResearchJsonObject | null;
}

export interface UpdateResearchRunConfigurationRequest {
    name: string;
    entryPointFileId: string;
    mode: ResearchExecutionMode;
    expectedRevisionId: ResearchGuid;
    expectedVersion: number;
    environmentProfileId?: string | null;
    resourceProfileId?: string | null;

    /**
     * Omitted or null parameters preserve the existing
     * parameter object.
     *
     * An empty object explicitly replaces the existing
     * parameters with an empty object.
     */
    parameters?: ResearchJsonObject | null;
}

/**
 * DELETE query parameters.
 */
export interface DeleteResearchRunConfigurationQuery {
    expectedVersion: number;
}


// ============================================================
// 13. Run configuration response contracts
// ============================================================

export interface ResearchRunConfigurationResponse {
    id: ResearchGuid;
    projectId: ResearchGuid;
    name: string;
    entryPointFileId: string;
    mode: ResearchExecutionMode;
    environmentProfileId: string | null;
    resourceProfileId: string | null;
    parameters: ResearchJsonObject;
    version: number;
    createdAtUtc: ResearchUtcDateTime;
    updatedAtUtc: ResearchUtcDateTime;
}

export interface ResearchRunConfigurationEntryPointResponse {
    status: ResearchRunConfigurationEntryPointStatus;
    path: string | null;
    isAvailable: boolean;
}

/**
 * A configuration together with its current entry-point
 * availability and workspace revision.
 */
export interface ResearchRunConfigurationViewResponse {
    configuration: ResearchRunConfigurationResponse;
    entryPoint: ResearchRunConfigurationEntryPointResponse;
    workspaceRevisionId: ResearchGuid | null;
}

export interface ResearchRunConfigurationListResponse {
    projectId: ResearchGuid;
    currentRevisionId: ResearchGuid | null;
    currentRevisionNumber: number;
    items: ResearchRunConfigurationViewResponse[];
}


// ============================================================
// 14. Dataset attachment wire representations
// ============================================================

export type ResearchDatasetFormat =
    | "csv"
    | "parquet";


// ============================================================
// 15. Dataset attachment request contracts
// ============================================================

export interface CreateResearchDatasetAttachmentRequest {
    datasetId: string;
    datasetVersion: string;
    alias: string;
    format: ResearchDatasetFormat;
}


// ============================================================
// 16. Dataset attachment response contracts
// ============================================================

export interface ResearchDatasetAttachmentResponse {
    id: ResearchGuid;
    projectId: ResearchGuid;
    datasetId: string;
    datasetVersion: string;
    alias: string;
    format: ResearchDatasetFormat;
    logicalFileName: string;
    createdAtUtc: ResearchUtcDateTime;
}

export interface ResearchDatasetAttachmentListResponse {
    projectId: ResearchGuid;
    items: ResearchDatasetAttachmentResponse[];
}


// ============================================================
// 17. Structured HTTP error contract
// ============================================================

/**
 * Application-level errors returned by the Research API.
 *
 * Authentication middleware and unexpected transport failures
 * may return a different response or no JSON body.
 *
 * The HTTP client must therefore not assume that every
 * unsuccessful response conforms to this interface.
 */
export interface ResearchApiErrorResponse {
    code: string;
    error: string;
}