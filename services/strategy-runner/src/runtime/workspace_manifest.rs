//! Strict M03 workspace manifest and hierarchy validation.
//!
//! Phase 6.3B validates logical workspace identity,
//! manifest structure and parent relationships.
//!
//! A validated hierarchy is not yet a materializable
//! workspace. Portable paths, Unicode collisions,
//! entry correspondence and Python entry-point
//! resolution are validated in Phase 6.3C.
//!
//! This module performs no filesystem operations.

use std::collections::{BTreeMap, BTreeSet};
use std::error::Error;
use std::fmt;

use serde::{Deserialize, Deserializer};

use super::source_archive::{
    BinaryValidatedArchive, FORMAT_VERSION, NATIVE_FORMAT_VERSION, MAX_MANIFEST_BYTES, MAX_NODES,
};

pub const MAX_IDENTIFIER_LENGTH: usize = 128;
pub const MAX_WORKSPACE_DEPTH: usize = 16;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WorkspaceManifestError {
    message: &'static str,
}

impl WorkspaceManifestError {
    fn new(message: &'static str) -> Self {
        Self { message }
    }
}

impl fmt::Display for WorkspaceManifestError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str(self.message)
    }
}

impl Error for WorkspaceManifestError {}

pub type WorkspaceManifestResult<T> = Result<T, WorkspaceManifestError>;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum WorkspaceNodeKind {
    File,
    Folder,
    Binary,
}

#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct WorkspaceNode {
    id: String,

    // An explicit null identifies a root node.
    // An omitted parentId is invalid.
    #[serde(deserialize_with = "deserialize_parent_id")]
    parent_id: Option<String>,

    name: String,
    kind: WorkspaceNodeKind,
}

impl WorkspaceNode {
    pub fn id(&self) -> &str {
        &self.id
    }

    pub fn parent_id(&self) -> Option<&str> {
        self.parent_id.as_deref()
    }

    pub fn name(&self) -> &str {
        &self.name
    }

    pub fn kind(&self) -> WorkspaceNodeKind {
        self.kind
    }

    pub fn is_file(&self) -> bool {
        matches!(self.kind, WorkspaceNodeKind::File | WorkspaceNodeKind::Binary)
    }

    pub fn is_folder(&self) -> bool {
        self.kind == WorkspaceNodeKind::Folder
    }
}

fn deserialize_parent_id<'de, D>(deserializer: D) -> Result<Option<String>, D::Error>
where
    D: Deserializer<'de>,
{
    Option::<String>::deserialize(deserializer)
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct ManifestDocument {
    format_version: String,
    nodes: Vec<WorkspaceNode>,
}

/// Logical workspace hierarchy associated with its
/// original binary-validated source archive.
///
/// This type deliberately does not expose resolved
/// filesystem paths or materialization operations.
#[derive(Debug)]
pub struct ValidatedWorkspaceHierarchy<'a> {
    archive: &'a BinaryValidatedArchive,
    nodes: Vec<WorkspaceNode>,
    nodes_by_id: BTreeMap<String, usize>,
}

impl<'a> ValidatedWorkspaceHierarchy<'a> {
    pub fn archive(&self) -> &'a BinaryValidatedArchive {
        self.archive
    }

    pub fn nodes(&self) -> &[WorkspaceNode] {
        &self.nodes
    }

    pub fn node_count(&self) -> usize {
        self.nodes.len()
    }

    pub fn file_count(&self) -> usize {
        self.nodes.iter().filter(|node| node.is_file()).count()
    }

    pub fn folder_count(&self) -> usize {
        self.nodes.iter().filter(|node| node.is_folder()).count()
    }

    pub fn node(&self, id: &str) -> Option<&WorkspaceNode> {
        self.nodes_by_id.get(id).map(|index| &self.nodes[*index])
    }

    pub fn contains_node(&self, id: &str) -> bool {
        self.nodes_by_id.contains_key(id)
    }

    pub fn root_nodes(&self) -> impl Iterator<Item = &WorkspaceNode> {
        self.nodes.iter().filter(|node| node.parent_id().is_none())
    }

    pub fn children<'b>(
        &'b self,
        parent_id: &'b str,
    ) -> impl Iterator<Item = &'b WorkspaceNode> + 'b {
        self.nodes
            .iter()
            .filter(move |node| node.parent_id() == Some(parent_id))
    }
}

