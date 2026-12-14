//! Portable workspace path validation.
//!
//! Mirrors the existing M03 WorkspacePathRules policy.
//! Paths are logical relative paths, not host paths.

use std::error::Error;
use std::fmt;

use unicode_normalization::is_nfc;

pub const MAX_NAME_UTF16_UNITS: usize = 120;
pub const MAX_SEGMENT_BYTES: usize = 128;
pub const MAX_PATH_BYTES: usize = 512;
pub const MAX_PATH_DEPTH: usize = 16;

const FORBIDDEN_CHARACTERS: &str = "<>:\"/\\|?*";

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WorkspacePathError {
    message: &'static str,
}

impl WorkspacePathError {
    fn new(message: &'static str) -> Self {
        Self { message }
    }
}

impl fmt::Display for WorkspacePathError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str(self.message)
    }
}

impl Error for WorkspacePathError {}

pub type WorkspacePathResult<T> = Result<T, WorkspacePathError>;

pub fn validate_name(name: &str) -> WorkspacePathResult<()> {
    require(
        !name.is_empty()
            && !name.chars().all(char::is_whitespace)
            && name.encode_utf16().count() <= MAX_NAME_UTF16_UNITS,
        "Invalid workspace name length.",
    )?;

    require(
        name.trim() == name,
        "Workspace name contains surrounding whitespace.",
    )?;

    require(
        name != "." && name != ".." && !name.ends_with('.') && !name.ends_with(' '),
        "Invalid workspace name.",
    )?;

    require(
        !name.chars().any(|character| {
            character < '\u{0020}'
                || character == '\u{007F}'
                || FORBIDDEN_CHARACTERS.contains(character)
        }),
        "Workspace name contains forbidden characters.",
    )?;

    require(
        name.len() <= MAX_SEGMENT_BYTES,
        "Workspace name exceeds its UTF-8 byte limit.",
    )?;

    require(
        is_nfc(name),
        "Workspace name must use Unicode NFC normalization.",
    )?;

    require(!is_reserved_name(name), "Workspace name is reserved.")?;

    Ok(())
}

pub fn validate_relative_path(path: &str) -> WorkspacePathResult<()> {
    require(!path.is_empty(), "A relative workspace path is required.")?;

    require(
        path.len() <= MAX_PATH_BYTES,
        "Workspace path exceeds its UTF-8 byte limit.",
    )?;

    require(
        path.split('/').count() <= MAX_PATH_DEPTH,
        "Workspace path exceeds its maximum depth.",
    )?;

    for segment in path.split('/') {
        validate_name(segment)?;
    }

    Ok(())
}

pub fn is_python_filename(name: &str) -> bool {
    name.as_bytes()
        .get(name.len().saturating_sub(3)..)
        .is_some_and(|suffix| suffix.eq_ignore_ascii_case(b".py"))
}

fn is_reserved_name(name: &str) -> bool {
    let base_name = name
        .split('.')
        .next()
        .unwrap_or_default()
        .trim_end_matches(' ');

    let uppercase = base_name.to_ascii_uppercase();

    if matches!(
        uppercase.as_str(),
        "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
    ) {
        return true;
    }

    let suffix = uppercase
        .strip_prefix("COM")
        .or_else(|| uppercase.strip_prefix("LPT"));

    suffix.is_some_and(|value| {
        matches!(
            value,
            "1" | "2"
                | "3"
                | "4"
                | "5"
                | "6"
                | "7"
                | "8"
                | "9"
                | "\u{00B9}"
                | "\u{00B2}"
                | "\u{00B3}"
        )
    })
}

