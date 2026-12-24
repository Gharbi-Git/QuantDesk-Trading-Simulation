use super::contracts::Key;
use crate::runtime::sandbox_specification::STANDARD_SCRIPT_LIMITS as LIMIT;
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Budget {
    pub slots: u32,
    pub per_researcher: u32,
    pub cpu_millicores: u32,
    pub memory_bytes: u64,
    pub writable_bytes: u64,
    pub processes: u32,
    pub output_bytes: u64,
}
impl Budget {
    /// Administrator supplies allocatable capacity AFTER host and preparation reserves.
    pub fn capacity(&self) -> u32 {
        let n = u64::from(self.slots.min(64))
            .min(u64::from(self.cpu_millicores / LIMIT.cpu_millicores))
            .min(self.memory_bytes / LIMIT.memory_bytes)
            .min(self.writable_bytes / LIMIT.writable_bytes)
            .min(u64::from(self.processes / LIMIT.max_processes))
            .min(self.output_bytes / LIMIT.max_output_bytes);
        n as u32
    }
    pub fn valid(&self) -> bool {
        self.slots <= 64
            && self.capacity() > 0
            && self.per_researcher > 0
            && self.per_researcher <= self.slots
    }
}
#[derive(Debug)]
pub struct Reservations {
    budget: Budget,
    active: BTreeMap<Key, (String, String)>,
    uncertain: BTreeSet<Key>,
}
impl Reservations {
    pub fn new(budget: Budget) -> Result<Self, String> {
        if !budget.valid() {
            return Err("invalid capacity budget".into());
        }
        Ok(Self {
            budget,
            active: BTreeMap::new(),
            uncertain: BTreeSet::new(),
        })
    }
    pub fn free(&self) -> u32 {
        self.budget
            .capacity()
            .saturating_sub(self.active.len() as u32)
    }
    pub fn reserve(&mut self, key: &Key, researcher: &str) -> bool {
        self.reserve_environment(key, researcher, "")
    }
    pub fn reserve_environment(&mut self, key: &Key, researcher: &str, environment: &str) -> bool {
        if self.free() == 0
            || self
                .active
                .keys()
                .any(|k| k.execution_id == key.execution_id)
            || self
                .active
                .values()
                .filter(|(u, _)| u.as_str() == researcher)
                .count()
                >= self.budget.per_researcher as usize
        {
            return false;
        }
        self.active
            .insert(key.clone(), (researcher.into(), environment.into()));
        true
    }
    pub fn finish(&mut self, key: &Key, verified: bool) {
        if verified && !self.uncertain.contains(key) {
            self.active.remove(key);
        } else if self.active.contains_key(key) {
            self.uncertain.insert(key.clone());
        }
    }
    pub fn uncertain(&self) -> bool {
        !self.uncertain.is_empty()
    }
    pub fn environment_users(&self, digest: &str) -> usize {
        self.active
            .values()
            .filter(|(_, env)| env == digest)
            .count()
    }
    pub fn active(&self) -> usize {
        self.active.len()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn key(id: &str) -> Key {
        Key {
            execution_id: id.into(),
            attempt_id: "a".into(),
            worker_id: "w".into(),
            fence_generation: 1,
        }
    }
    #[test]
    fn reservations_are_conservative() {
        let mut r = Reservations::new(Budget {
            slots: 8,
            per_researcher: 1,
            cpu_millicores: 3 * LIMIT.cpu_millicores,
            memory_bytes: 2 * LIMIT.memory_bytes,
            writable_bytes: 8 * LIMIT.writable_bytes,
            processes: 256,
            output_bytes: 8 * LIMIT.max_output_bytes,
        })
        .unwrap();
        assert_eq!(r.free(), 2);
        assert!(r.reserve_environment(&key("1"), "u", "env-a"));
        assert_eq!(r.environment_users("env-a"), 1);
        assert!(!r.reserve(&key("2"), "u"));
        assert!(r.reserve(&key("2"), "v"));
        assert_eq!(r.free(), 0);
        r.finish(&key("1"), false);
        r.finish(&key("1"), true);
        assert!(r.uncertain());
        assert_eq!(r.free(), 0);
        assert_eq!(r.environment_users("env-a"), 1);
        r.finish(&key("2"), true);
        assert_eq!(r.free(), 1);
    }
}
