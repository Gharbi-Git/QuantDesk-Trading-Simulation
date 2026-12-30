use std::io::{self, Read};

use quantdesk_strategy_runner::runtime::cgroup_resources::{
    CgroupResourceError, MAX_RESOURCE_DOCUMENT_BYTES, parse_cpu_stat, parse_current_value,
    parse_memory_events, parse_pids_events, read_resource_document,
};

// --------------------------------------------------
// CPU accounting
// --------------------------------------------------

#[test]
fn parses_complete_cpu_accounting() {
    let document = b"\
usage_usec 1500000\n\
user_usec 1000000\n\
system_usec 500000\n\
nr_periods 120\n\
nr_throttled 15\n\
throttled_usec 250000\n\
nr_bursts 0\n\
burst_usec 0\n\
";

    let counters = parse_cpu_stat(document).unwrap();

    assert_eq!(counters.usage_usec, 1_500_000);
    assert_eq!(counters.user_usec, 1_000_000);
    assert_eq!(counters.system_usec, 500_000);

    assert_eq!(counters.nr_periods, Some(120));
    assert_eq!(counters.nr_throttled, Some(15));
    assert_eq!(counters.throttled_usec, Some(250_000));
}

#[test]
fn preserves_absent_cpu_controller_counters() {
    let document = b"\
system_usec 20\n\
usage_usec 100\n\
user_usec 80\n\
future.counter 42\n\
";

    let counters = parse_cpu_stat(document).unwrap();

    assert_eq!(counters.usage_usec, 100);
    assert_eq!(counters.nr_periods, None);
    assert_eq!(counters.nr_throttled, None);
    assert_eq!(counters.throttled_usec, None);
}

// --------------------------------------------------
// Memory accounting
// --------------------------------------------------

#[test]
fn parses_complete_memory_events() {
    let document = b"\
low 1\n\
high 2\n\
max 3\n\
oom 4\n\
oom_kill 5\n\
oom_group_kill 6\n\
";

    let events = parse_memory_events(document).unwrap();

    assert_eq!(events.low, 1);
    assert_eq!(events.high, 2);
    assert_eq!(events.max, 3);
    assert_eq!(events.oom, 4);
    assert_eq!(events.oom_kill, 5);
    assert_eq!(events.oom_group_kill, Some(6));
}

#[test]
fn accepts_memory_events_without_optional_group_counter() {
    let document = b"\
low 0\n\
high 0\n\
max 10\n\
oom 2\n\
oom_kill 1\n\
";

    let events = parse_memory_events(document).unwrap();

    assert_eq!(events.max, 10);
    assert_eq!(events.oom, 2);
    assert_eq!(events.oom_kill, 1);
    assert_eq!(events.oom_group_kill, None);
}

// --------------------------------------------------
// PID and current-value accounting
// --------------------------------------------------

#[test]
fn parses_pid_limit_events() {
    let events = parse_pids_events(b"max 17\nfuture_counter 3\n").unwrap();

    assert_eq!(events.max, 17);

    let zero = parse_pids_events(b"max 0\n").unwrap();

    assert_eq!(zero.max, 0);
}

#[test]
fn parses_exact_unsigned_current_values() {
    assert_eq!(parse_current_value(b"0\n").unwrap(), 0,);

    assert_eq!(parse_current_value(b"1073741824\n").unwrap(), 1_073_741_824,);

    assert_eq!(parse_current_value(b"32\n").unwrap(), 32,);

    assert_eq!(
        parse_current_value(b"18446744073709551615\n",).unwrap(),
        u64::MAX,
    );
}

// --------------------------------------------------
// Fail-closed parsing
// --------------------------------------------------

#[test]
fn rejects_malformed_current_values() {
    let invalid: &[&[u8]] = &[
        b"",
        b"\n",
        b"32",
        b"32\n\n",
        b"32\r\n",
        b" 32\n",
        b"32 \n",
        b"+32\n",
        b"-1\n",
        b"01\n",
        b"1.5\n",
        b"max\n",
        b"18446744073709551616\n",
        b"32\n64\n",
    ];

    for document in invalid {
        assert!(
            parse_current_value(document).is_err(),
            "Accepted invalid value: {document:?}",
        );
    }
}

#[test]
fn rejects_malformed_flat_counter_records() {
    let invalid: &[&[u8]] = &[
        b"",
        b"\n",
        b"max",
        b"max\n",
        b"max 1",
        b"max  1\n",
        b"max\t1\n",
        b"max 1 \n",
        b"max -1\n",
        b"max +1\n",
        b"max 01\n",
        b"max 1\r\n",
        b"max 1\n\n",
        b"max 1\nUnknown 2\n",
        b"max 1\n../invalid 2\n",
        b"max 18446744073709551616\n",
        b"max 1\nfuture_counter invalid\n",
    ];

    for document in invalid {
        assert!(
            parse_pids_events(document).is_err(),
            "Accepted invalid record: {document:?}",
        );
    }
}

#[test]
fn rejects_duplicate_known_and_unknown_counters() {
    assert_eq!(
        parse_pids_events(b"max 1\nmax 2\n",).unwrap_err(),
        CgroupResourceError::DuplicateKey,
    );

    assert_eq!(
        parse_pids_events(b"max 1\nfuture 2\nfuture 3\n",).unwrap_err(),
        CgroupResourceError::DuplicateKey,
    );
}

