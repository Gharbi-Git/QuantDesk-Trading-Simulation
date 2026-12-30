#pragma once
#include "quantdesk/exchange/exchange.hpp"
#include <filesystem>
#include <functional>
#include <memory>
#include <optional>
#include <string>
#include <vector>

namespace quantdesk::exchange {
// V4 records definitive atomic domain decisions. Only Accepted authorizes a trade.
enum class CommandOutcome { Accepted = 0, DomainRejected = 1, NumericRejected = 2 };
// Durable receipt; delivery IDs are derived separately from the bound epoch.
struct CommandReceipt {
    std::int64_t command_sequence;
    std::optional<SubmitResult> submission;
    CommandOutcome outcome = CommandOutcome::Accepted;
};
enum class JournalMode { CreateNew, OpenExisting };
// V2/V3 retain historical semantics. V4 adds definitive domain outcomes.
enum class JournalFormat { EpochV2, TimestampedV3, OutcomesV4 };
// Separate Arena journal header; V4 framing and outcomes, but not a V4 journal.
// Immutable scope must be supplied identically on restart by a trusted caller.
struct ArenaJournalScope {
    std::string session_id, first_account_id, second_account_id;
    std::int64_t starts_at_utc_unix_micros, ends_at_utc_unix_micros;
    // Both empty for Arena1. Both required for Arena2 (single funded instrument).
    std::string liquidity_account_id{}, liquidity_instrument_id{};
    // Explicit opt-in to a separate Arena3 journal. Native tests/review only
    // until transport and financial consumers support immediate orders.
    bool immediate_orders_enabled = false;
};
using ArenaClock = std::function<std::int64_t()>; // trusted test seam; empty uses system UTC

enum class DeliveryKind { RegisterBook, Submit, Cancel };
struct DeliveredFill {
    std::string execution_id;
    Execution execution;
    // Absent for V2 historical fills. V3 records UTC Unix microseconds.
    std::optional<std::int64_t> execution_time_utc_unix_micros;
};
struct DeliveryRecord {
    std::int64_t command_sequence;
    std::string command_id;
    DeliveryKind kind;
    BookKey key;
    std::string order_id, account_id;
    std::optional<LimitOrderRequest> request; // only Submit
    std::optional<OrderState> state; // only Submit
    Quantity filled_quantity, open_quantity; // only Submit
    std::vector<DeliveredFill> fills;
    CommandOutcome outcome = CommandOutcome::Accepted;
};
struct DeliveryBatch {
    std::string journal_epoch;
    std::int64_t high_watermark;
    std::vector<DeliveryRecord> records;
};
// One writer, exclusive OS file lock. All calls must be externally serialized.
// A persistence/unknown internal failure poisons this instance until restart.
class DurableExchange final {
public:
    DurableExchange(const std::filesystem::path& path, JournalMode mode,
                    std::size_t byte_limit = 64 * 1024 * 1024);
    // Version 2: binds an externally provisioned UUIDv4 to the journal header.
    // Both CreateNew and OpenExisting must supply the same epoch.
    DurableExchange(const std::filesystem::path& path, JournalMode mode,
                    const std::string& journal_epoch, std::size_t byte_limit = 64 * 1024 * 1024);
    // Explicit V3/V4 opt-in. Never reopen another format or reuse its epoch.
    DurableExchange(const std::filesystem::path& path, JournalMode mode,
                    const std::string& journal_epoch, JournalFormat format,
                    std::size_t byte_limit = 64 * 1024 * 1024);
    // Arena-only review constructor, not wired to the existing exchange transport.
    // New submits outside [start,end) are durable, effect-free domain rejections.
    // Existing exact command retries return the original receipt, even after expiry.
    DurableExchange(const std::filesystem::path& path, JournalMode mode,
                    const std::string& journal_epoch, ArenaJournalScope scope,
                    std::size_t byte_limit = 64 * 1024 * 1024, ArenaClock clock = {});
    ~DurableExchange();
    DurableExchange(const DurableExchange&) = delete;
    DurableExchange& operator=(const DurableExchange&) = delete;
    [[nodiscard]] CommandReceipt register_book(const std::string& command_id, const BookKey& key);
    [[nodiscard]] CommandReceipt submit(const std::string& command_id, const LimitOrderRequest& request);
    [[nodiscard]] CommandReceipt expire_submission(const std::string& command_id, const LimitOrderRequest& request);
    [[nodiscard]] CommandReceipt cancel(const std::string& command_id, const BookKey& key,
                                         const std::string& order_id, const std::string& account_id);
    [[nodiscard]] std::optional<CommandReceipt> receipt(const std::string& command_id) const;
    // Pull committed decisions after a consumer-owned durable cursor (0 = start).
    // V4 includes rejections. Consumers MUST check outcome before any effect.
    // Non-mutating; replay returns the same IDs. V1 journals cannot deliver.
    [[nodiscard]] DeliveryBatch delivery_after(const std::string& expected_epoch,
                                               std::int64_t after_sequence,
                                               std::size_t max_commands = 64) const;
    // Arena-only terminal seal. Requires expired window and no resting orders.
    // Persisted under the same journal lock; exact retries remain readable.
    // Authenticated transport only: irreversible submission fence; cancellation and replay remain available.
    [[nodiscard]] std::int64_t freeze_arena();
    [[nodiscard]] std::optional<std::int64_t> arena_frozen_at() const;
    [[nodiscard]] std::int64_t seal_arena();
    [[nodiscard]] std::optional<std::int64_t> arena_sealed_at() const;
    [[nodiscard]] const Exchange& view() const; // borrowed, never use across commands or failure
    [[nodiscard]] bool healthy() const noexcept;
private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
}
