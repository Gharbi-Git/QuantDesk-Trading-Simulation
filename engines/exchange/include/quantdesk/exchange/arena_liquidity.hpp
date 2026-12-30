#pragma once
#include "quantdesk/exchange/order.hpp"
#include <cstddef>
#include <cstdint>
#include <vector>

namespace quantdesk::exchange::arena {
// Review-only model v1. Prices and gross cash budgets use the native 1/10000 USD unit.
// All distances are integer ticks. No IO, identity, reservation or submission side effects.
inline constexpr std::int64_t liquidity_max_ticks = 1'000'000'000'000LL;
inline constexpr Price liquidity_max_tick_size = 1'000'000;
inline constexpr Quantity liquidity_max_inventory = 1'000'000'000;
inline constexpr std::size_t liquidity_max_steps = 100'000;

struct ReferencePathConfig {
    Price tick_size;
    std::int64_t initial_ticks, min_ticks, max_ticks, max_move_ticks;
    std::uint64_t seed;
};
// Returns exactly count prices, including the initial price at index zero.
// Bounded synthetic random walk; same config and seed => same prefix on all platforms.
[[nodiscard]] std::vector<Price> reference_path(const ReferencePathConfig& config, std::size_t count);

struct LiquidityConfig {
    Price tick_size;
    std::int64_t half_spread_ticks, level_spacing_ticks;
    std::size_t levels;
    Quantity quantity_per_level, target_inventory, max_inventory;
    Quantity shares_per_skew_tick;
    std::int64_t max_skew_ticks;
};
struct LiquiditySnapshot {
    Price allocated_available_cash; // per instrument; never reuse this budget across instruments
    Quantity total_shares, available_shares; // settled shares; available excludes other reservations
};
struct Quote {
    Side side;
    Price price;
    Quantity quantity;
    bool operator==(const Quote&) const = default;
};
struct QuotePlan {
    Price reference;
    std::int64_t skew_ticks;
    std::vector<Quote> bids, asks; // best price first, no zero-size quotes
    Price bid_notional;
    Quantity bid_quantity, ask_quantity;
    bool operator==(const QuotePlan&) const = default;
};
// Requires no outstanding maker buy exposure on this instrument. In integration, old
// quotes must be cancelled and fully reconciled before reading the locked snapshot.
// Budget is gross notional (no fees); planning does NOT reserve cash or shares.
[[nodiscard]] QuotePlan plan_quotes(const LiquidityConfig& config, Price reference,
                                    const LiquiditySnapshot& snapshot);
}