fn require(condition: bool, message: &'static str) -> WorkspacePathResult<()> {
    if condition {
        Ok(())
    } else {
        Err(WorkspacePathError::new(message))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normalization_version_is_pinned() {
        assert_eq!(unicode_normalization::UNICODE_VERSION, (16, 0, 0));
    }

    #[test]
    fn accepts_valid_portable_names() {
        for name in [
            "main.py",
            "pricing.PY",
            "requirements.txt",
            ".gitignore",
            "model v2.py",
            "analyse_é.py",
            "你好.py",
            "model-data",
            "COM0",
            "COM10",
            "LPT10.txt",
        ] {
            assert!(
                validate_name(name).is_ok(),
                "Unexpected rejection: {name:?}"
            );
        }
    }

    #[test]
    fn rejects_empty_or_whitespace_names() {
        for name in ["", " ", "\t", "\u{00A0}"] {
            assert!(validate_name(name).is_err());
        }
    }

    #[test]
    fn rejects_surrounding_whitespace() {
        for name in [" main.py", "main.py ", "\u{00A0}main.py", "main.py\u{2003}"] {
            assert!(validate_name(name).is_err());
        }
    }

    #[test]
    fn rejects_dot_segments_and_trailing_periods() {
        for name in [".", "..", "main.py.", "..."] {
            assert!(validate_name(name).is_err());
        }
    }

    #[test]
    fn rejects_forbidden_filename_characters() {
        for character in FORBIDDEN_CHARACTERS.chars() {
            let name = format!("file{character}.py");

            assert!(validate_name(&name).is_err());
        }
    }

    #[test]
    fn rejects_ascii_control_characters() {
        for character in '\u{0000}'..='\u{001F}' {
            let name = format!("file{character}.py");

            assert!(validate_name(&name).is_err());
        }

        assert!(validate_name("file\u{007F}.py").is_err());
    }

    #[test]
    fn rejects_reserved_device_names() {
        for name in [
            "CON",
            "con.py",
            "PRN.txt",
            "aux",
            "NUL.csv",
            "CONIN$",
            "conout$.txt",
            "COM1",
            "com9.py",
            "LPT1",
            "lpt9.txt",
            "COM\u{00B9}",
            "COM\u{00B2}.py",
            "LPT\u{00B3}.txt",
            "CON .txt",
        ] {
            assert!(
                validate_name(name).is_err(),
                "Unexpected acceptance: {name:?}"
            );
        }
    }

    #[test]
    fn rejects_non_nfc_names() {
        assert!(validate_name("analyse_e\u{0301}.py").is_err());

        assert!(validate_name("analyse_é.py").is_ok());
    }

    #[test]
    fn accepts_maximum_ascii_name_length() {
        assert!(validate_name(&"a".repeat(120)).is_ok());
    }

    #[test]
    fn rejects_excessive_utf16_name_length() {
        assert!(validate_name(&"a".repeat(121)).is_err());
    }

    #[test]
    fn enforces_utf8_segment_limit() {
        assert!(validate_name(&"é".repeat(64)).is_ok());

        assert!(validate_name(&"é".repeat(65)).is_err());
    }

    #[test]
    fn accepts_nested_relative_path() {
        assert!(validate_relative_path("research/models/pricing.py").is_ok());
    }

    #[test]
    fn rejects_absolute_paths() {
        for path in [
            "/main.py",
            "C:/main.py",
            "C:\\main.py",
            "\\\\server\\share\\main.py",
        ] {
            assert!(validate_relative_path(path).is_err());
        }
    }

    #[test]
    fn rejects_traversal_paths() {
        for path in [
            "../main.py",
            "src/../main.py",
            "./main.py",
            "src/./main.py",
            "src\\..\\main.py",
        ] {
            assert!(validate_relative_path(path).is_err());
        }
    }

    #[test]
    fn rejects_empty_path_segments() {
        for path in ["", "src//main.py", "src/", "//main.py"] {
            assert!(validate_relative_path(path).is_err());
        }
    }

    #[test]
    fn enforces_path_byte_limit() {
        let segment = "a".repeat(120);

        let prefix = [
            segment.as_str(),
            segment.as_str(),
            segment.as_str(),
            segment.as_str(),
        ]
        .join("/");

        let exact = format!("{prefix}/{}", "b".repeat(28));

        assert_eq!(exact.len(), 512);

        assert!(validate_relative_path(&exact).is_ok());

        let oversized = format!("{exact}b");

        assert!(validate_relative_path(&oversized).is_err());
    }

    #[test]
    fn enforces_path_depth() {
        let valid = ["a"; 16].join("/");
        let invalid = ["a"; 17].join("/");

        assert!(validate_relative_path(&valid).is_ok());
        assert!(validate_relative_path(&invalid).is_err());
    }

    #[test]
    fn python_extension_is_case_insensitive() {
        for name in ["main.py", "main.PY", "main.Py", "main.pY", "analyse_é.py"] {
            assert!(is_python_filename(name));
        }

        for name in [
            "",
            "py",
            "main.py.txt",
            "main.pyw",
            "requirements.txt",
            "你好",
        ] {
            assert!(!is_python_filename(name));
        }
    }
}
