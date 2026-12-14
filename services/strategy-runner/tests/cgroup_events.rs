use std::io::{self, Read};

use quantdesk_strategy_runner::runtime::cgroup_events::{
    CgroupEventsError, MAX_CGROUP_EVENTS_BYTES, parse_cgroup_events, read_cgroup_events,
};

#[test]
fn accepts_empty_cgroup() {
    let events = parse_cgroup_events(b"populated 0\nfrozen 0\n").unwrap();

    assert!(!events.populated());
    assert!(!events.frozen());
}

#[test]
fn accepts_populated_cgroup() {
    let events = parse_cgroup_events(b"populated 1\nfrozen 0\n").unwrap();

    assert!(events.populated());
    assert!(!events.frozen());
}

#[test]
fn frozen_does_not_imply_empty() {
    let events = parse_cgroup_events(b"populated 1\nfrozen 1\n").unwrap();

    assert!(events.populated());
    assert!(events.frozen());
}

#[test]
fn accepts_empty_frozen_cgroup() {
    let events = parse_cgroup_events(b"populated 0\nfrozen 1\n").unwrap();

    assert!(!events.populated());
    assert!(events.frozen());
}

#[test]
fn accepts_reordered_and_future_numeric_fields() {
    let events = parse_cgroup_events(b"future_counter 42\nfrozen 0\npopulated 1\n").unwrap();

    assert!(events.populated());
    assert!(!events.frozen());
}

#[test]
fn rejects_missing_required_fields() {
    assert_eq!(
        parse_cgroup_events(b"frozen 0\n"),
        Err(CgroupEventsError::MissingPopulated),
    );

    assert_eq!(
        parse_cgroup_events(b"populated 0\n"),
        Err(CgroupEventsError::MissingFrozen),
    );
}

#[test]
fn rejects_duplicate_fields() {
    for document in [
        "populated 0\npopulated 1\nfrozen 0\n",
        "populated 0\npopulated 0\nfrozen 0\n",
        "populated 0\nfrozen 0\nfrozen 1\n",
        "populated 0\nfrozen 0\nextra 1\nextra 2\n",
    ] {
        assert_eq!(
            parse_cgroup_events(document.as_bytes()),
            Err(CgroupEventsError::DuplicateKey),
        );
    }
}

#[test]
fn rejects_invalid_boolean_values() {
    for value in [2, 3, 255, u64::MAX] {
        let document = format!("populated {value}\nfrozen 0\n");

        assert_eq!(
            parse_cgroup_events(document.as_bytes()),
            Err(CgroupEventsError::InvalidPopulated),
        );

        let document = format!("populated 0\nfrozen {value}\n");

        assert_eq!(
            parse_cgroup_events(document.as_bytes()),
            Err(CgroupEventsError::InvalidFrozen),
        );
    }
}

#[test]
fn rejects_malformed_and_truncated_documents() {
    for document in [
        "",
        "\n",
        "populated 0\nfrozen 0",
        "populated\t0\nfrozen 0\n",
        "populated  0\nfrozen 0\n",
        " populated 0\nfrozen 0\n",
        "populated 0 \nfrozen 0\n",
        "populated 00\nfrozen 0\n",
        "populated +0\nfrozen 0\n",
        "populated -1\nfrozen 0\n",
        "populated true\nfrozen 0\n",
        "populated 0\nfrozen 0\n\n",
        "populated 0\nfrozen 0\nextra\n",
        "populated 0\r\nfrozen 0\r\n",
        "populated 0\nfrozen 0\nBad_key 1\n",
        "populated 0\nfrozen 0\nextra 18446744073709551616\n",
    ] {
        assert!(
            parse_cgroup_events(document.as_bytes()).is_err(),
            "Accepted malformed document: {document:?}",
        );
    }

    assert_eq!(
        parse_cgroup_events(&[0xff, b'\n']),
        Err(CgroupEventsError::InvalidEncoding),
    );
}

#[test]
fn rejects_oversized_evidence() {
    let document = vec![b'x'; MAX_CGROUP_EVENTS_BYTES + 1];

    assert_eq!(
        parse_cgroup_events(&document),
        Err(CgroupEventsError::DocumentTooLarge),
    );
}

#[test]
fn accepts_valid_reader() {
    let document = b"populated 0\nfrozen 0\n";

    let events = read_cgroup_events(&document[..]).unwrap();

    assert!(!events.populated());
    assert!(!events.frozen());
}

#[test]
fn bounds_continuous_reader() {
    // An unbounded reader must not cause an
    // unlimited memory allocation.
    let reader = io::repeat(b'x');

    assert_eq!(
        read_cgroup_events(reader),
        Err(CgroupEventsError::DocumentTooLarge),
    );
}

#[test]
fn propagates_read_failure() {
    struct FailingReader;

    impl Read for FailingReader {
        fn read(&mut self, _buffer: &mut [u8]) -> io::Result<usize> {
            Err(io::Error::other("simulated kernel read failure"))
        }
    }

    assert_eq!(
        read_cgroup_events(FailingReader),
        Err(CgroupEventsError::ReadFailed),
    );
}
