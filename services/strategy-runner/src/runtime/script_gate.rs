//! M05 general validated Python startup gate.
//!
//! Constructs immutable launcher arguments from an
//! already validated workspace entry point.
//!
//! The selected path is passed as a separate argument.
//! It is never interpolated into trusted Python source.
//!
//! This module performs no infrastructure mutations.
//!
//! Successful command construction or verification
//! does not establish authorization, archive membership,
//! process identity, cgroup membership or sandbox safety.

use std::error::Error;
use std::fmt;

use super::dependency_environment::DependencyBinding;
use super::reference_gate::MAX_COMMAND_LINE_BYTES;

use super::sandbox_specification::{PYTHON_EXECUTABLE, SandboxSpecification, WORKSPACE_PATH};

use super::workspace_paths::{is_python_filename, validate_relative_path};

const SCRIPT_LAUNCHER_SOURCE: &str = include_str!("script_gate.py");

// ---------------------------------------------------------------------
// Gate command errors
// ---------------------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ScriptGateError {
    InvalidEntryPoint,

    InvalidCommandLine,
}

impl fmt::Display for ScriptGateError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidEntryPoint => {
                formatter.write_str("Invalid general Python gate entry point.")
            }

            Self::InvalidCommandLine => formatter.write_str(
                "General Python gate command line differs from the expected immutable command.",
            ),
        }
    }
}

impl Error for ScriptGateError {}

pub type ScriptGateResult<T> = Result<T, ScriptGateError>;

// ---------------------------------------------------------------------
// Trusted immutable launcher source
// ---------------------------------------------------------------------

/// Returns the exact embedded trusted launcher.
///
/// Normalize Windows line endings so that Linux
/// process evidence has a stable representation.
///
/// No researcher data is incorporated here.
pub fn script_launcher_source() -> String {
    SCRIPT_LAUNCHER_SOURCE
        .replace("\r\n", "\n")
        .trim_end_matches(['\r', '\n'])
        .to_owned()
}

// ---------------------------------------------------------------------
// Immutable gate command
// ---------------------------------------------------------------------

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ScriptGateCommand {
    relative_entry_point: String,

    absolute_entry_point: String,

    arguments: Vec<String>,
}

impl ScriptGateCommand {
    /// Constructs the gate command from an existing
    /// immutable, validated sandbox specification.
    ///
    /// SandboxSpecification has already established
    /// the archive digest, file identity and selected
    /// Python entry-point path.
    pub fn from_specification(specification: &SandboxSpecification) -> ScriptGateResult<Self> {
        let command = Self::from_relative_entry_point_with_dependencies(
            specification.entry_point_path(),
            specification.dependencies(),
        )?;

        if command.absolute_entry_point() != specification.absolute_entry_point() {
            return Err(ScriptGateError::InvalidEntryPoint);
        }

        Ok(command)
    }

    /// Reconstructs the expected immutable command
    /// from a syntactically valid relative entry point.
    ///
    /// Intended for trusted configuration and
    /// process-observation verification.
    ///
    /// This function does not independently authorize
    /// a project or establish archive membership.
    pub fn from_relative_entry_point(relative_entry_point: &str) -> ScriptGateResult<Self> {
        Self::from_relative_entry_point_with_dependencies(relative_entry_point, None)
    }

    pub(super) fn from_relative_entry_point_with_dependencies(
        relative_entry_point: &str,
        dependencies: Option<&DependencyBinding>,
    ) -> ScriptGateResult<Self> {
        validate_relative_path(relative_entry_point)
            .map_err(|_| ScriptGateError::InvalidEntryPoint)?;

        let filename = relative_entry_point
            .rsplit('/')
            .next()
            .ok_or(ScriptGateError::InvalidEntryPoint)?;

        if !is_python_filename(filename) {
            return Err(ScriptGateError::InvalidEntryPoint);
        }

        let absolute_entry_point = format!("{WORKSPACE_PATH}/{relative_entry_point}");

        let mut arguments = vec![
            "-I".to_owned(),
            "-S".to_owned(),
            "-B".to_owned(),
            "-u".to_owned(),
            "-X".to_owned(),
            "utf8".to_owned(),
            "-c".to_owned(),
            script_launcher_source(),
            absolute_entry_point.clone(),
        ];

        if let Some(dependencies) = dependencies {
            arguments[7] = concat!(
                include_str!("dependency_integrity.py"),
                "\n",
                include_str!("dependency_gate.py"),
                "\n",
                include_str!("script_gate.py")
            )
            .replace("\r\n", "\n")
            .trim_end_matches(['\r', '\n'])
            .to_owned();
            arguments.push(dependencies.digest().to_owned());
            arguments.push(dependencies.manifest_digest().to_owned());
        }
        let bytes = PYTHON_EXECUTABLE.len()
            + 1
            + arguments
                .iter()
                .map(|argument| argument.len() + 1)
                .sum::<usize>();
        // The original gate contains more fixed flags than the bootstrap,
        // but the bootstrap adds a marker. Bound both command documents.
        let bootstrap_bytes = PYTHON_EXECUTABLE.len()
            + 1
            + ["-B", "-u", "-P", "-c", "--qd-script-bootstrap-v1"]
                .iter()
                .map(|s| s.len() + 1)
                .sum::<usize>()
            + arguments[7].len()
            + 1
            + absolute_entry_point.len()
            + 1;
        if bytes > MAX_COMMAND_LINE_BYTES || bootstrap_bytes > MAX_COMMAND_LINE_BYTES {
            return Err(ScriptGateError::InvalidCommandLine);
        }

        Ok(Self {
            relative_entry_point: relative_entry_point.to_owned(),

            absolute_entry_point,

            arguments,
        })
    }

