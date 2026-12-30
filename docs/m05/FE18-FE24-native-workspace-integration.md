# FE18–FE24 — Native workspace persistence integration contract

## Status and scope

> **Integration update (2026-12-24):** this document below records the original
> reference design. The first real integration is now in the native archive,
> authenticated project ZIP endpoints, worker archive reader and Explorer.
> See [FE18 native archive and project files](FE18-native-archive-and-project-files.md)
> for the actual scope and acceptance steps. The reference archive wire format
> is not the production v2 contract. FE19/20 and automatic publication are still open.

This bundle is an **additive foundation and executable reference**, not a production
replacement for the deployed FE17 implementation. It neither enables v2 source
archives in the database nor changes live execution or the frontend. The Python
reference proves the intended byte/path/revision semantics; the C# domain model
uses the repository's current portable path and capacity rules. The C# code has
not been compiled here. .NET, Rust, Docker, and the actual pilot database are
unavailable in this workspace.

The existing deployment is not safe to update by changing the workspace mount
from read-only to read-write or by copying a sandbox directory into an existing
revision. Existing v1 archives, cache keys, historical execution identity, and
the authority/fencing model must survive.

## Desired experience

- Run a Python file using a configured project-relative working directory.
- Ordinary Python I/O works: `Path("data").mkdir(exist_ok=True)`, `to_csv`,
  `to_parquet`, `savefig`, `read_csv`, `read_parquet`.
- A successful run publishes the final validated tree with original relative
  paths into a new server revision, if the head is unchanged. Data is real bytes
  in the project archive; there is no .qdb64 companion file or stdout frame.
- The Explorer displays the files in their normal parent directories and users
  can open or download them. A project ZIP includes those paths and bytes.
- Results remain execution evidence; the Explorer owns project file browsing.
- Browser memory is just an editing working copy. PostgreSQL is the durable
  authority; there is no local/IndexedDB persistence or permanent mutable host directory.

## Phase checklist and repository touchpoints

| Phase | Required work | Included in this bundle |
|---|---|---|
| FE18 | Native byte-aware workspace domain, backwards-readable v1/v2 archives, SQL migration, binary API | Additive C# model and tests; Python reference v2 writer/reader |
| FE19 | Per-attempt bounded writable copy; read-only original/environment; validated working directory; capture before destruction | Reference materialization and descriptor scanner |
| FE20 | Fenced staged publication, atomic revision CAS with terminal settlement, delivery replay/crash recovery | In-memory CAS and replay test model only |
| FE21 | Persist run configuration working directory, resolve entry point/import paths with root boundary | Nested working-directory scenario tested; live contract untouched |
| FE22 | Explorer native file navigation/preview/download and upload | Pending |
| FE23 | Project ZIP round-trip including real binary files | Reference native ZIP only; authenticated user-facing ZIP endpoint pending |
| FE24 | Simplify FE17 UI and remove stdout-as-file path for new runs | Pending; do not remove historical previews until new publication works |

### FE18: durable bytes and protocol version

Keep the existing 1.0 archive reader and writer for existing revisions. The
schema currently has a check constraint in
`SourceArchiveConfiguration.cs` requiring `format_version = '1.0'`.
Perform a migration allowing only the explicitly supported versions and deploy
readers before writers. Bind the metadata format version to manifest validation.
Use a separate v2 manifest with stable node IDs, parent IDs, names, kind,
byte length and SHA-256 for each file; native bytes in `source/<relative path>`.
Directories are empty entries and have no byte digest. Strictly validate the
complete expected ZIP inventory, no duplicates, paths and structural
correspondence, lengths, digest, CRC, compression bounds, exact source archive
digest, bounded streaming expansion, and unsupported flags/attributes. Keep
portable Unicode case folding and path validation consistent with v1.

Files to review under `apps/api/src/QuantDesk.Modules/StrategyRegistry`:
- `Domain/ValueObjects/WorkspaceNode.cs`, `WorkspaceSnapshot.cs`, and the additive
  `NativeWorkspaceSnapshot.cs` provided here.