#[test]
fn rejects_missing_required_counters() {
    assert_eq!(
        parse_cpu_stat(b"user_usec 1\nsystem_usec 2\n",).unwrap_err(),
        CgroupResourceError::MissingKey("usage_usec"),
    );

    assert_eq!(
        parse_cpu_stat(b"usage_usec 3\nuser_usec 1\n",).unwrap_err(),
        CgroupResourceError::MissingKey("system_usec"),
    );

    assert_eq!(
        parse_memory_events(b"low 0\nhigh 0\nmax 0\noom 0\n",).unwrap_err(),
        CgroupResourceError::MissingKey("oom_kill"),
    );

    assert_eq!(
        parse_pids_events(b"future_counter 0\n",).unwrap_err(),
        CgroupResourceError::MissingKey("max"),
    );
}

#[test]
fn rejects_invalid_document_encoding() {
    assert_eq!(
        parse_current_value(&[0xff, b'\n'],).unwrap_err(),
        CgroupResourceError::InvalidEncoding,
    );

    assert_eq!(
        parse_pids_events(b"max 0\n\xff 2\n",).unwrap_err(),
        CgroupResourceError::InvalidEncoding,
    );
}

// --------------------------------------------------
// Bounded reading
// --------------------------------------------------

#[test]
fn enforces_resource_document_size_limit() {
    let maximum = vec![b'x'; MAX_RESOURCE_DOCUMENT_BYTES];

    assert_eq!(
        read_resource_document(maximum.as_slice(),).unwrap().len(),
        MAX_RESOURCE_DOCUMENT_BYTES,
    );

    let excessive = vec![b'x'; MAX_RESOURCE_DOCUMENT_BYTES + 1];

    assert_eq!(
        read_resource_document(excessive.as_slice(),).unwrap_err(),
        CgroupResourceError::DocumentTooLarge,
    );

    assert_eq!(
        parse_cpu_stat(excessive.as_slice(),).unwrap_err(),
        CgroupResourceError::DocumentTooLarge,
    );

    // Infinite input must also remain bounded.
    assert_eq!(
        read_resource_document(io::repeat(b'x'),).unwrap_err(),
        CgroupResourceError::DocumentTooLarge,
    );
}

#[test]
fn preserves_resource_read_failure() {
    struct BrokenReader;

    impl Read for BrokenReader {
        fn read(&mut self, _buffer: &mut [u8]) -> io::Result<usize> {
            Err(io::Error::other("Test resource read failure"))
        }
    }

    assert_eq!(
        read_resource_document(BrokenReader).unwrap_err(),
        CgroupResourceError::ReadFailed,
    );
}

// --------------------------------------------------
// Genuine Linux kernel resource observation
// --------------------------------------------------

#[cfg(target_os = "linux")]
#[test]
#[ignore = "requires host cgroup namespace and resource controllers"]
fn observes_native_resource_counters() {
    use std::time::{Duration, Instant};

    use quantdesk_strategy_runner::runtime::cgroup_observer::{CgroupObserver, CgroupPath};

    // Use the same membership discovery approach
    // as the existing native observer acceptance.
    let membership = std::fs::read_to_string("/proc/self/cgroup").unwrap();

    let mut entries = membership
        .lines()
        .filter_map(|line| line.strip_prefix("0::"));

    let value = entries.next().expect("Missing cgroup v2 membership");

    assert!(entries.next().is_none(), "Ambiguous cgroup membership",);

    let path = CgroupPath::new(value).unwrap();

    println!("NATIVE_CGROUP_PATH={}", path.as_str());

    let observer = CgroupObserver::open(path).unwrap();

    let events = observer.observe().unwrap();

    assert!(events.populated());
    assert!(!events.frozen());

    // First native resource observation.
    let first = observer.observe_resources().unwrap();

    assert!(first.observed_until >= first.observed_from,);

    assert!(first.counters.cpu.usage_usec > 0,);

    assert!(first.counters.memory_current_bytes > 0,);

    assert!(first.counters.pids_current > 0,);

    println!("PASS real CPU accounting observed");
    println!("PASS real memory accounting observed");
    println!("PASS real PID accounting observed");

    println!("FIRST_RESOURCE_COUNTERS={:?}", first.counters,);

    // Small bounded CPU workload.
    let work_deadline = Instant::now() + Duration::from_millis(100);

    while Instant::now() < work_deadline {
        std::hint::spin_loop();
    }

    // Second observation of the same pinned cgroup.
    let second = observer.observe_resources().unwrap();

    assert!(second.observed_from >= first.observed_until,);

    assert!(second.observed_until >= second.observed_from,);

    // Cumulative CPU counters must not regress.
    assert!(second.counters.cpu.usage_usec >= first.counters.cpu.usage_usec,);

    assert!(second.counters.cpu.user_usec >= first.counters.cpu.user_usec,);

    assert!(second.counters.cpu.system_usec >= first.counters.cpu.system_usec,);

    // Cumulative memory and PID events
    // must not regress.
    assert!(second.counters.memory_events.oom_kill >= first.counters.memory_events.oom_kill,);

    assert!(second.counters.pids_events.max >= first.counters.pids_events.max,);

    assert!(second.counters.pids_current > 0,);

    // Memory and PID gauges are not required
    // to increase monotonically.
    println!("SECOND_RESOURCE_COUNTERS={:?}", second.counters,);

    println!(
        "CPU_DELTA_USEC={}",
        second.counters.cpu.usage_usec - first.counters.cpu.usage_usec,
    );

    println!("PASS repeated identity-checked observation",);

    println!("PASS cumulative counter consistency",);

    println!("M05_E61_NATIVE_RESOURCE_OBSERVATION_OK",);
}