    /// Returns the approved fixed interpreter.
    pub fn executable(&self) -> &'static str {
        PYTHON_EXECUTABLE
    }

    pub fn relative_entry_point(&self) -> &str {
        &self.relative_entry_point
    }

    pub fn absolute_entry_point(&self) -> &str {
        &self.absolute_entry_point
    }

    /// Arguments passed after the fixed interpreter.
    ///
    /// The returned slice cannot mutate the command.
    pub fn arguments(&self) -> &[String] {
        &self.arguments
    }

    /// Complete expected process argv.
    pub fn argv(&self) -> Vec<&str> {
        let mut argv = vec![self.executable()];

        argv.extend(self.arguments.iter().map(String::as_str));

        argv
    }

    /// Expected Python command after gate release.
    ///
    /// Preserves the existing SandboxSpecification
    /// direct-script command contract.
    pub fn released_argv(&self) -> [&str; 4] {
        [self.executable(), "-B", "-u", self.absolute_entry_point()]
    }

    /// Exact command of the replacement trusted interpreter. Unlike a direct
    /// script exec, this process waits for a second authorization after its
    /// argv and signal-handler readiness have been independently verified.
    pub fn bootstrap_argv(&self) -> [&str; 8] {
        [
            self.executable(),
            "-B",
            "-u",
            "-P",
            "-c",
            self.arguments[7].as_str(),
            "--qd-script-bootstrap-v1",
            self.absolute_entry_point(),
        ]
    }

    pub fn matches_bootstrap_command_line(&self, bytes: &[u8]) -> bool {
        if bytes.is_empty() || bytes.len() > MAX_COMMAND_LINE_BYTES {
            return false;
        }
        let mut expected = Vec::new();
        for arg in self.bootstrap_argv() {
            expected.extend_from_slice(arg.as_bytes());
            expected.push(0);
        }
        bytes == expected.as_slice()
    }

    /// Independently verifies an exact NUL-delimited
    /// Linux process command-line document.
    ///
    /// The document must contain the complete fixed
    /// interpreter, exact trusted launcher source,
    /// fixed flags and original selected entry point.
    ///
    /// This validates the supplied document, not
    /// its origin or process identity.
    pub fn verify_command_line(&self, bytes: &[u8]) -> ScriptGateResult<()> {
        if bytes.is_empty() || bytes.len() > MAX_COMMAND_LINE_BYTES {
            return Err(ScriptGateError::InvalidCommandLine);
        }

        let mut expected = Vec::new();

        for argument in self.argv() {
            expected.extend_from_slice(argument.as_bytes());

            expected.push(0);
        }

        if bytes != expected.as_slice() {
            return Err(ScriptGateError::InvalidCommandLine);
        }

        Ok(())
    }
}

