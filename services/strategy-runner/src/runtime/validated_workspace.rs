//! Fully validated logical source workspace.
//!
//! Combines binary archive integrity, manifest hierarchy,
//! portable path rules and exact ZIP entry correspondence.
//!
//! No physical filesystem operations occur here.

use std::collections::{BTreeMap, BTreeSet};
use std::error::Error;
use std::fmt;

use super::source_archive::{BinaryValidatedArchive, MANIFEST_PATH, SOURCE_PREFIX};

use super::unicode_case_folding::fold;

use super::workspace_manifest::{
    ValidatedWorkspaceHierarchy, WorkspaceNode, WorkspaceNodeKind, validate_identifier,
};

use super::workspace_paths::{
    MAX_PATH_DEPTH, WorkspacePathError, is_python_filename, validate_name, validate_relative_path,
};

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WorkspaceValidationError {
    message: String,
}

impl WorkspaceValidationError {
    fn new(message: impl Into<String>) -> Self {
        Self {
            message: message.into(),
        }
    }
}

impl fmt::Display for WorkspaceValidationError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str(&self.message)
    }
}

impl Error for WorkspaceValidationError {}

impl From<WorkspacePathError> for WorkspaceValidationError {
    fn from(error: WorkspacePathError) -> Self {
        Self::new(error.to_string())
    }
}

pub type WorkspaceValidationResult<T> = Result<T, WorkspaceValidationError>;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ValidatedWorkspaceEntry {
    id: String,
    relative_path: String,
    archive_path: String,
    kind: WorkspaceNodeKind,
}

impl ValidatedWorkspaceEntry {
    pub fn id(&self) -> &str {
        &self.id
    }

    pub fn relative_path(&self) -> &str {
        &self.relative_path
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

#[derive(Debug)]
pub struct ValidatedWorkspace<'a> {
    archive: &'a BinaryValidatedArchive,
    entries: BTreeMap<String, ValidatedWorkspaceEntry>,
}

impl ValidatedWorkspace<'_> {
    pub fn digest(&self) -> &str {
        self.archive.digest()
    }

    pub fn node_count(&self) -> usize {
        self.entries.len()
    }

    pub fn entries(&self) -> impl Iterator<Item = &ValidatedWorkspaceEntry> {
        self.entries.values()
    }

    pub fn entry(&self, id: &str) -> Option<&ValidatedWorkspaceEntry> {
        self.entries.get(id)
    }

    pub fn path(&self, id: &str) -> Option<&str> {
        self.entry(id).map(ValidatedWorkspaceEntry::relative_path)
    }

    pub fn file_bytes(&self, id: &str) -> Option<&[u8]> {
        let entry = self.entry(id)?;

        if !entry.is_file() {
            return None;
        }

        self.archive.entry(&entry.archive_path)
    }

    pub fn resolve_python_entry_point(&self, file_id: &str) -> WorkspaceValidationResult<&str> {
        validate_identifier(file_id)
            .map_err(|error| WorkspaceValidationError::new(error.to_string()))?;

        let entry = self.entry(file_id).ok_or_else(|| {
            WorkspaceValidationError::new("Python entry-point identity does not exist.")
        })?;

        require(
            entry.kind() == WorkspaceNodeKind::File && is_python_filename(entry.relative_path()),
            "Entry point must identify a Python file.",
        )?;

        Ok(entry.relative_path())
    }

    pub fn verify_python_entry_point(
        &self,
        file_id: &str,
        expected_path: &str,
    ) -> WorkspaceValidationResult<&str> {
        validate_relative_path(expected_path)?;

        let resolved = self.resolve_python_entry_point(file_id)?;

        require(
            resolved == expected_path,
            "Authorized entry-point path does not match the workspace.",
        )?;

        Ok(resolved)
    }
}