/// Validates the logical hierarchy of a previously
/// binary-validated M03 source archive.
///
/// Successful validation does not authorize execution
/// or filesystem extraction.
pub fn validate_workspace_hierarchy(
    archive: &BinaryValidatedArchive,
) -> WorkspaceManifestResult<ValidatedWorkspaceHierarchy<'_>> {
    let manifest = parse_manifest(archive.manifest_bytes())?;
    require(
        manifest.format_version == archive.format_version(),
        "Archive and manifest version mismatch.",
    )?;

    require(
        archive.entry_count() == manifest.nodes.len() + 1,
        "Archive entry count does not match manifest node count.",
    )?;

    let nodes_by_id = validate_nodes(&manifest.nodes)?;

    Ok(ValidatedWorkspaceHierarchy {
        archive,
        nodes: manifest.nodes,
        nodes_by_id,
    })
}

fn parse_manifest(bytes: &[u8]) -> WorkspaceManifestResult<ManifestDocument> {
    require(
        !bytes.is_empty() && bytes.len() <= MAX_MANIFEST_BYTES,
        "Invalid manifest document size.",
    )?;

    // Verify object and array shapes explicitly.
    //
    // Serde's derived struct deserialization can accept
    // sequence representations. The M03 archive contract
    // requires JSON objects, not positional sequences.

    let shape: serde_json::Value = serde_json::from_slice(bytes)
        .map_err(|_| WorkspaceManifestError::new("Invalid manifest JSON."))?;

    let root = shape
        .as_object()
        .ok_or_else(|| WorkspaceManifestError::new("Manifest root must be a JSON object."))?;

    let nodes = root
        .get("nodes")
        .and_then(serde_json::Value::as_array)
        .ok_or_else(|| WorkspaceManifestError::new("Manifest nodes must be an array."))?;

    require(
        nodes.len() <= MAX_NODES,
        "Manifest contains too many workspace nodes.",
    )?;

    require(
        nodes.iter().all(serde_json::Value::is_object),
        "Manifest nodes must be JSON objects.",
    )?;

    // Parse the original bytes again using typed structs.
    //
    // Parsing through Value alone would not reliably
    // detect duplicate JSON properties.
    //
    // Typed deserialization rejects duplicate, missing
    // and unknown fields and unsupported field types.

    let manifest: ManifestDocument = serde_json::from_slice(bytes)
        .map_err(|_| WorkspaceManifestError::new("Invalid manifest properties or field types."))?;

    require(
        matches!(
            manifest.format_version.as_str(),
            FORMAT_VERSION | NATIVE_FORMAT_VERSION
        ),
        "Unsupported manifest format version.",
    )?;

    require(
        manifest.nodes.len() <= MAX_NODES,
        "Manifest contains too many workspace nodes.",
    )?;

    let contains_binary = manifest
        .nodes
        .iter()
        .any(|node| node.kind() == WorkspaceNodeKind::Binary);
    require(
        contains_binary == (manifest.format_version == NATIVE_FORMAT_VERSION),
        "Binary nodes must use native archive format.",
    )?;
    Ok(manifest)
}