// ---------------------------------------------------------------------
// Regression tests
// ---------------------------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn distinguishes_bootstrap_argv_from_gate_and_substituted_entry() {
        let gate = ScriptGateCommand::from_relative_entry_point("nested/é.py").unwrap();
        let encode = |args: &[&str]| {
            let mut bytes = Vec::new();
            for arg in args {
                bytes.extend_from_slice(arg.as_bytes());
                bytes.push(0);
            }
            bytes
        };
        assert!(gate.matches_bootstrap_command_line(&encode(&gate.bootstrap_argv())));
        assert!(!gate.matches_bootstrap_command_line(&encode(&gate.argv())));
        assert!(!gate.matches_bootstrap_command_line(&encode(&gate.released_argv())));
        let mut wrong = gate.bootstrap_argv();
        wrong[7] = "/workspace/wrong.py";
        assert!(!gate.matches_bootstrap_command_line(&encode(&wrong)));
        let mut wrong = gate.bootstrap_argv();
        wrong[5] = "pass";
        assert!(!gate.matches_bootstrap_command_line(&encode(&wrong)));
        assert!(!gate.matches_bootstrap_command_line(&encode(&[
            gate.executable(),
            "-B",
            "-u",
            "/workspace/wrong.py"
        ])));
        let mut missing_nul = encode(&gate.bootstrap_argv());
        missing_nul.pop();
        assert!(!gate.matches_bootstrap_command_line(&missing_nul));
    }

    use crate::runtime::sandbox_lifecycle::AttemptIdentity;

    use crate::runtime::sandbox_specification::{
        ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
        EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES,
        RESOURCE_PROFILE_ID, STANDARD_SCRIPT_LIMITS, SourceSelection,
    };

    use crate::runtime::source_archive::{ArchiveMetadata, validate_source_archive};

    use crate::runtime::validated_workspace::validate_workspace_paths;

    use crate::runtime::workspace_manifest::validate_workspace_hierarchy;

    use serde_json::json;

    const PORTABLE_ARCHIVE: &[u8] =
        include_bytes!("../../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

    const PORTABLE_METADATA: &[u8] =
        include_bytes!("../../../../tests/contracts/fixtures/source-archives/v1/portable.json");

    const COMPRESSIBLE_ARCHIVE: &[u8] =
        include_bytes!("../../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

    const COMPRESSIBLE_METADATA: &[u8] =
        include_bytes!("../../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

    fn fixture_specification(
        archive_bytes: &[u8],
        metadata_bytes: &[u8],
        entry_id: &str,
        entry_path: &str,
    ) -> SandboxSpecification {
        let metadata = ArchiveMetadata::from_json(metadata_bytes).unwrap();

        let archive = validate_source_archive(archive_bytes, &metadata).unwrap();

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        let workspace = validate_workspace_paths(&hierarchy).unwrap();

        let environment = EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            digest: format!("sha256:{}", "a".repeat(64),),

            python_version: "3.12.0".to_owned(),
        };

        let approved =
            ApprovedEnvironment::new(environment, &format!("sha256:{}", "b".repeat(64),)).unwrap();

        let attempt =
            AttemptIdentity::new("execution-e5-001", "attempt-e5-001", "worker-e5-001", 1).unwrap();

        let parameters = json!({});

        SandboxSpecification::new(
            LaunchRequest {
                attempt,

                mode: "SCRIPT",

                source: SourceSelection {
                    archive_digest: workspace.digest(),

                    entry_point_file_id: entry_id,

                    entry_point_path: entry_path,
                },

                environment: approved.identity(),

                resource_profile_id: RESOURCE_PROFILE_ID,

                policy_version: POLICY_VERSION,

                limits: STANDARD_SCRIPT_LIMITS,

                parameters: &parameters,

                datasets: &[],

                required_capabilities: &REQUIRED_CAPABILITIES,
            },
            &approved,
            &workspace,
        )
        .unwrap()
    }

    fn encode_argv(arguments: &[&str]) -> Vec<u8> {
        let mut bytes = Vec::new();

        for argument in arguments {
            bytes.extend_from_slice(argument.as_bytes());

            bytes.push(0);
        }

        bytes
    }

    #[test]
    fn preserves_exact_immutable_launcher_arguments() {
        let command = ScriptGateCommand::from_relative_entry_point("main.py").unwrap();

        let argv = command.argv();

        assert_eq!(argv.len(), 10);

        assert_eq!(
            &argv[..8],
            &[
                PYTHON_EXECUTABLE,
                "-I",
                "-S",
                "-B",
                "-u",
                "-X",
                "utf8",
                "-c",
            ],
        );

        assert_eq!(argv[8], script_launcher_source().as_str(),);

        assert_eq!(argv[9], "/workspace/main.py",);

        assert_eq!(
            command.released_argv(),
            [PYTHON_EXECUTABLE, "-B", "-u", "/workspace/main.py",],
        );
    }

    #[test]
    fn supports_valid_nested_unicode_and_flag_like_entry_points() {
        for path in [
            "main.py",
            "models/analyse_é.py",
            "strategies/model v2.py",
            "models/你好.py",
            "-experiment.PY",
            "nested/-model.py",
        ] {
            let command = ScriptGateCommand::from_relative_entry_point(path).unwrap();

            let absolute = format!("{WORKSPACE_PATH}/{path}");

            assert_eq!(command.relative_entry_point(), path,);

            assert_eq!(command.absolute_entry_point(), absolute.as_str(),);

            assert_eq!(command.argv()[9], absolute.as_str(),);

            assert_eq!(command.argv()[8], script_launcher_source().as_str(),);
        }
    }

    #[test]
    fn rejects_invalid_workspace_entry_points() {
        let invalid = [
            "",
            "main.txt",
            "requirements.txt",
            "/workspace/main.py",
            "/etc/example.py",
            "../main.py",
            "models/../main.py",
            "models/./main.py",
            "models//main.py",
            "models/main.py/",
            "models\\main.py",
            "C:/main.py",
            "main.py\0",
            "main.py\n",
            "main.py ",
            "main.py.",
            "CON.py",
            "models/NUL.py",
            "analyse_e\u{0301}.py",
        ];

        for path in invalid {
            assert_eq!(
                ScriptGateCommand::from_relative_entry_point(path,),
                Err(ScriptGateError::InvalidEntryPoint,),
                "Unexpected accepted entry point: {path:?}",
            );
        }
    }

    #[test]
    fn binds_root_and_nested_entries_from_validated_specifications() {
        for (entry_id, entry_path) in [
            ("main", "main.py"),
            ("empty-file", "empty.py"),
            ("analysis", "models/analyse_é.py"),
        ] {
            let specification =
                fixture_specification(PORTABLE_ARCHIVE, PORTABLE_METADATA, entry_id, entry_path);

            let command = ScriptGateCommand::from_specification(&specification).unwrap();

            assert_eq!(
                command.absolute_entry_point(),
                specification.absolute_entry_point(),
            );

            assert_eq!(command.released_argv(), specification.argv(),);

            assert_eq!(
                command.relative_entry_point(),
                specification.entry_point_path(),
            );
        }
    }

    #[test]
    fn supports_a_different_validated_source_archive() {
        let reference =
            fixture_specification(PORTABLE_ARCHIVE, PORTABLE_METADATA, "main", "main.py");

        let alternate = fixture_specification(
            COMPRESSIBLE_ARCHIVE,
            COMPRESSIBLE_METADATA,
            "repetitive",
            "repetitive.py",
        );

        assert_ne!(reference.source_digest(), alternate.source_digest(),);

        let command = ScriptGateCommand::from_specification(&alternate).unwrap();

        assert_eq!(command.absolute_entry_point(), "/workspace/repetitive.py",);

        assert_eq!(command.released_argv(), alternate.argv(),);
    }

    #[test]
    fn rejects_entry_point_substitution_in_native_command_line() {
        let original = ScriptGateCommand::from_relative_entry_point("models/analyse_é.py").unwrap();

        let substituted = ScriptGateCommand::from_relative_entry_point("main.py").unwrap();

        let original_bytes = encode_argv(&original.argv());

        let substituted_bytes = encode_argv(&substituted.argv());

        assert_eq!(original.verify_command_line(&original_bytes,), Ok(()),);

        assert_eq!(
            original.verify_command_line(&substituted_bytes,),
            Err(ScriptGateError::InvalidCommandLine,),
        );
    }

    #[test]
    fn rejects_interpreter_flag_and_launcher_substitution() {
        let command = ScriptGateCommand::from_relative_entry_point("main.py").unwrap();

        for (position, replacement) in [
            (0, "/usr/bin/python3"),
            (1, "-E"),
            (2, "-s"),
            (5, "-W"),
            (6, "default"),
            (7, "-m"),
            (8, "print('substituted launcher')"),
        ] {
            let mut arguments = command.argv();

            arguments[position] = replacement;

            let document = encode_argv(&arguments);

            assert_eq!(
                command.verify_command_line(&document,),
                Err(ScriptGateError::InvalidCommandLine,),
            );
        }
    }

    #[test]
    fn rejects_malformed_and_oversized_native_command_lines() {
        let command = ScriptGateCommand::from_relative_entry_point("main.py").unwrap();

        let valid = encode_argv(&command.argv());

        let mut truncated = valid.clone();

        truncated.pop();

        let mut extended = valid.clone();

        extended.extend_from_slice(b"unexpected\0");

        let oversized = vec![b'x'; MAX_COMMAND_LINE_BYTES + 1];

        for invalid in [Vec::new(), truncated, extended, oversized] {
            assert_eq!(
                command.verify_command_line(&invalid,),
                Err(ScriptGateError::InvalidCommandLine,),
            );
        }

        assert_eq!(command.verify_command_line(&valid,), Ok(()),);
    }
}
