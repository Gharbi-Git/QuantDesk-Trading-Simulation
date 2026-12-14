//! Unicode 16.0.0 full default case folding.
//!
//! Uses the same authoritative Unicode table as M03.
//! No operating-system-specific case conversion is used.

use std::collections::BTreeMap;
use std::sync::OnceLock;

pub const UNICODE_VERSION: &str = "16.0.0";

const EXPECTED_MAPPING_COUNT: usize = 1557;

const CASE_FOLDING_TABLE: &str = include_str!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../apps/api/src/QuantDesk.Modules/",
    "StrategyRegistry/Domain/Rules/Unicode/",
    "CaseFolding-16.0.0.txt"
));

static MAPPINGS: OnceLock<BTreeMap<char, String>> = OnceLock::new();

pub fn fold(value: &str) -> String {
    let mappings = MAPPINGS.get_or_init(load_mappings);

    let mut result = String::with_capacity(value.len());

    for character in value.chars() {
        match mappings.get(&character) {
            Some(replacement) => {
                result.push_str(replacement);
            }

            None => {
                result.push(character);
            }
        }
    }

    result
}

fn parse_code_point(value: &str) -> char {
    let code_point =
        u32::from_str_radix(value.trim(), 16).expect("Invalid Unicode case-folding code point.");

    char::from_u32(code_point).expect("Invalid Unicode scalar value.")
}

fn load_mappings() -> BTreeMap<char, String> {
    let mut lines = CASE_FOLDING_TABLE.lines();

    assert_eq!(
        lines.next(),
        Some("# CaseFolding-16.0.0.txt"),
        "Unexpected Unicode case-folding table version."
    );

    let mut mappings = BTreeMap::new();
    let mut reached_end = false;

    for line in lines {
        if line.trim() == "# EOF" {
            reached_end = true;
            continue;
        }

        let data = line.split('#').next().unwrap_or_default().trim();

        if data.is_empty() {
            continue;
        }

        assert!(!reached_end, "Unexpected data after Unicode table EOF.");

        let fields: Vec<&str> = data.split(';').map(str::trim).collect();

        assert!(fields.len() >= 3, "Invalid Unicode case-folding entry.");

        match fields[1] {
            // Full default folding uses common and
            // full mappings, exactly like M03.
            "C" | "F" => {}

            // Ignore simple and Turkic mappings.
            "S" | "T" => continue,

            _ => {
                panic!("Unknown Unicode mapping status.");
            }
        }

        let source = parse_code_point(fields[0]);

        let replacement: String = fields[2].split_whitespace().map(parse_code_point).collect();

        assert!(!replacement.is_empty(), "Empty Unicode replacement.");

        assert!(
            mappings.insert(source, replacement).is_none(),
            "Duplicate Unicode case-folding mapping."
        );
    }

    assert!(reached_end, "Unicode case-folding table is incomplete.");

    assert_eq!(
        mappings.len(),
        EXPECTED_MAPPING_COUNT,
        "Unexpected Unicode mapping count."
    );

    mappings
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn unicode_version_is_pinned() {
        assert_eq!(UNICODE_VERSION, "16.0.0");
    }

    #[test]
    fn authoritative_table_is_complete() {
        assert_eq!(load_mappings().len(), EXPECTED_MAPPING_COUNT);
    }

    #[test]
    fn matches_m03_case_folding_examples() {
        let cases = [
            ("MAIN.PY", "main.py"),
            ("Straße", "strasse"),
            ("STRAẞE", "strasse"),
            ("\u{03A3}", "\u{03C3}"),
            ("\u{03C2}", "\u{03C3}"),
            ("\u{FB01}le.py", "file.py"),
            ("\u{0130}", "i\u{0307}"),
            ("\u{0131}", "\u{0131}"),
            ("\u{212A}", "k"),
            ("\u{017F}", "s"),
            ("\u{10400}", "\u{10428}"),
            ("\u{1C89}", "\u{1C8A}"),
            ("123_-.", "123_-."),
            ("", ""),
        ];

        for (input, expected) in cases {
            assert_eq!(fold(input), expected, "Unexpected folding for {input:?}");
        }
    }

    #[test]
    fn folding_is_idempotent() {
        let value = fold("Straße_Σ_ﬁ");

        assert_eq!(fold(&value), value);
    }

    #[test]
    fn folding_preserves_accents() {
        assert_ne!(fold("Cafe"), fold("Café"));
    }

    #[test]
    fn folding_does_not_use_turkic_rules() {
        assert_eq!(fold("I"), "i");
        assert_ne!(fold("I"), fold("\u{0131}"));
    }
}