fn validate_nodes(nodes: &[WorkspaceNode]) -> WorkspaceManifestResult<BTreeMap<String, usize>> {
    require(
        nodes.len() <= MAX_NODES,
        "Workspace exceeds its maximum node count.",
    )?;

    let mut nodes_by_id = BTreeMap::new();

    // Pass 1: validate identifiers and construct
    // the complete identity index.

    for (index, node) in nodes.iter().enumerate() {
        validate_identifier(node.id())?;

        if let Some(parent_id) = node.parent_id() {
            validate_identifier(parent_id)?;

            require(
                node.id() != parent_id,
                "Workspace node cannot be its own parent.",
            )?;
        }

        let previous = nodes_by_id.insert(node.id().to_owned(), index);

        require(previous.is_none(), "Duplicate workspace node identifier.")?;
    }

    // Pass 2: validate parent references.
    //
    // All nodes have already been indexed, so
    // parent nodes may appear after their children.

    for node in nodes {
        if let Some(parent_id) = node.parent_id() {
            let parent_index = nodes_by_id.get(parent_id).ok_or_else(|| {
                WorkspaceManifestError::new("Workspace parent folder does not exist.")
            })?;

            let parent = &nodes[*parent_index];

            require(
                parent.is_folder(),
                "Workspace node cannot have a file as its parent.",
            )?;
        }
    }

    // Pass 3: validate complete ancestor chains.
    //
    // Every node must eventually resolve to a root.
    // Circular or excessively deep chains are invalid.

    for node in nodes {
        validate_ancestor_chain(node, nodes, &nodes_by_id)?;
    }

    Ok(nodes_by_id)
}

pub fn validate_identifier(identifier: &str) -> WorkspaceManifestResult<()> {
    require(
        !identifier.is_empty() && identifier.len() <= MAX_IDENTIFIER_LENGTH,
        "Invalid workspace node identifier length.",
    )?;

    require(
        identifier
            .bytes()
            .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'_' | b'-' | b'.' | b':')),
        "Workspace identifier contains invalid characters.",
    )?;

    Ok(())
}

fn validate_ancestor_chain<'a>(
    node: &'a WorkspaceNode,
    nodes: &'a [WorkspaceNode],
    nodes_by_id: &BTreeMap<String, usize>,
) -> WorkspaceManifestResult<()> {
    let mut visited = BTreeSet::new();

    let mut current = Some(node);
    let mut depth = 0usize;

    while let Some(ancestor) = current {
        require(
            visited.insert(ancestor.id()),
            "Circular workspace hierarchy.",
        )?;

        depth += 1;

        require(
            depth <= MAX_WORKSPACE_DEPTH,
            "Workspace exceeds its maximum hierarchy depth.",
        )?;

        current = match ancestor.parent_id() {
            Some(parent_id) => {
                let parent_index = nodes_by_id.get(parent_id).ok_or_else(|| {
                    WorkspaceManifestError::new("Workspace parent folder does not exist.")
                })?;

                Some(&nodes[*parent_index])
            }

            None => None,
        };
    }

    Ok(())
}

