# Synthetic examples only
These are **not exchange records, not actual contract ISIN mappings, and not official calendars**.
They demonstrate the operator-side mapping and canonical JSON shapes. Never import into a real pilot catalog.
The XETR CSV test is in the C# unit tests. For actual Eurex exports, inspect the official contract
schema and replace every source path/value mapping with verified fields. Do not use the underlying
or product ISIN as the option contract ISIN.
