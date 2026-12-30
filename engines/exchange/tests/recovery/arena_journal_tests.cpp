#include "quantdesk/exchange/durable_exchange.hpp"
#include "../../transport/test_support.hpp"
#include <fstream>
#include <iostream>
#include <iterator>
#include <map>
using namespace quantdesk::exchange;
namespace {
constexpr auto accepted=CommandOutcome::Accepted, rejected=CommandOutcome::DomainRejected;
constexpr std::int64_t start=1'800'000'000'000'000, end=start+100;
const ArenaJournalScope scope{qt::id(1),qt::id(2),qt::id(3),start,end};
const BookKey book{scope.session_id,"TEST"};
const auto create=JournalMode::CreateNew, reopen=JournalMode::OpenExisting;
void check(bool ok,const char* message){qt::require(ok,message);}
template<class E=std::exception,class F> void refuses(F&& f){try{f();}catch(const E&){return;}throw std::runtime_error("Expected refusal");}
LimitOrderRequest order(unsigned n,const std::string& account,Side side,Quantity qty=1){return {qt::id(n),account,book.session_id,book.instrument_id,side,10000,qty};}
std::string bytes(const std::filesystem::path& p){std::ifstream in(p,std::ios::binary);check(bool(in),"Read journal");return {std::istreambuf_iterator<char>(in),{}};}
void boundary(){
    qt::Temp t;auto p=t.dir/"arena";auto now=start-1;
    DurableExchange x(p,create,qt::epoch,scope,65536,[&]{return now;});
    (void)x.register_book("register",book);
    auto early=order(10,scope.first_account_id,Side::Buy);
    check(x.submit("early",early).outcome==rejected,"Before start rejected");
    now=start;
    auto sell=order(11,scope.second_account_id,Side::Sell,3);
    check(x.submit("sell",sell).outcome==accepted,"Start inclusive");
    check(x.submit("early",early).outcome==rejected,"Early rejection is final");
    now=end-1;
    auto buy=order(12,scope.first_account_id,Side::Buy);
    auto fill=x.submit("buy",buy);check(fill.outcome==accepted&&fill.submission->executions.size()==1,"Last microsecond matches");
    auto page=x.delivery_after(qt::epoch,3);
    check(page.records.size()==1&&page.records[0].fills[0].execution_time_utc_unix_micros==now,"Trusted fill timestamp");
    now=end;
    auto late=order(13,scope.first_account_id,Side::Buy);
    check(x.submit("late",late).outcome==rejected,"End exclusive");
    check(!x.view().find(book,late.order_id,late.account_id)&&x.view().find(book,sell.order_id,sell.account_id)->open_quantity()==2,"Late order cannot match resting liquidity");
    now=end+1;
    check(x.submit("buy",buy).command_sequence==fill.command_sequence,"Exact post-expiry retry");
    auto changed=buy;changed.quantity=2;refuses<std::invalid_argument>([&]{(void)x.submit("buy",changed);});
    check(x.cancel("drain",book,sell.order_id,sell.account_id).outcome==accepted&&x.view().open_order_count()==0,"Post-expiry cancel drains");
    auto all=x.delivery_after(qt::epoch,0);check(all.high_watermark==6&&all.records[4].outcome==rejected&&all.records[4].fills.empty()&&!all.records[4].state,"Durable effect-free rejection");
}
void isolation(){
    qt::Temp t;auto p=t.dir/"arena";auto now=start;
    {DurableExchange x(p,create,qt::epoch,scope,65536,[&]{return now;});(void)x.register_book("reg",book);
     auto foreign=order(10,qt::id(99),Side::Buy);auto wrong=order(11,scope.first_account_id,Side::Buy);wrong.session_id=qt::id(99);
     refuses<std::invalid_argument>([&]{(void)x.submit("foreign",foreign);});
     refuses<std::invalid_argument>([&]{(void)x.submit("wrong",wrong);});
     refuses<std::invalid_argument>([&]{(void)x.register_book("wrongbook",{wrong.session_id,"TEST"});});
     refuses<std::invalid_argument>([&]{(void)x.cancel("wrongcancel",book,foreign.order_id,foreign.account_id);});
     check(x.delivery_after(qt::epoch,0).high_watermark==1,"Foreign commands not journaled");}
    const auto original=bytes(p);auto changed=scope;changed.ends_at_utc_unix_micros++;
    refuses([&]{DurableExchange x(p,reopen,qt::epoch,changed);});
    changed=scope;changed.second_account_id=qt::id(99);refuses([&]{DurableExchange x(p,reopen,qt::epoch,changed);});
    changed=scope;changed.session_id=qt::id(99);refuses([&]{DurableExchange x(p,reopen,qt::epoch,changed);});
    refuses([&]{DurableExchange x(p,reopen,qt::epoch,JournalFormat::OutcomesV4);});
    refuses([&]{DurableExchange x(p,reopen,"12345678-1234-4234-8234-123456789abd",scope);});
    check(bytes(p)==original,"Failed reopen preserves journal");
    changed=scope;changed.first_account_id=changed.second_account_id;auto invalid=t.dir/"invalid";
    refuses<std::invalid_argument>([&]{DurableExchange x(invalid,create,qt::epoch,changed);});check(!std::filesystem::exists(invalid),"Invalid config before create");
    auto plain=t.dir/"plain";{DurableExchange x(plain,create,qt::epoch,JournalFormat::OutcomesV4);}
    refuses([&]{DurableExchange x(plain,reopen,qt::epoch,scope);});
}
void recovery(){
    qt::Temp t;auto p=t.dir/"arena";auto now=start;
    auto resting=order(11,scope.first_account_id,Side::Buy), late=order(12,scope.second_account_id,Side::Sell);
    {DurableExchange x(p,create,qt::epoch,scope,65536,[&]{return now;});(void)x.register_book("reg",book);(void)x.submit("rest",resting);now=end;check(x.submit("late",late).outcome==rejected,"Late rejection");}
    auto saved=bytes(p);now=start;
    {DurableExchange x(p,reopen,qt::epoch,scope,65536,[&]{return now;});
     check(x.submit("rest",resting).command_sequence==2&&x.submit("late",late).outcome==rejected,"Replay and retries use recorded time");
     refuses<std::runtime_error>([&]{(void)x.submit("regressed",late);});check(!x.receipt("regressed")&&x.view().open_order_count()==1,"Clock rollback after restart fenced");
     now=0;refuses<std::runtime_error>([&]{(void)x.cancel("badclock",book,resting.order_id,resting.account_id);});
     check(!x.receipt("badclock")&&x.view().open_order_count()==1,"Invalid cancel clock has no in-memory effects");}
    // The journal is opened with exclusive sharing on Windows. Inspect it only
    // after the owning DurableExchange has released its file handle.
    check(bytes(p)==saved,"Invalid clocks have no journal effects");
    now=end+1;
    {DurableExchange x(p,reopen,qt::epoch,scope,65536,[&]{return now;});
     check(x.view().open_order_count()==1&&!x.receipt("regressed")&&!x.receipt("badclock"),"Recovery preserves pre-drain state");
     check(x.cancel("drain",book,resting.order_id,resting.account_id).outcome==accepted,"Recover and drain");}
    {DurableExchange x(p,reopen,qt::epoch,scope);check(x.view().open_order_count()==0&&x.receipt("late")->outcome==rejected,"Replay terminal state");}
}
void seal(){
    qt::Temp t;auto p=t.dir/"sealed";auto now=start;
    auto resting=order(11,scope.first_account_id,Side::Buy);
    {DurableExchange x(p,create,qt::epoch,scope,65536,[&]{return now;});
     (void)x.register_book("reg",book);(void)x.submit("rest",resting);
     refuses<std::invalid_argument>([&]{(void)x.seal_arena();});
     now=end;refuses<std::invalid_argument>([&]{(void)x.seal_arena();});
     (void)x.cancel("drain",book,resting.order_id,resting.account_id);
     check(x.seal_arena()==end&&x.arena_sealed_at()==end,"Durable seal");
     now=start;check(x.seal_arena()==end,"Seal retry despite clock rollback");
     check(x.submit("rest",resting).command_sequence==2,"Old receipt survives seal");
     refuses<std::invalid_argument>([&]{(void)x.submit("new",resting);});
     refuses<std::invalid_argument>([&]{(void)x.register_book("other",{scope.session_id,"OTHER"});});
     refuses<std::invalid_argument>([&]{(void)x.cancel("newcancel",book,resting.order_id,resting.account_id);});
     check(x.delivery_after(qt::epoch,0).high_watermark==3&&!x.receipt("new"),"No financial decision for seal or refused commands");}
    auto saved=bytes(p);
    {DurableExchange x(p,reopen,qt::epoch,scope,65536,[&]{return now;});
     check(x.arena_sealed_at()==end&&x.seal_arena()==end&&x.view().open_order_count()==0,"Recovered seal survives rolled-back clock");
     refuses<std::invalid_argument>([&]{(void)x.submit("new",resting);});
     check(x.delivery_after(qt::epoch,3).records.empty(),"Stable cursor");}
    check(bytes(p)==saved,"Seal retries do not append");
    {std::ofstream out(p,std::ios::binary|std::ios::app);out.put('x');}
    refuses([&]{DurableExchange x(p,reopen,qt::epoch,scope);});
}
void seal_failed_write(){
    qt::Temp t;auto p=t.dir/"seal-failure";auto now=end;
    {DurableExchange x(p,create,qt::epoch,scope,65536,[&]{return now;});}
    auto saved=bytes(p);
    {DurableExchange x(p,reopen,qt::epoch,scope,saved.size(),[&]{return now;});
     refuses<std::runtime_error>([&]{(void)x.seal_arena();});check(!x.healthy(),"Seal write failure poisons");
     refuses([&]{(void)x.arena_sealed_at();});}
    check(bytes(p)==saved,"Failed capacity append has no partial write");
    {DurableExchange x(p,reopen,qt::epoch,scope,65536,[&]{return now;});check(!x.arena_sealed_at()&&x.seal_arena()==end,"Recovery permits retry");}
}

void liquidity_scope(){
    qt::Temp t;auto path=t.dir/"liquidity";auto now=start;
    auto scoped=scope;scoped.liquidity_account_id=qt::id(4);scoped.liquidity_instrument_id=book.instrument_id;
    auto maker=scoped.liquidity_account_id;
    auto sell=order(20,maker,Side::Sell,5), buy1=order(21,scope.first_account_id,Side::Buy,2), buy2=order(22,scope.second_account_id,Side::Buy,1);
    auto bid=order(23,maker,Side::Buy,2), resale=order(24,scope.first_account_id,Side::Sell,2);
    {DurableExchange x(path,create,qt::epoch,scoped,65536,[&]{return now;});
     (void)x.register_book("reg",book);
     refuses<std::invalid_argument>([&]{(void)x.register_book("badbook",{scope.session_id,"OTHER"});});
     refuses<std::invalid_argument>([&]{(void)x.submit("foreign",order(25,qt::id(5),Side::Buy));});
     auto bad=sell;bad.instrument_id="OTHER";refuses<std::invalid_argument>([&]{(void)x.submit("badinstrument",bad);});
     bad=sell;bad.session_id=qt::id(5);refuses<std::invalid_argument>([&]{(void)x.submit("badsession",bad);});
     check(x.delivery_after(qt::epoch,0).high_watermark==1,"Foreign scope does not append");
     (void)x.submit("ask",sell);
     auto a=x.submit("buy1",buy1),b=x.submit("buy2",buy2);
     check(a.submission&&b.submission&&a.submission->filled_quantity==2&&b.submission->filled_quantity==1,"Both players trade with same maker");
     refuses<std::invalid_argument>([&]{(void)x.cancel("foreigncancel",book,sell.order_id,qt::id(5));});
     check(x.cancel("wrongowner",book,sell.order_id,scope.first_account_id).outcome==rejected,"Player cannot cancel maker order");
     (void)x.cancel("askcancel",book,sell.order_id,maker);
     (void)x.submit("bid",bid);auto res=x.submit("resale",resale);check(res.submission&&res.submission->filled_quantity==2,"Player resells to maker");
     now=end;check(x.submit("late",order(26,maker,Side::Sell)).outcome==rejected,"Maker deadline enforced");
     check(x.seal_arena()==end,"All orders drained and sealed");}
    const auto saved=bytes(path);
    refuses([&]{DurableExchange x(path,reopen,qt::epoch,scope);});
    auto wrong=scoped;wrong.liquidity_account_id=qt::id(5);refuses([&]{DurableExchange x(path,reopen,qt::epoch,wrong);});
    wrong=scoped;wrong.liquidity_instrument_id="OTHER";refuses([&]{DurableExchange x(path,reopen,qt::epoch,wrong);});
    now=start;
    {DurableExchange x(path,reopen,qt::epoch,scoped,65536,[&]{return now;});
     check(x.arena_sealed_at()==end&&x.view().open_order_count()==0,"Maker scope replay and seal");
     auto retry=x.submit("buy1",buy1);check(retry.submission&&retry.submission->filled_quantity==2,"Exact receipt survives restart");
     auto page=x.delivery_after(qt::epoch,0);
     check(page.records.size()==9&&page.records[2].fills.size()==1&&page.records[3].fills.size()==1&&page.records[7].fills.size()==1,"All three fills replay");
     refuses<std::invalid_argument>([&]{(void)x.submit("new",sell);});}
    check(bytes(path)==saved,"Failed opens and exact retries preserve journal");
}
void liquidity_invalid_scope(){
    qt::Temp t;auto p=t.dir/"invalid";
    auto invalid=[&](ArenaJournalScope bad){refuses<std::invalid_argument>([&]{DurableExchange x(p,create,qt::epoch,bad);});check(!std::filesystem::exists(p),"Invalid config before file creation");};
    auto bad=scope;bad.liquidity_account_id=qt::id(4);invalid(bad);
    bad=scope;bad.liquidity_instrument_id="TEST";invalid(bad);
    bad.liquidity_account_id=scope.first_account_id;invalid(bad);
    bad.liquidity_account_id=scope.second_account_id;invalid(bad);
    bad.liquidity_account_id="not-a-uuid";invalid(bad);
    bad.liquidity_account_id="00000000-0000-0000-0000-000000000000";invalid(bad);
    bad.liquidity_account_id=qt::id(4);bad.liquidity_instrument_id="BAD\nHEADER";invalid(bad);
    bad.liquidity_instrument_id=std::string(129,'A');invalid(bad);
    bad.liquidity_instrument_id="BAD SPACE";invalid(bad);
    bad.liquidity_instrument_id="TEST";
    auto legacy=t.dir/"legacy";{DurableExchange x(legacy,create,qt::epoch,scope);}
    refuses([&]{DurableExchange x(legacy,reopen,qt::epoch,bad);});
}
void expiry_recovery(){
    qt::Temp t;auto p=t.dir/"expire";auto now=start;
    auto scoped=scope;scoped.liquidity_account_id=qt::id(4);scoped.liquidity_instrument_id=book.instrument_id;
    auto stale=order(20,scoped.liquidity_account_id,Side::Sell), player=order(21,scope.first_account_id,Side::Buy), live=order(22,scoped.liquidity_account_id,Side::Buy);
    {DurableExchange x(p,create,qt::epoch,scoped,65536,[&]{return now;});
     (void)x.register_book("reg",book);
     refuses<std::invalid_argument>([&]{(void)x.expire_submission("player",player);});
     check(x.expire_submission("stale",stale).outcome==rejected,"Stale maker durable rejection");
     check(x.submit("stale",stale).outcome==rejected&&x.view().open_order_count()==0,"Delayed original cannot execute");
     auto changed=stale;changed.quantity+=1;refuses<std::invalid_argument>([&]{(void)x.expire_submission("stale",changed);});
     check(x.submit("live",live).outcome==accepted&&x.expire_submission("live",live).outcome==accepted,"Existing receipt unchanged");
     (void)x.cancel("drain",book,live.order_id,live.account_id);
     now=end;check(x.expire_submission("player",player).outcome==rejected,"Expired participant fenced");
     check(x.seal_arena()==end,"Closure after expiry");}
    {DurableExchange x(p,reopen,qt::epoch,scoped,65536,[&]{return now;});
     auto page=x.delivery_after(qt::epoch,0);check(page.records.size()==5&&page.records[1].kind==DeliveryKind::Submit&&page.records[1].request.has_value()&&page.records[1].outcome==rejected,"Expired payload replays as rejection");
     check(x.submit("stale",stale).outcome==rejected&&x.expire_submission("live",live).outcome==accepted&&x.view().open_order_count()==0,"Retry after restart and seal");}
}
void early_freeze(){
    qt::Temp t;auto p=t.dir/"freeze";auto now=start;
    auto long_scope=scope;long_scope.ends_at_utc_unix_micros=start+60'000'000;
    auto buy=order(10,scope.first_account_id,Side::Buy), sell=order(11,scope.second_account_id,Side::Sell);
    auto pending=order(12,scope.first_account_id,Side::Buy);
    const auto cutoff=start+1000;
    {DurableExchange x(p,create,qt::epoch,long_scope,65536,[&]{return now;});
     (void)x.register_book("reg",book);check(x.submit("buy",buy).outcome==accepted,"Pre-freeze resting order");
     check(x.freeze_arena()==cutoff && x.arena_frozen_at()==cutoff,"Durable exclusive early cutoff");
     check(x.freeze_arena()==cutoff,"Same cutoff on retry");
     now=cutoff;
     refuses<std::invalid_argument>([&]{(void)x.seal_arena();});
     check(x.submit("late",sell).outcome==rejected,"No match after freeze");
     check(x.expire_submission("pending",pending).outcome==rejected,"Prepared missing receipt expired");
     check(x.submit("buy",buy).outcome==accepted,"Pre-freeze receipt preserved");}
    {DurableExchange x(p,reopen,qt::epoch,long_scope,65536,[&]{return now;});
     check(x.freeze_arena()==cutoff && x.view().open_order_count()==1,"Fence recovered without deleting resting order");
     check(x.submit("pending",pending).outcome==rejected,"Delayed submission cannot execute");
     check(x.cancel("cancel",book,buy.order_id,buy.account_id).outcome==accepted,"Drain remaining resting order");
     check(x.seal_arena()==cutoff && cutoff<long_scope.ends_at_utc_unix_micros,"Seal before scheduled deadline");}
    {DurableExchange x(p,reopen,qt::epoch,long_scope,65536,[&]{return now;});
     check(x.arena_frozen_at()==cutoff && x.arena_sealed_at()==cutoff && x.view().open_order_count()==0,"Early seal replay");
     check(x.delivery_after(qt::epoch,0).high_watermark==5,"Control frames do not consume decision sequence");
     refuses<std::invalid_argument>([&]{(void)x.submit("new",sell);});}
}
void failed_write(){
    qt::Temp t;auto p=t.dir/"arena";auto now=start;
    {DurableExchange x(p,create,qt::epoch,scope,65536,[&]{return now;});(void)x.register_book("reg",book);}
    auto original=bytes(p);auto r=order(11,scope.first_account_id,Side::Buy);
    {DurableExchange x(p,reopen,qt::epoch,scope,original.size(),[&]{return now;});refuses<std::runtime_error>([&]{(void)x.submit("unknown",r);});check(!x.healthy(),"Append failure poisons engine");refuses([&]{(void)x.receipt("unknown");});}
    check(bytes(p)==original,"No partial append for byte limit");
    now=end;{DurableExchange x(p,reopen,qt::epoch,scope,65536,[&]{return now;});check(!x.receipt("unknown")&&x.submit("unknown",r).outcome==rejected&&x.view().open_order_count()==0,"Unknown retry after recovery fenced at cutoff");}
}
}
int main(int argc,char** argv){try{if(argc!=2)return 2;const std::map<std::string,void(*)()> cases{{"early_freeze",early_freeze},{"expiry_recovery",expiry_recovery},{"boundary",boundary},{"isolation",isolation},{"recovery",recovery},{"failed_write",failed_write},{"seal",seal},{"seal_failed_write",seal_failed_write},{"liquidity_scope",liquidity_scope},{"liquidity_invalid_scope",liquidity_invalid_scope}};cases.at(argv[1])();std::cout<<"PASS Arena journal "<<argv[1]<<'\n';return 0;}catch(const std::exception& e){std::cerr<<e.what()<<'\n';return 1;}}