fn require(condition: bool, message: &'static str) -> WorkspaceManifestResult<()> {
    if condition {
        Ok(())
    } else {
        Err(WorkspaceManifestError::new(message))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    use serde_json::{Value, json};

    fn file(id: &str, parent_id: Option<&str>, name: &str) -> Value {
        json!({
            "id": id,
            "parentId": parent_id,
            "name": name,
            "kind": "file"
        })
    }

    fn folder(id: &str, parent_id: Option<&str>, name: &str) -> Value {
        json!({
            "id": id,
            "parentId": parent_id,
            "name": name,
            "kind": "folder"
        })
    }

    fn manifest_json(nodes: Vec<Value>) -> Vec<u8> {
        serde_json::to_vec(&json!({
            "formatVersion": "1.0",
            "nodes": nodes
        }))
        .unwrap()
    }

    fn validate_document(bytes: &[u8]) -> WorkspaceManifestResult<()> {
        let manifest = parse_manifest(bytes)?;

        validate_nodes(&manifest.nodes)?;

        Ok(())
    }

    fn validate_test_nodes(nodes: Vec<Value>) -> WorkspaceManifestResult<()> {
        validate_document(&manifest_json(nodes))
    }

    #[test]
    fn accepts_empty_workspace() {
        assert!(validate_test_nodes(vec![]).is_ok());
    }

    #[test]
    fn accepts_root_python_file() {
        assert!(validate_test_nodes(vec![file("main", None, "main.py")]).is_ok());
    }

    #[test]
    fn accepts_nested_workspace() {
        let nodes = vec![
            folder("src", None, "src"),
            folder("models", Some("src"), "models"),
            file("pricing", Some("models"), "pricing.py"),
            file("main", None, "main.py"),
        ];

        assert!(validate_test_nodes(nodes).is_ok());
    }

    #[test]
    fn accepts_parent_after_child() {
        let nodes = vec![
            file("main", Some("src"), "main.py"),
            folder("src", None, "src"),
        ];

        assert!(validate_test_nodes(nodes).is_ok());
    }

    #[test]
    fn accepts_multiple_roots() {
        let nodes = vec![
            folder("src", None, "src"),
            folder("research", None, "research"),
            file("main", None, "main.py"),
        ];

        assert!(validate_test_nodes(nodes).is_ok());
    }

    #[test]
    fn accepts_valid_identifier_characters() {
        assert!(validate_identifier("File_123:a.b-c").is_ok());
    }

    #[test]
    fn identifiers_are_case_sensitive() {
        let nodes = vec![
            file("main", None, "first.py"),
            file("MAIN", None, "second.py"),
        ];

        assert!(validate_test_nodes(nodes).is_ok());
    }

    #[test]
    fn accepts_maximum_identifier_length() {
        let identifier = "a".repeat(MAX_IDENTIFIER_LENGTH);

        assert!(validate_identifier(&identifier).is_ok());
    }

    #[test]
    fn rejects_empty_identifier() {
        assert!(validate_identifier("").is_err());
    }

    #[test]
    fn rejects_excessive_identifier_length() {
        let identifier = "a".repeat(MAX_IDENTIFIER_LENGTH + 1);

        assert!(validate_identifier(&identifier).is_err());
    }

    #[test]
    fn rejects_invalid_identifier_characters() {
        for identifier in [
            "main/file",
            "main\\file",
            "main file",
            "main\nfile",
            "main\tfile",
            "main\u{0000}",
            "main\u{00e9}",
        ] {
            assert!(
                validate_identifier(identifier).is_err(),
                "Unexpected valid identifier: {identifier:?}"
            );
        }
    }

    #[test]
    fn rejects_duplicate_node_identifiers() {
        let nodes = vec![
            file("main", None, "first.py"),
            file("main", None, "second.py"),
        ];

        let error = validate_test_nodes(nodes).unwrap_err();

        assert_eq!(error.to_string(), "Duplicate workspace node identifier.");
    }

    #[test]
    fn rejects_missing_parent() {
        let nodes = vec![file("main", Some("missing"), "main.py")];

        assert!(validate_test_nodes(nodes).is_err());
    }

    #[test]
    fn rejects_case_mismatched_parent_identifier() {
        let nodes = vec![
            folder("src", None, "src"),
            file("main", Some("SRC"), "main.py"),
        ];

        assert!(validate_test_nodes(nodes).is_err());
    }

    #[test]
    fn rejects_file_as_parent() {
        let nodes = vec![
            file("first", None, "first.py"),
            file("second", Some("first"), "second.py"),
        ];

        let error = validate_test_nodes(nodes).unwrap_err();

        assert_eq!(
            error.to_string(),
            "Workspace node cannot have a file as its parent."
        );
    }

    #[test]
    fn rejects_self_parent() {
        let nodes = vec![folder("src", Some("src"), "src")];

        assert!(validate_test_nodes(nodes).is_err());
    }

    #[test]
    fn rejects_two_node_cycle() {
        let nodes = vec![folder("a", Some("b"), "a"), folder("b", Some("a"), "b")];

        let error = validate_test_nodes(nodes).unwrap_err();

        assert_eq!(error.to_string(), "Circular workspace hierarchy.");
    }

    #[test]
    fn rejects_three_node_cycle() {
        let nodes = vec![
            folder("a", Some("c"), "a"),
            folder("b", Some("a"), "b"),
            folder("c", Some("b"), "c"),
        ];

        assert!(validate_test_nodes(nodes).is_err());
    }

    #[test]
    fn rejects_cycle_with_unrelated_valid_root() {
        let nodes = vec![
            file("main", None, "main.py"),
            folder("a", Some("b"), "a"),
            folder("b", Some("a"), "b"),
        ];

        assert!(validate_test_nodes(nodes).is_err());
    }

    fn nested_nodes(count: usize) -> Vec<Value> {
        (0..count)
            .map(|index| {
                let id = format!("node-{index}");

                let parent_id = if index == 0 {
                    None
                } else {
                    Some(format!("node-{}", index - 1))
                };

                folder(&id, parent_id.as_deref(), &id)
            })
            .collect()
    }

    #[test]
    fn accepts_maximum_hierarchy_depth() {
        assert!(validate_test_nodes(nested_nodes(MAX_WORKSPACE_DEPTH)).is_ok());
    }

    #[test]
    fn rejects_excessive_hierarchy_depth() {
        assert!(validate_test_nodes(nested_nodes(MAX_WORKSPACE_DEPTH + 1)).is_err());
    }

    fn root_files(count: usize) -> Vec<Value> {
        (0..count)
            .map(|index| {
                let id = format!("file-{index}");
                let name = format!("file-{index}.py");

                file(&id, None, &name)
            })
            .collect()
    }

    #[test]
    fn accepts_maximum_node_count() {
        assert!(validate_test_nodes(root_files(MAX_NODES)).is_ok());
    }

    #[test]
    fn rejects_excessive_node_count() {
        assert!(validate_test_nodes(root_files(MAX_NODES + 1)).is_err());
    }

    #[test]
    fn rejects_missing_format_version() {
        assert!(validate_document(br#"{"nodes":[]}"#).is_err());
    }

    #[test]
    fn rejects_unsupported_manifest_version() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"2.0",
                    "nodes":[]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_unknown_root_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[],
                    "unexpected":true
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_duplicate_root_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "formatVersion":"1.0",
                    "nodes":[]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_duplicate_escaped_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "format\u0056ersion":"1.0",
                    "nodes":[]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_missing_nodes_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0"
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_null_nodes_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":null
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_positional_root_representation() {
        assert!(validate_document(br#"["1.0", []]"#).is_err());
    }

    #[test]
    fn rejects_positional_node_representation() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[
                        ["main",null,"main.py","file"]
                    ]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_null_node() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[null]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_missing_parent_id_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "name":"main.py",
                        "kind":"file"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_numeric_parent_id() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "parentId":123,
                        "name":"main.py",
                        "kind":"file"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_unknown_node_kind() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "parentId":null,
                        "name":"main.py",
                        "kind":"symlink"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_case_mismatched_node_kind() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "parentId":null,
                        "name":"main.py",
                        "kind":"File"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_duplicate_node_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "id":"second",
                        "parentId":null,
                        "name":"main.py",
                        "kind":"file"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_unknown_node_property() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "parentId":null,
                        "name":"main.py",
                        "kind":"file",
                        "content":"unexpected"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_missing_node_name() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "parentId":null,
                        "kind":"file"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_invalid_unicode_string() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[{
                        "id":"main",
                        "parentId":null,
                        "name":"\uD800",
                        "kind":"file"
                    }]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_trailing_json_content() {
        assert!(validate_document(br#"{"formatVersion":"1.0","nodes":[]}{}"#).is_err());
    }

    #[test]
    fn rejects_json_comments() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    /* invalid */
                    "nodes":[]
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_trailing_comma() {
        assert!(
            validate_document(
                br#"{
                    "formatVersion":"1.0",
                    "nodes":[],
                }"#
            )
            .is_err()
        );
    }

    #[test]
    fn rejects_empty_manifest() {
        assert!(validate_document(b"").is_err());
    }

    #[test]
    fn rejects_oversized_manifest() {
        let bytes = vec![b' '; MAX_MANIFEST_BYTES + 1];

        assert!(validate_document(&bytes).is_err());
    }
}
