import { useEffect, useRef, useState } from "react";

import type {
  Dispatch,
  DragEvent,
  FormEvent,
  MouseEvent,
  SetStateAction,
} from "react";
import { confirmResearchAction } from "../feedback/researchDialogs";

import {
  ChevronDown,
  ChevronRight,
  FileCode2,
  FilePlus2,
  FileText,
  Folder,
  FolderOpen,
  FolderPlus,
  Upload,
  Download,
} from "lucide-react";

import { getChildren, getNodePath, getSubtreeIds } from "../../types/workspace";

import { validateWorkspaceMove } from "../../types/workspaceMoves";

import { isRunnablePythonFile } from "../../types/executionActions";
import type { NodeKind, WorkspaceNode } from "../../types/workspace";

import type { ResearchWorkspace } from "../../hooks/useResearchWorkspace";

import "./workspace-explorer.css";
import { prepareNativeWorkspaceFile } from "../../types/nativeWorkspaceFiles";
import { downloadResearchBlob } from "../../types/researchDownload";
import { researchApi } from "../../api/researchApi";
import { decodeServerWorkspaceNodes } from "../../api/researchWorkspaceAdapter";
import "./workspace-drag-drop.css";

type Props = {
  projectName: string;
  serverProjectId?: string;
  runRefreshNotice?: string;
  workspace: ResearchWorkspace;
  activeFileId: string | null;
  expanded: Set<string>;
  setExpanded: Dispatch<SetStateAction<Set<string>>>;
  rootExpanded: boolean;
  setRootExpanded: Dispatch<SetStateAction<boolean>>;
  onOpen: (id: string) => void;
  onDelete: (id: string) => void;
  onRunFile: (id: string) => void;
  onCreateRunConfiguration: (id: string) => void;
  onEditRunConfigurations: () => void;
};

type Draft =
  | {
      mode: "create";
      kind: NodeKind;
      parentId: string | null;
    }
  | {
      mode: "rename";
      id: string;
    };

type ContextMenu = {
  id: string | null;
  x: number;
  y: number;
};

type DropTarget = {
  parentId: string | null;
};

export function WorkspaceFileIcon({ name }: { name: string }) {
  return name.toLowerCase().endsWith(".py") ? (
    <FileCode2 size={16} className="rs-python-icon" />
  ) : (
    <FileText size={16} className="rs-document-icon" />
  );
}