pub fn validate_workspace_paths<'a>(
    hierarchy: &ValidatedWorkspaceHierarchy<'a>,
) -> WorkspaceValidationResult<ValidatedWorkspace<'a>> {
    let archive = hierarchy.archive();

    let mut sibling_names = BTreeSet::new();
    let mut folded_paths = BTreeSet::new();

    let mut expected_paths = BTreeSet::new();
    expected_paths.insert(MANIFEST_PATH.to_owned());

    let mut entries = BTreeMap::new();

    for node in hierarchy.nodes() {
        validate_name(node.name())?;

        register_sibling_name(&mut sibling_names, node.parent_id(), node.name())?;

        let relative_path = resolve_relative_path(hierarchy, node)?;

        validate_relative_path(&relative_path)?;

        require(
            folded_paths.insert(fold(&relative_path)),
            "Duplicate portable workspace path.",
        )?;

        let archive_path = if node.is_folder() {
            format!("{SOURCE_PREFIX}{relative_path}/")
        } else {
            format!("{SOURCE_PREFIX}{relative_path}")
        };

        require(
            expected_paths.insert(archive_path.clone()),
            "Duplicate expected archive path.",
        )?;

        let bytes = archive.entry(&archive_path).ok_or_else(|| {
            WorkspaceValidationError::new("Expected workspace entry is missing from archive.")
        })?;

        if node.is_folder() {
            require(bytes.is_empty(), "Workspace folder contains source bytes.")?;
        } else if node.kind() == WorkspaceNodeKind::File {
            require(
                std::str::from_utf8(bytes).is_ok(),
                "Text file contains invalid UTF-8.",
            )?;
        }

        let entry = ValidatedWorkspaceEntry {
            id: node.id().to_owned(),
            relative_path,
            archive_path,
            kind: node.kind(),
        };

        require(
            entries.insert(node.id().to_owned(), entry).is_none(),
            "Duplicate validated workspace identity.",
        )?;
    }

    let actual_paths: BTreeSet<String> =
        archive.entries().map(|(name, _)| name.to_owned()).collect();

    require(
        actual_paths == expected_paths,
        "Archive entries do not exactly match the workspace manifest.",
    )?;

    Ok(ValidatedWorkspace { archive, entries })
}

fn register_sibling_name<'a>(
    siblings: &mut BTreeSet<(Option<&'a str>, String)>,
    parent_id: Option<&'a str>,
    name: &str,
) -> WorkspaceValidationResult<()> {
    let key = (parent_id, fold(name));

    require(
        siblings.insert(key),
        "Duplicate portable workspace sibling name.",
    )
}

fn resolve_relative_path(
    hierarchy: &ValidatedWorkspaceHierarchy<'_>,
    node: &WorkspaceNode,
) -> WorkspaceValidationResult<String> {
    let mut segments = Vec::new();
    let mut visited = BTreeSet::new();

    let mut current = Some(node);

    while let Some(ancestor) = current {
        require(
            visited.insert(ancestor.id()),
            "Circular workspace hierarchy.",
        )?;

        require(
            segments.len() < MAX_PATH_DEPTH,
            "Workspace exceeds its maximum path depth.",
        )?;

        validate_name(ancestor.name())?;

        segments.push(ancestor.name());

        current = match ancestor.parent_id() {
            Some(parent_id) => {
                let parent = hierarchy.node(parent_id).ok_or_else(|| {
                    WorkspaceValidationError::new("Workspace parent does not exist.")
                })?;

                require(parent.is_folder(), "Workspace parent is not a folder.")?;

                Some(parent)
            }

            None => None,
        };
    }

    segments.reverse();

    Ok(segments.join("/"))
}

fn require(condition: bool, message: &'static str) -> WorkspaceValidationResult<()> {
    if condition {
        Ok(())
    } else {
        Err(WorkspaceValidationError::new(message))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_ascii_sibling_collision() {
        let mut siblings = BTreeSet::new();

        register_sibling_name(&mut siblings, None, "main.py").unwrap();

        assert!(register_sibling_name(&mut siblings, None, "MAIN.py",).is_err());
    }

    #[test]
    fn rejects_full_unicode_sibling_collision() {
        let cases = [
            ("Straße.py", "STRASSE.py"),
            ("Σ.py", "ς.py"),
            ("ﬁle.py", "file.py"),
            ("\u{1C89}.py", "\u{1C8A}.py"),
        ];

        for (first, second) in cases {
            let mut siblings = BTreeSet::new();

            register_sibling_name(&mut siblings, Some("parent"), first).unwrap();

            assert!(register_sibling_name(&mut siblings, Some("parent"), second,).is_err());
        }
    }

    #[test]
    fn accepts_same_filename_in_distinct_folders() {
        let mut siblings = BTreeSet::new();

        register_sibling_name(&mut siblings, Some("folder-a"), "main.py").unwrap();

        assert!(register_sibling_name(&mut siblings, Some("folder-b"), "main.py",).is_ok());
    }

    #[test]
    fn accepts_distinct_accented_names() {
        let mut siblings = BTreeSet::new();

        register_sibling_name(&mut siblings, None, "Cafe.py").unwrap();

        assert!(register_sibling_name(&mut siblings, None, "Café.py",).is_ok());
    }
}