- `Domain/Entities/SourceArchive.cs`, `Infrastructure/Archives/SourceArchiveFormat.cs`,
  `SourceArchiveManifest.cs`, `ZipSourceArchiveReader.cs`, `ZipSourceArchiveWriter.cs`,
  `ZipSourceArchiveStructure.cs`.
- `Infrastructure/Persistence/SourceArchiveConfiguration.cs`, migrations,
  `ResearchWorkspaceService.cs`, `ResearchWorkspaceHistoryService.cs`.
- `Application/Contracts/ResearchWorkspaceContracts.cs` and the workspace
  history contract. Keep text editing for valid supported text. Expose binary
  metadata and a server-authorized bytes endpoint rather than encoding entire
  binary files into the editor document.
- Rust `runtime/source_archive.rs`, `workspace_manifest.rs`,
  `validated_workspace.rs`, and the materializer.

The reference v2 archive is canonical ZIP_STORED only. It is a proposed
prototype format, **not a deployed wire format**; production must implement
the existing raw-ZIP structural checks, cross-language compatibility fixtures
and suitable bounded compression. The proposed safe initial caps remain 511
nodes, 2 MiB per file, 32 MiB expanded, 8 MiB archive. Parquet larger than these
limits requires a separately reviewed capacity change. Python's NFC version is
runtime-dependent; reference case folding uses the exact repository Unicode
16 table copied into this package.

### FE19: writable per-attempt copy, never mutable shared source

Current `runtime/sandbox_specification.rs` explicitly uses a read-only workspace
and root working directory. Introduce a different authorized runtime profile
rather than removing this protection from the v1 profile. Copy validated native
source into a dedicated attempt-scoped writable bounded filesystem, with
trusted worker-created ownership and quotas. Do not mount the read-only cache
as writable; bound filesystem bytes and entry counts and account for it in
reservation/cgroup/host audit. Read-only dependencies and network isolation
remain unchanged. No container Docker socket or host path access.

Once all untrusted processes are gone and the sandbox can no longer write,
capture the quiescent working copy through a trusted, read-only, bounded
collection path. Verify the cgroup and container lifecycle evidence. Reject
absolute paths, traversal, symlinks, hardlinks, mount crossing, device nodes,
FIFOs, sockets, duplicate portable paths, limits, and concurrent changes.
The provided POSIX scanner demonstrates no-follow descriptor traversal; it
does not prove the production cgroup/container lifecycle or prevent same-device
bind mounts by itself. Do not run user scripts through the reference utility.

Review `docker_source.rs`, `docker_container.rs`, `docker_transport.rs`,
`workspace_materialization.rs`, `owned_script_attempt.rs`, `script_gate.rs`,
`sandbox_lifecycle.rs`, journal/recovery code, and host audit. Capture must be
before trusted source disposal, but publication must be after verified process
termination and all required cleanup. Keep captured bytes in a bounded,
attempt-scoped spool until authority is resolved/acknowledged.

### FE20: authoritative publication and conflict

Do not call `ResearchWorkspaceService.SaveOwnedAsync` from a separate transaction
during delivery. `ResearchWorkerDeliveryIntake.ReceiveAsync` already commits
delivery and settlement together. Extend that transaction with an idempotent
staged native archive receipt, including execution ID, attempt ID, fence
generation, base revision ID/digest, final archive digest, and manifest.
Staging must be owner-scoped through the authenticated worker protocol, bounded,
hash-verified and replay-safe, never trusted stdout.

Under the same transaction and project lock/CAS used by editor writes:
1. Verify registered worker and exact current attempt/fence, verified successful
   process outcome, verified cleanup, complete authenticated native transfer,
   and original admitted source identity.
2. Validate entire native archive, resolve node IDs from the original snapshot
   for surviving paths, allocate server IDs for new files/folders, reject stale
   source or unexpected type changes according to the contract.
3. If the current project head still equals the admitted revision, create a new
   immutable revision and publish that head, or no-op if identical.
4. If the head changed, preserve the editor revision. Record an explicit publish
   conflict (run can have succeeded, project publication did not); retain a
   bounded immutable candidate for authorized conflict resolution, with expiry.
5. Store publication result/revision ID and terminal evidence atomically with the
   acknowledged delivery. No acknowledgement before commit.