export function WorkspaceExplorer({
  projectName,
  serverProjectId,
  runRefreshNotice,
  workspace,
  activeFileId,
  expanded,
  setExpanded,
  rootExpanded,
  setRootExpanded,
  onOpen,
  onDelete,
  onRunFile,
  onCreateRunConfiguration,
  onEditRunConfigurations,
}: Props) {
  const { nodes } = workspace;

  const [selectedId, setSelectedId] = useState<string | null>(activeFileId);

  const [draft, setDraft] = useState<Draft | null>(null);

  const [name, setName] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const [menu, setMenu] = useState<ContextMenu | null>(null);

  const menuRef = useRef<HTMLDivElement>(null);

  const draftInputRef = useRef<HTMLInputElement>(null);

  const submittingRef = useRef(false);
  const inputRef = useRef<HTMLInputElement>(null);
  const uploadParent = useRef<string | null>(null);
  const mounted = useRef(true);
  const [uploading, setUploading] = useState(false);
  const workspaceRef = useRef(workspace);
  workspaceRef.current = workspace;
  const projectRef = useRef(serverProjectId);
  projectRef.current = serverProjectId;
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);

  function importBytes(name: string, bytes: Uint8Array, parentId: string | null) {
    const current = workspaceRef.current;
    if (!current.importFile) throw new Error("Server-backed workspace required.");
    const input = prepareNativeWorkspaceFile(name, bytes);
    const id = current.importFile(parentId, input.name, input.content, input.binary);
    setRootExpanded(true);
    if (parentId) setExpanded(old => new Set([...old, parentId]));
    setNotice(input.name + " imported. Save the project before running.");
    onOpen(id);
  }

  async function uploadFile(file: File) {
    if (uploading) return;
    const parent = uploadParent.current;
    const projectAtStart = serverProjectId;
    const stillCurrent = () => mounted.current && projectRef.current === projectAtStart;
    setUploading(true); setNotice("");
    try {
      if (/\.zip$/i.test(file.name)) {
        if (!serverProjectId || !workspaceRef.current.importTree) throw new Error("Server-backed workspace required.");
        if (file.size > 8 * 1024 * 1024) throw new Error("Archive exceeds the 8 MiB limit.");
        const response = await researchApi.parseWorkspaceZip(serverProjectId, file);
        if (stillCurrent()) {
          workspaceRef.current.importTree(parent, decodeServerWorkspaceNodes(response));
          setRootExpanded(true);
          if (parent) setExpanded(old => new Set([...old, parent]));
          setNotice("ZIP imported. Save the project to persist the imported files.");
        }
        return;
      }
      if (file.size > 2 * 1024 * 1024) throw new Error("File exceeds the 2 MiB import limit.");
      const bytes = new Uint8Array(await file.arrayBuffer());
      if (stillCurrent()) importBytes(file.name, bytes, parent);
    } catch (reason) {
      if (stillCurrent()) setNotice(reason instanceof Error ? reason.message : "Import failed.");
    } finally {
      if (mounted.current) setUploading(false);
    }
  }

  // Preserve folder expansion and reveal parents of newly registered files.
  const previousNodes = useRef(nodes);
  useEffect(() => {
    const previousIds = new Set(previousNodes.current.map(node => node.id));
    previousNodes.current = nodes;
    const added = nodes.filter(node => !previousIds.has(node.id));
    if (!added.length) return;
    const byId = new Map(nodes.map(node => [node.id, node]));
    const parents = new Set<string>();
    for (const node of added) {
      let parent = node.parentId;
      while (parent && !parents.has(parent)) {
        parents.add(parent);
        parent = byId.get(parent)?.parentId ?? null;
      }
    }
    if (parents.size) setExpanded(old => new Set([...old, ...parents]));
    setRootExpanded(true);
  }, [nodes, setExpanded, setRootExpanded]);

  // Explorer drag-and-drop state

  const dragSourceRef = useRef<string | null>(null);

  const [draggedNodeId, setDraggedNodeId] = useState<string | null>(null);

  const [dropTarget, setDropTarget] = useState<DropTarget | null>(null);

  // Focus filename inputs once when opened.

  useEffect(() => {
    if (!draft) return;

    const input = draftInputRef.current;

    if (!input) return;

    input.focus();

    if (draft.mode === "rename") {
      input.select();
    }
  }, [draft]);

  // Synchronize selection with the active editor.

  useEffect(() => {
    setSelectedId(activeFileId);
  }, [activeFileId]);

  // Context menu lifecycle.

  useEffect(() => {
    if (!menu) return;

    menuRef.current?.querySelector("button")?.focus();

    function outside(event: PointerEvent) {
      if (
        event.target instanceof Node &&
        !menuRef.current?.contains(event.target)
      ) {
        setMenu(null);
      }
    }

    function escape(event: KeyboardEvent) {
      if (event.key === "Escape") {
        setMenu(null);
      }
    }

    window.addEventListener("pointerdown", outside);

    window.addEventListener("keydown", escape);

    return () => {
      window.removeEventListener("pointerdown", outside);

      window.removeEventListener("keydown", escape);
    };
  }, [menu]);

  // Folder expansion.

  function expandFolder(id: string) {
    setExpanded((previous) => {
      const next = new Set(previous);
      next.add(id);
      return next;
    });
  }

  function toggleFolder(id: string) {
    setExpanded((previous) => {
      const next = new Set(previous);

      if (next.has(id)) {
        next.delete(id);
      } else {
        next.add(id);
      }

      return next;
    });
  }

  function selectedParent(): string | null {
    const selected = nodes.find((node) => node.id === selectedId);

    if (!selected) return null;

    return selected.kind === "folder" ? selected.id : selected.parentId;
  }

  // Create and rename operations.

  function beginCreate(kind: NodeKind, parentId: string | null) {
    setMenu(null);
    setNotice("");
    setError("");

    submittingRef.current = false;

    setName("");
    setRootExpanded(true);

    if (parentId) {
      expandFolder(parentId);
    }

    setDraft({
      mode: "create",
      kind,
      parentId,
    });
  }

  function beginRename(node: WorkspaceNode) {
    setMenu(null);
    setNotice("");
    setError("");

    submittingRef.current = false;

    setName(node.name);

    setDraft({
      mode: "rename",
      id: node.id,
    });
  }

  function cancelDraft() {
    submittingRef.current = false;

    setDraft(null);
    setName("");
    setError("");
  }

  function submitDraft(event: FormEvent) {
    event.preventDefault();
    event.stopPropagation();

    if (!draft || submittingRef.current) {
      return;
    }

    const cleanName = name.trim();

    if (!cleanName) {
      setError("A name is required.");
      return;
    }

    submittingRef.current = true;

    try {
      if (draft.mode === "create") {
        const id = workspace.create(draft.kind, draft.parentId, cleanName);

        setSelectedId(id);

        if (draft.kind === "file") {
          onOpen(id);
        } else {
          expandFolder(id);
        }
      } else {
        workspace.rename(draft.id, cleanName);
      }

      setDraft(null);
      setName("");
      setError("");
      setNotice("");
    } catch (exception) {
      submittingRef.current = false;

      setError(
        exception instanceof Error
          ? exception.message
          : "Workspace operation failed.",
      );
    }
  }

  // Open files and folders.

  function openNode(node: WorkspaceNode) {
    setSelectedId(node.id);

    if (node.kind === "folder") {
      toggleFolder(node.id);
    } else {
      onOpen(node.id);
    }
  }

  // Delete files and folders.

  async function deleteNode(node: WorkspaceNode) {
    setMenu(null);

    const message =
      node.kind === "folder"
        ? `Delete "${node.name}" and all its contents?`
        : `Delete "${node.name}"?`;

    const confirmed = await confirmResearchAction({
      title: node.kind === "folder" ? "Delete folder?" : "Delete file?",

      message,

      detail:
        node.kind === "folder"
          ? "The folder and all its contents will be permanently removed from this workspace."
          : "This file will be removed from the workspace and closed in every editor group.",

      confirmLabel: node.kind === "folder" ? "Delete folder" : "Delete file",

      destructive: true,
    });

    if (!confirmed) return;
    const ids = getSubtreeIds(nodes, node.id);

    if (selectedId && ids.has(selectedId)) {
      setSelectedId(null);
    }

    cancelDraft();
    onDelete(node.id);

    setNotice(`${node.name} deleted.`);
  }

  // Duplicate files.

  function duplicateNode(node: WorkspaceNode) {
    setMenu(null);

    try {
      const id = workspace.duplicate(node.id);

      setSelectedId(id);
      onOpen(id);
      setNotice("");
    } catch (exception) {
      setNotice(
        exception instanceof Error
          ? exception.message
          : "Could not duplicate file.",
      );
    }
  }

  // Copy relative paths.

  async function copyPath(node: WorkspaceNode) {
    setMenu(null);

    try {
      const path = getNodePath(nodes, node.id);

      await navigator.clipboard.writeText(path);

      setNotice("Relative path copied.");
    } catch {
      setNotice("Clipboard access is unavailable.");
    }
  }

  // Explorer context menu.

  function showMenu(event: MouseEvent, id: string | null) {
    event.preventDefault();
    event.stopPropagation();

    setSelectedId(id);

    setMenu({
      id,

      x: Math.max(4, Math.min(event.clientX, window.innerWidth - 205)),

      y: Math.max(4, Math.min(event.clientY, window.innerHeight - 220)),
    });
  }

  // ----------------------------------------
  // Explorer drag-and-drop
  // ----------------------------------------

  function clearDrag() {
    dragSourceRef.current = null;

    setDraggedNodeId(null);
    setDropTarget(null);
  }

  function startNodeDrag(
    event: DragEvent<HTMLButtonElement>,
    node: WorkspaceNode,
  ) {
    if (draft) {
      event.preventDefault();
      return;
    }

    event.stopPropagation();

    setMenu(null);
    setNotice("");

    dragSourceRef.current = node.id;

    setDraggedNodeId(node.id);
    setSelectedId(node.id);
    setDropTarget(null);

    event.dataTransfer.effectAllowed = "move";

    event.dataTransfer.setData(
      "application/x-quantdesk-workspace-node",
      node.id,
    );
  }

  // Resolve the drop destination from the
  // actual Explorer element under the mouse.
  //
  // null      = project root
  // undefined = invalid destination
  // string    = destination folder ID

  function resolveDropDestination(
    target: EventTarget | null,
  ): string | null | undefined {
    if (!(target instanceof Element)) {
      return undefined;
    }

    if (
      target.closest(
        ".rs-context-menu, .rs-tree-draft, .rs-explorer-actions, .rs-explorer-heading",
      )
    ) {
      return undefined;
    }

    const row = target.closest<HTMLElement>("[data-node-id]");

    if (row) {
      const destination = nodes.find((node) => node.id === row.dataset.nodeId);

      return destination?.kind === "folder" ? destination.id : undefined;
    }

    // Dropping on the project root or on
    // blank Explorer space moves to the root.

    return null;
  }

  function handleDragOver(event: DragEvent<HTMLDivElement>) {
    const sourceId = dragSourceRef.current;

    // Ignore editor-tab dragging and
    // external operating-system files.

    if (!sourceId) return;

    event.preventDefault();
    event.stopPropagation();

    const destination = resolveDropDestination(event.target);

    if (destination === undefined) {
      event.dataTransfer.dropEffect = "none";
      setDropTarget(null);
      return;
    }

    const source = nodes.find((node) => node.id === sourceId);

    const validationError = validateWorkspaceMove(nodes, sourceId, destination);

    if (validationError || source?.parentId === destination) {
      event.dataTransfer.dropEffect = "none";
      setDropTarget(null);
      return;
    }

    event.dataTransfer.dropEffect = "move";

    setDropTarget((previous) =>
      previous?.parentId === destination ? previous : { parentId: destination },
    );
  }

  function handleDragLeave(event: DragEvent<HTMLDivElement>) {
    const related = event.relatedTarget;

    // Do not clear highlighting when moving
    // between children of the Explorer.

    if (related instanceof Node && event.currentTarget.contains(related)) {
      return;
    }

    setDropTarget(null);
  }

  function handleDrop(event: DragEvent<HTMLDivElement>) {
    const sourceId = dragSourceRef.current;

    if (!sourceId) return;

    event.preventDefault();
    event.stopPropagation();

    const destination = resolveDropDestination(event.target);

    try {
      if (destination === undefined) {
        return;
      }

      const source = nodes.find((node) => node.id === sourceId);

      if (!source) return;

      const moved = workspace.move(sourceId, destination);

      if (!moved) return;

      // Make the moved item visible.

      setRootExpanded(true);

      if (destination !== null) {
        expandFolder(destination);
      }

      setSelectedId(sourceId);

      const destinationPath =
        destination === null
          ? projectName
          : `${projectName}/${getNodePath(nodes, destination)}`;

      setNotice(`Moved ${source.name} to ${destinationPath}.`);

      // Do not call onOpen or change file IDs.
      // Existing editor sessions remain intact.
    } catch (exception) {
      setNotice(
        exception instanceof Error
          ? exception.message
          : "Unable to move the selected item.",
      );
    } finally {
      clearDrag();
    }
  }

  // ----------------------------------------
  // Filename inputs
  // ----------------------------------------

  function renderDraft(depth: number) {
    const placeholder =
      draft?.mode === "create"
        ? draft.kind === "file"
          ? "Enter filename, e.g. strategy.py"
          : "Enter folder name"
        : "Enter new name";

    return (
      <form
        className="rs-tree-draft"
        style={{
          paddingLeft: 12 + depth * 16,
        }}
        onSubmit={submitDraft}
        autoComplete="off"
      >
        <input
          ref={draftInputRef}
          type="text"
          value={name}
          maxLength={120}
          required
          placeholder={placeholder}
          aria-label="File or folder name"
          aria-invalid={Boolean(error)}
          spellCheck={false}
          autoComplete="off"
          autoCorrect="off"
          autoCapitalize="none"
          data-gramm="false"
          data-gramm_editor="false"
          data-enable-grammarly="false"
          onChange={(event) => {
            setName(event.currentTarget.value);
            setError("");
          }}
          onKeyDown={(event) => {
            if (event.nativeEvent.isComposing) {
              return;
            }

            if (event.key === "Escape") {
              event.preventDefault();
              event.stopPropagation();

              cancelDraft();
            }
          }}
        />

        {error && (
          <span className="rs-tree-error" role="alert">
            {error}
          </span>
        )}
      </form>
    );
  }

  // ----------------------------------------
  // Recursive file tree
  // ----------------------------------------

  function renderChildren(parentId: string | null, depth: number) {
    return (
      <>
        {draft?.mode === "create" &&
          draft.parentId === parentId &&
          renderDraft(depth)}

        {getChildren(nodes, parentId).map((node) => {
          const isFolder = node.kind === "folder";

          const isExpanded = expanded.has(node.id);

          const isActive = node.id === activeFileId;

          const isSelected = node.id === selectedId;

          const isDragging = draggedNodeId === node.id;

          const isDropTarget = isFolder && dropTarget?.parentId === node.id;

          return (
            <div key={node.id}>
              {draft?.mode === "rename" && draft.id === node.id ? (
                renderDraft(depth)
              ) : (
                <button
                  type="button"
                  draggable={!draft}
                  className={[
                    "rs-tree-row",

                    isSelected ? "rs-tree-selected" : "",

                    isActive ? "rs-tree-active" : "",

                    isDragging ? "rs-tree-dragging" : "",

                    isDropTarget ? "rs-tree-drop-target" : "",
                  ].join(" ")}
                  style={{
                    paddingLeft: 12 + depth * 16,
                  }}
                  data-node-id={node.id}
                  title={getNodePath(nodes, node.id)}
                  aria-expanded={isFolder ? isExpanded : undefined}
                  aria-current={isActive ? "true" : undefined}
                  onDragStart={(event) => startNodeDrag(event, node)}
                  onDragEnd={clearDrag}
                  onClick={() => openNode(node)}
                  onContextMenu={(event) => showMenu(event, node.id)}
                  onKeyDown={(event) => {
                    if (event.nativeEvent.isComposing) {
                      return;
                    }

                    if (event.key === "F2") {
                      event.preventDefault();
                      event.stopPropagation();

                      if (!event.repeat) {
                        beginRename(node);
                      }

                      return;
                    }

                    if (event.key === "Delete") {
                      event.preventDefault();
                      event.stopPropagation();

                      if (!event.repeat) {
                        deleteNode(node);
                      }
                    }
                  }}
                >
                  {isFolder ? (
                    <>
                      {isExpanded ? (
                        <ChevronDown size={14} />
                      ) : (
                        <ChevronRight size={14} />
                      )}

                      {isExpanded ? (
                        <FolderOpen size={16} />
                      ) : (
                        <Folder size={16} />
                      )}
                    </>
                  ) : (
                    <>
                      <span className="rs-tree-indent" />

                      <WorkspaceFileIcon name={node.name} />
                    </>
                  )}

                  <span className="rs-tree-name" translate="no">
                    {node.name}
                  </span>

                  {workspace.dirtyIds.has(node.id) && (
                    <span className="rs-tree-dirty" title="Unsaved changes" />
                  )}
                </button>
              )}

              {isFolder && isExpanded && renderChildren(node.id, depth + 1)}
            </div>
          );
        })}
      </>
    );
  }

  const menuNode = menu ? nodes.find((node) => node.id === menu.id) : undefined;

  const rootIsDropTarget = dropTarget !== null && dropTarget.parentId === null;

  return (
    <div
      className={[
        "rs-workspace-explorer",

        draggedNodeId ? "rs-explorer-drag-active" : "",
      ].join(" ")}
      data-gramm="false"
      data-gramm_editor="false"
      data-enable-grammarly="false"
      onDragOver={handleDragOver}
      onDragLeave={handleDragLeave}
      onDrop={handleDrop}
      onDragEnd={clearDrag}
      onContextMenu={(event) => {
        const target = event.target;

        if (!(target instanceof Element)) {
          return;
        }

        const insideInteractive =
          target.closest(".rs-tree-row") ||
          target.closest(".rs-tree-root") ||
          target.closest(".rs-context-menu") ||
          target.closest(".rs-tree-draft") ||
          target.closest(".rs-explorer-actions");

        if (insideInteractive) {
          return;
        }

        showMenu(event, null);
      }}
    >
      {/* Explorer heading */}

      <div className="rs-explorer-heading">
        <span>Explorer</span>

        <div className="rs-explorer-actions">
          {serverProjectId && workspace.importFile && <>
            <input type="file" hidden ref={inputRef} accept=".csv,.parquet,.pqt,.py,.json,.txt,.md,.png,.zip,.bin,.npy,.npz"
              onChange={event=>{const file=event.target.files?.[0];event.target.value="";if(file)void uploadFile(file);}}/>
            <button type="button" title="Import file into selected folder" aria-label="Import file"
              disabled={uploading} onClick={()=>{uploadParent.current=selectedParent();inputRef.current?.click();}}>
              <Upload size={17}/>
            </button>
            <button type="button" title="Download saved project ZIP" aria-label="Download project ZIP"
              disabled={uploading} onClick={async () => {
                try {
                  if (workspaceRef.current.hasPendingChanges?.()) {
                    setNotice("Save the workspace before downloading its server revision.");
                    return;
                  }
                  const blob = await researchApi.downloadWorkspaceZip(serverProjectId);
                  if (mounted.current && projectRef.current === serverProjectId) downloadResearchBlob(blob, projectName + ".zip");
                } catch (reason) { if (mounted.current) setNotice(reason instanceof Error ? reason.message : "Download failed."); }
              }}><Download size={17}/></button>
          </>}

          <button
            type="button"
            title="New file"
            aria-label="New file"
            onClick={() => beginCreate("file", selectedParent())}
          >
            <FilePlus2 size={17} />
          </button>

          <button
            type="button"
            title="New folder"
            aria-label="New folder"
            onClick={() => beginCreate("folder", selectedParent())}
          >
            <FolderPlus size={17} />
          </button>
        </div>
      </div>

      {/* Project root: also a drop destination */}

      <button
        type="button"
        className={[
          "rs-tree-root",

          rootIsDropTarget ? "rs-tree-drop-target" : "",
        ].join(" ")}
        aria-expanded={rootExpanded}
        onClick={() => {
          setSelectedId(null);

          setRootExpanded((previous) => !previous);
        }}
        onContextMenu={(event) => showMenu(event, null)}
      >
        {rootExpanded ? <ChevronDown size={15} /> : <ChevronRight size={15} />}

        <FolderOpen size={16} />

        <span translate="no">{projectName}</span>
      </button>

      {/* Workspace tree */}

      {rootExpanded && (
        <div className="rs-tree-content">{renderChildren(null, 0)}</div>
      )}

      {runRefreshNotice && <div className="rs-tree-notice" role="status">{runRefreshNotice}</div>}

      {/* Operation feedback */}

      {notice && (
        <div className="rs-tree-notice" role="status">
          {notice}
        </div>
      )}

      {/* Explorer context menu */}

      {menu && (
        <div
          ref={menuRef}
          className="rs-context-menu"
          role="group"
          aria-label="Workspace actions"
          style={{
            left: menu.x,
            top: menu.y,
          }}
          onContextMenu={(event) => event.preventDefault()}
        >
          {(!menuNode || menuNode.kind === "folder") && (
            <>
              <button
                type="button"
                onClick={() => beginCreate("file", menuNode?.id ?? null)}
              >
                New file
              </button>

              <button
                type="button"
                onClick={() => beginCreate("folder", menuNode?.id ?? null)}
              >
                New folder
              </button>
            </>
          )}

          {menuNode && (
            <>
              {menuNode.kind === "file" && (
                <button
                  type="button"
                  onClick={() => {
                    onOpen(menuNode.id);
                    setMenu(null);
                  }}
                >
                  Open file
                </button>
              )}

              {isRunnablePythonFile(menuNode) && (
                <button
                  type="button"
                  title="Run committed Python file"
                  onClick={() => {
                    setMenu(null);
                    onRunFile(menuNode.id);
                  }}
                >
                  Run Python File
                </button>
              )}

              {isRunnablePythonFile(menuNode) && (
                <>
                  <button
                    type="button"
                    onClick={() => {
                      setMenu(null);
                      onCreateRunConfiguration(menuNode.id);
                    }}
                  >
                    Create Run Configuration
                  </button>

                  <button
                    type="button"
                    onClick={() => {
                      setMenu(null);
                      onEditRunConfigurations();
                    }}
                  >
                    Edit Run Configurations...
                  </button>
                </>
              )}

              <button type="button" onClick={() => beginRename(menuNode)}>
                Rename
                <span>F2</span>
              </button>

              {menuNode.kind === "file" && (
                <button type="button" onClick={() => duplicateNode(menuNode)}>
                  Duplicate
                </button>
              )}

              <button type="button" onClick={() => void copyPath(menuNode)}>
                Copy relative path
              </button>

              <div className="rs-context-divider" />

              <button
                type="button"
                className="rs-context-delete"
                onClick={() => deleteNode(menuNode)}
              >
                Delete
                <span>Del</span>
              </button>
            </>
          )}
        </div>
      )}
    </div>
  );
}
