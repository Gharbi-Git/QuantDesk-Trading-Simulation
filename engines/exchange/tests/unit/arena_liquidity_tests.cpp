#include "quantdesk/exchange/arena_liquidity.hpp"
#include "quantdesk/exchange/order_book.hpp"
#include <algorithm>
#include <iostream>
#include <limits>
#include <random>
#include <stdexcept>
#include <string_view>
using namespace quantdesk::exchange;
using namespace quantdesk::exchange::arena;
namespace {
#define CHECK(x) do { if (!(x)) throw std::runtime_error("Failed: " #x); } while (false)
template<class F> void invalid(F f) {
    try { f(); } catch (const std::invalid_argument&) { return; }
    throw std::runtime_error("Expected invalid_argument");
}
LiquidityConfig config() { return {100, 3, 2, 3, 10, 50, 100, 10, 2}; }
void validate_plan(const LiquidityConfig& c, Price ref, const LiquiditySnapshot& s, const QuotePlan& p) {
    CHECK(p.reference == ref && p.bids.size() <= c.levels && p.asks.size() <= c.levels);
    CHECK(p.skew_ticks >= -c.max_skew_ticks && p.skew_ticks <= c.max_skew_ticks);
    Price cash = s.allocated_available_cash;
    Quantity buys = 0, sells = 0;
    Price prev = ref;
    for (const auto& q : p.bids) {
        CHECK(q.side == Side::Buy && q.price > 0 && q.price < prev && q.price % c.tick_size == 0);
        CHECK(q.quantity > 0 && q.quantity <= c.quantity_per_level && q.quantity <= cash / q.price);
        cash -= q.price * q.quantity; buys += q.quantity; prev = q.price;
        Order order({"id", "maker", "session", "TEST", q.side, q.price, q.quantity});
    }
    prev = ref;
    for (const auto& q : p.asks) {
        CHECK(q.side == Side::Sell && q.price > prev && q.price % c.tick_size == 0);
        CHECK(q.quantity > 0 && q.quantity <= c.quantity_per_level && q.quantity <= std::numeric_limits<Price>::max()/q.price);
        sells += q.quantity; prev = q.price;
        Order order({"id", "maker", "session", "TEST", q.side, q.price, q.quantity});
    }
    CHECK(buys <= std::max<Quantity>(0, c.max_inventory - s.total_shares) && sells <= s.available_shares);
    CHECK(p.bid_notional == s.allocated_available_cash - cash && p.bid_quantity == buys && p.ask_quantity == sells);
}
void run(std::string_view name) {
    auto c = config(); const Price ref = 10000; const LiquiditySnapshot s{1000000,50,50};
    if (name == "reference_replay") {
        ReferencePathConfig r{100,100,90,110,3,42};
        auto path = reference_path(r, 8);
        CHECK((path == std::vector<Price>{10000,10200,10400,10100,10000,10300,10400,10300}));
        auto longer = reference_path(r, 1000);
        CHECK(std::equal(path.begin(), path.end(), longer.begin()));
        CHECK(longer == reference_path(r,1000));
        r.seed = 43; CHECK(longer != reference_path(r,1000));
        for (std::size_t i=1;i<longer.size();++i) {
            CHECK(longer[i]>=9000 && longer[i]<=11000 && longer[i]%100==0);
            CHECK(longer[i]-longer[i-1]<=300 && longer[i-1]-longer[i]<=300);
        }
        r.max_move_ticks=0; CHECK(reference_path(r,10)==std::vector<Price>(10,10000));
        r={liquidity_max_tick_size,liquidity_max_ticks,1,liquidity_max_ticks,liquidity_max_ticks,0};
        CHECK(reference_path(r,2).front()==liquidity_max_ticks*liquidity_max_tick_size);
    } else if (name == "quote_ladder") {
        auto p=plan_quotes(c,ref,s); validate_plan(c,ref,s,p);
        CHECK(p==plan_quotes(c,ref,s)); CHECK(p.skew_ticks==0);
        CHECK((p.bids==std::vector<Quote>{{Side::Buy,9700,10},{Side::Buy,9500,10},{Side::Buy,9300,10}}));
        CHECK((p.asks==std::vector<Quote>{{Side::Sell,10300,10},{Side::Sell,10500,10},{Side::Sell,10700,10}}));
        CHECK(p.bid_notional==285000 && p.bid_quantity==30 && p.ask_quantity==30);
    } else if (name == "inventory_skew") {
        auto low=plan_quotes(c,ref,{s.allocated_available_cash,30,30});
        auto high=plan_quotes(c,ref,{s.allocated_available_cash,70,70});
        CHECK(low.skew_ticks==2 && high.skew_ticks==-2);
        CHECK(low.bids.front().price==9900 && low.asks.front().price==10500);
        CHECK(high.bids.front().price==9500 && high.asks.front().price==10100);
        CHECK(plan_quotes(c,ref,{s.allocated_available_cash,0,0}).skew_ticks==2);
    } else if (name == "resource_limits") {
        LiquiditySnapshot limited{9500*2+9300,95,3};
        auto p=plan_quotes(c,ref,limited); validate_plan(c,ref,limited,p);
        CHECK(p.bid_quantity==3 && p.ask_quantity==3);
        auto empty=plan_quotes(c,ref,{0,0,0}); CHECK(empty.bids.empty() && empty.asks.empty());
        CHECK(plan_quotes(c,ref,{s.allocated_available_cash,100,100}).bids.empty());
        CHECK(plan_quotes(c,ref,{s.allocated_available_cash,101,101}).bids.empty());
        auto limited_inventory=plan_quotes(c,ref,{s.allocated_available_cash,99,1});
        CHECK(limited_inventory.bid_quantity==1 && limited_inventory.ask_quantity==1);
    } else if (name == "price_boundaries") {
        auto lower=plan_quotes(c,100,s); validate_plan(c,100,s,lower); CHECK(lower.bids.empty());
        c.tick_size=liquidity_max_tick_size; c.quantity_per_level=liquidity_max_inventory;
        c.target_inventory=liquidity_max_inventory/2; c.max_inventory=liquidity_max_inventory;
        Price top=liquidity_max_ticks*c.tick_size;
        LiquiditySnapshot huge{std::numeric_limits<Price>::max(),c.target_inventory,c.target_inventory};
        auto upper=plan_quotes(c,top,huge); validate_plan(c,top,huge,upper); CHECK(upper.asks.empty());
        auto near=plan_quotes(c,top-10*c.tick_size,huge); validate_plan(c,top-10*c.tick_size,huge,near);
        CHECK(!near.asks.empty() && near.asks.front().quantity<=10);
    } else if (name == "invalid_inputs") {
        invalid([&]{ (void)plan_quotes(c,0,s); }); invalid([&]{ (void)plan_quotes(c,ref+1,s); });
        invalid([&]{ (void)plan_quotes(c,ref,{-1,50,50}); });
        invalid([&]{ (void)plan_quotes(c,ref,{0,50,51}); });
        auto bad=c; bad.tick_size=0; invalid([&]{ (void)plan_quotes(bad,ref,s); });
        bad=c; bad.levels=33; invalid([&]{ (void)plan_quotes(bad,ref,s); });
        bad=c; bad.max_skew_ticks=bad.half_spread_ticks; invalid([&]{ (void)plan_quotes(bad,ref,s); });
        bad=c; bad.target_inventory=bad.max_inventory+1; invalid([&]{ (void)plan_quotes(bad,ref,s); });
        bad=c; bad.shares_per_skew_tick=0; invalid([&]{ (void)plan_quotes(bad,ref,s); });
        ReferencePathConfig r{100,100,90,110,3,42};
        invalid([&]{ (void)reference_path(r,0); }); invalid([&]{ (void)reference_path(r,liquidity_max_steps+1); });
        r.min_ticks=101; invalid([&]{ (void)reference_path(r,10); });
    } else if (name == "randomized_budget") {
        std::mt19937_64 rng(991);
        for (int i=0;i<5000;++i) {
            c.levels=1+rng()%32; c.quantity_per_level=1+rng()%1000; c.max_inventory=1+rng()%1000;
            c.target_inventory=rng()%(c.max_inventory+1); c.half_spread_ticks=1+rng()%100;
            c.level_spacing_ticks=1+rng()%100; c.max_skew_ticks=rng()%c.half_spread_ticks;
            c.shares_per_skew_tick=1+rng()%100; auto total=static_cast<Quantity>(rng()%1200);
            LiquiditySnapshot snap{static_cast<Price>(rng()%1000000),total,static_cast<Quantity>(rng()%(total+1))};
            Price price=static_cast<Price>(1+rng()%10000)*c.tick_size;
            validate_plan(c,price,snap,plan_quotes(c,price,snap));
        }
    } else if (name == "two_players") {
        // In-memory demonstration only: no fenced journal or M07 accounting.
        OrderBook book("session","TEST");
        auto p=plan_quotes(c,ref,s); std::size_t id=0;
        for (const auto* ladder : {&p.bids,&p.asks}) for (const auto& q:*ladder) {
            auto r=book.submit({"maker-"+std::to_string(++id),"maker","session","TEST",q.side,q.price,q.quantity});
            CHECK(r.executions.empty());
        }
        CHECK(book.best_bid()==9700 && book.best_ask()==10300);
        auto a=book.submit({"player-1-buy","player-1","session","TEST",Side::Buy,10300,3});
        auto b=book.submit({"player-2-buy","player-2","session","TEST",Side::Buy,10300,4});
        CHECK(a.executions.size()==1 && b.executions.size()==1);
        CHECK(a.executions[0].seller_account_id=="maker" && b.executions[0].seller_account_id=="maker");
        CHECK(a.executions[0].price==b.executions[0].price && a.filled_quantity==3 && b.filled_quantity==4);
        auto sell=book.submit({"player-1-sell","player-1","session","TEST",Side::Sell,9700,2});
        CHECK(sell.executions.size()==1 && sell.executions[0].buyer_account_id=="maker" && sell.filled_quantity==2);
        CHECK(book.depth(Side::Sell).front().quantity==3 && book.depth(Side::Buy).front().quantity==8);
    } else throw std::invalid_argument("Unknown test");
}
}
int main(int argc,char** argv) {
    if(argc!=2) return 2;
    try { run(argv[1]); return 0; }
    catch(const std::exception& e) { std::cerr<<argv[1]<<": "<<e.what()<<'\n'; return 1; }
}