Reject mismatched replay payloads. No publishing on failed, stopped, timed-out,
quarantined, unverified, or unreconciled attempts. A worker crash after staging
or before acknowledgement must resume via the journal and not double-create
revisions. Keep historical execution source identity unchanged. PostgreSQL
owns bytes and authority; no browser auto-copy or direct database manipulation.

### FE21: working directory and imports

Use an explicit logical working directory in the persisted run configuration:
empty string means project root; an existing validated directory path may be
selected. Bind it to the admitted immutable revision and resolve inside the
attempt workspace. Absolute host paths and '..' are invalid. Do not silently
flatten or force generated files into /outputs. Python entry point may reside
in another directory; ensure the normal entry-point parent and workspace root
are on the allowed import path, respecting Python packages. Keep Python
dependency mounts immutable. Disable bytecode cache writes where appropriate
(-B / PYTHONDONTWRITEBYTECODE); do not rely on hiding arbitrary files.

### FE22–FE24: frontend behavior

Refetch authoritative workspace head when a verified terminal result includes
a successful publication. Coordinate with server autosave's revision tracking:
do not discard dirty local edits; surface conflict and refresh safely when clean.
Stable node IDs for surviving files preserve editor tabs and selected paths.
The Explorer shows native files directly:
- Python/text/JSON: text editor.
- CSV: escaped text/table plus original bytes download; spreadsheet-safe export
  can remain a separate option for untrusted CSV formulas.
- Parquet: metadata and download, optionally a bounded server table preview.
- PNG/JPEG: validated image preview and original download; no active SVG/HTML.
- Other native files: metadata and download. Do not treat binary as editable
  source or render untrusted HTML as UI.

Use authorized project/revision/file IDs for downloads, verify ownership, attach
safe MIME and Content-Disposition, and use streaming with byte limits.
Project ZIP export walks the server snapshot, preserves nested paths and raw
byte content, not FE17 stdout frames or internal manifest unless exporting a
documented native archive. Imports validate all paths, content and limits before
creating one atomic revision. No silent overwrite of existing files.
Keep previous FE17 output records readable, but remove `ProjectRunOutputs.tsx`
and `GeneratedFileList.tsx` from the ordinary path only once new native
publication and project downloads pass acceptance. Use existing QuantDesk
colors and tokens; no whole-sale interface redesign.

## Production acceptance gates (not executed here)

1. All existing API, Rust, frontend, archive fixture and integration regressions
   pass; v1 historical revision runs unchanged.
2. A nested entry point writes a CSV and Parquet and PNG using normal libraries,
   no SDK/export helper. Run settles and Explorer automatically shows exact
   paths. No .qdb64 sidecar. No manual copy.
3. Run a second script reading the files with pandas and verify exact native bytes.
4. ZIP download/extract has normal folders and correct binary bytes; ZIP import
   preserves structure and file content.
5. Modify existing file, create/delete nested folders, and verify identities of
   surviving paths. Old revision is unchanged. No-change run does not create a
   redundant revision.
6. Save from another editor during run: no overwrite; explicit conflict with
   retrievable candidate and unchanged editor head.
7. Cancellation at preparation, running, and collection, timeout, invalid link,
   quotas, duplicate case folded paths, digest corruption, cross-project access,
   wrong fence, delivery retry and API restart: no unauthorized changes; no
   leaked native resources. Restart recovery and host audit remain green.
8. Library manager, autosave, import paths, chart rendering, and execution history
   remain functional, including prior revisions.

## Reference test command

From repository root on a Linux/POSIX test environment with reviewed
Pandas, PyArrow and Matplotlib installed:

```bash
python3 services/strategy-runner/tools/acceptance/test_native_workspace_reference.py
```

Do not run the reference in the live worker, point it at a live source directory,
or manually change DB state. On Windows the descriptor scan requires Linux; the
existing Docker-based Linux test environment is suitable only if the reviewed
research libraries are present. The pure C# tests are additive:

```powershell
dotnet test apps/api/tests/QuantDesk.UnitTests/QuantDesk.UnitTests.csproj --filter FullyQualifiedName~NativeWorkspaceSnapshotTests
```

No existing source file or migration is replaced by this bundle. No deployment
or worker restart is required to review it.
