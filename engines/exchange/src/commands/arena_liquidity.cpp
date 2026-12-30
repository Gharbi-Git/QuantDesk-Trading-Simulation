#include "quantdesk/exchange/arena_liquidity.hpp"
#include <algorithm>
#include <limits>
#include <stdexcept>

namespace quantdesk::exchange::arena {
namespace {
void require(bool valid, const char* message) {
    if (!valid) throw std::invalid_argument(message);
}
void validate_tick(Price tick) {
    require(tick > 0 && tick <= liquidity_max_tick_size, "Unsupported tick size");
}
// SplitMix64 unsigned arithmetic is defined modulo 2^64, independent of stdlib RNGs.
std::uint64_t next(std::uint64_t& state) {
    auto z = (state += 0x9e3779b97f4a7c15ULL);
    z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9ULL;
    z = (z ^ (z >> 27)) * 0x94d049bb133111ebULL;
    return z ^ (z >> 31);
}
}
std::vector<Price> reference_path(const ReferencePathConfig& c, std::size_t count) {
    validate_tick(c.tick_size);
    require(c.min_ticks > 0 && c.min_ticks <= c.initial_ticks &&
        c.initial_ticks <= c.max_ticks && c.max_ticks <= liquidity_max_ticks,
        "Invalid reference bounds");
    require(c.max_move_ticks >= 0 && c.max_move_ticks <= liquidity_max_ticks,
        "Invalid reference step");
    require(count > 0 && count <= liquidity_max_steps, "Invalid path length");
    auto state = c.seed;
    auto ticks = c.initial_ticks;
    std::vector<Price> result;
    result.reserve(count);
    result.push_back(ticks * c.tick_size);
    for (std::size_t i = 1; i < count; ++i) {
        const auto width = static_cast<std::uint64_t>(2 * c.max_move_ticks + 1);
        const auto move = static_cast<std::int64_t>(next(state) % width) - c.max_move_ticks;
        ticks = std::clamp(ticks + move, c.min_ticks, c.max_ticks);
        result.push_back(ticks * c.tick_size);
    }
    return result;
}
QuotePlan plan_quotes(const LiquidityConfig& c, Price reference, const LiquiditySnapshot& s) {
    validate_tick(c.tick_size);
    require(reference > 0 && reference % c.tick_size == 0 &&
        reference / c.tick_size <= liquidity_max_ticks, "Invalid reference price");
    require(c.half_spread_ticks > 0 && c.half_spread_ticks <= 1'000'000 &&
        c.level_spacing_ticks > 0 && c.level_spacing_ticks <= 1'000'000 &&
        c.levels > 0 && c.levels <= 32, "Invalid quote ladder");
    require(c.max_inventory > 0 && c.max_inventory <= liquidity_max_inventory &&
        c.target_inventory >= 0 && c.target_inventory <= c.max_inventory &&
        c.quantity_per_level > 0 && c.quantity_per_level <= liquidity_max_inventory &&
        c.shares_per_skew_tick > 0 && c.shares_per_skew_tick <= liquidity_max_inventory &&
        c.max_skew_ticks >= 0 && c.max_skew_ticks < c.half_spread_ticks,
        "Invalid inventory policy");
    require(s.allocated_available_cash >= 0 && s.total_shares >= 0 &&
        s.total_shares <= liquidity_max_inventory && s.available_shares >= 0 &&
        s.available_shares <= s.total_shares, "Invalid inventory snapshot");
    const auto skew = std::clamp((c.target_inventory - s.total_shares) / c.shares_per_skew_tick,
                                  -c.max_skew_ticks, c.max_skew_ticks);
    const auto center = reference / c.tick_size + skew;
    QuotePlan plan{reference, skew, {}, {}, 0, 0, 0};
    auto cash = s.allocated_available_cash;
    auto buy_capacity = std::max<Quantity>(0, c.max_inventory - s.total_shares);
    auto sell_capacity = s.available_shares;
    const auto max_notional = std::numeric_limits<Price>::max();
    for (std::size_t i = 0; i < c.levels; ++i) {
        const auto offset = c.half_spread_ticks + static_cast<std::int64_t>(i) * c.level_spacing_ticks;
        const auto bid_ticks = center - offset;
        const auto ask_ticks = center + offset;
        if (bid_ticks > 0 && bid_ticks <= liquidity_max_ticks) {
            const auto price = bid_ticks * c.tick_size;
            const auto qty = std::min({c.quantity_per_level, buy_capacity, cash / price});
            if (qty > 0) {
                plan.bids.push_back({Side::Buy, price, qty});
                const auto notional = price * qty; // bounded by remaining cash
                cash -= notional;
                buy_capacity -= qty;
                plan.bid_notional += notional;
                plan.bid_quantity += qty;
            }
        }
        if (ask_ticks > 0 && ask_ticks <= liquidity_max_ticks) {
            const auto price = ask_ticks * c.tick_size;
            const auto qty = std::min({c.quantity_per_level, sell_capacity, max_notional / price});
            if (qty > 0) {
                plan.asks.push_back({Side::Sell, price, qty});
                sell_capacity -= qty;
                plan.ask_quantity += qty;
            }
        }
    }
    return plan;
}
}
