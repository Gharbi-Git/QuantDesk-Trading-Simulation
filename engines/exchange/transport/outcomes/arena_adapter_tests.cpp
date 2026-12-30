#include "outcomes_adapter.hpp"
#include "../test_support.hpp"
#include <iostream>
namespace a=qd_outcomes;
namespace d=quantdesk::exchange;
int main(){try {
    qt::Temp t; const auto file=t.dir/"arena";
    constexpr std::int64_t start=1800000000000000, end=start+100;
    auto now=start-1;
    const d::ArenaJournalScope scope{qt::id(1),qt::id(2),qt::id(3),start,end};
    const d::BookKey book{scope.session_id,"TEST"};
    auto identity=[](unsigned i){return a::Identity{qt::epoch,qt::id(i)};};
    auto order=[&](unsigned i,const std::string& account,d::Side side){return d::LimitOrderRequest{qt::id(i),account,scope.session_id,"TEST",side,10000,2};};
    auto denied=[](auto f){try{f();}catch(const a::Failure&){return;}throw std::runtime_error("Expected adapter refusal");};
    auto buy=order(100,scope.first_account_id,d::Side::Buy), sell=order(101,scope.second_account_id,d::Side::Sell);
    {a::Adapter x(file,d::JournalMode::CreateNew,qt::epoch,scope,512,[&]{return now;});
     qt::require(x.status().high==0,"fresh Arena adapter");
     (void)x.register_book(identity(10),book);
     qt::require(x.submit(identity(11),buy).outcome==d::CommandOutcome::DomainRejected,"early reject");
     now=start;
     denied([&]{(void)x.submit(identity(12),order(102,qt::id(99),d::Side::Buy));});
     denied([&]{(void)x.register_book(identity(13),{qt::id(99),"TEST"});});
     denied([&]{(void)x.submit({qt::id(99),qt::id(14)},buy);});
     qt::require(x.status().high==2,"foreign calls have no effects");
     (void)x.submit(identity(15),sell);
     auto hit=buy;hit.quantity=1;
     auto receipt=x.submit(identity(16),hit);
     qt::require(receipt.submission&&receipt.submission->filled_quantity==1,"actual match");
     auto snapshot=x.depth(qt::epoch,book);
     qt::require(snapshot.high==4&&snapshot.bids.empty()&&snapshot.asks.size()==1&&snapshot.asks[0].quantity==1,"Native depth after partial fill");
     denied([&]{(void)x.expire_submission(identity(20),order(104,scope.first_account_id,d::Side::Buy));});
     denied([&]{(void)x.seal_arena(qt::epoch);});
     now=end;
     qt::require(x.submit(identity(17),order(103,scope.first_account_id,d::Side::Buy)).outcome==d::CommandOutcome::DomainRejected,"late reject");
     qt::require(x.submit(identity(16),hit).command_sequence==receipt.command_sequence,"late exact retry");
     qt::require(x.cancel(identity(18),book,sell.order_id,sell.account_id).outcome==d::CommandOutcome::Accepted,"terminal drain");
     denied([&]{(void)x.seal_arena(qt::id(99));});
     auto sealed=x.seal_arena(qt::epoch);qt::require(sealed.sealed_at==end&&sealed.open_orders==0&&sealed.high==6,"sealed adapter");
     denied([&]{(void)x.register_book(identity(19),book);});
     auto page=x.delivery(qt::epoch,0,64);
     qt::require(page.high_watermark==6&&page.records[3].fills.size()==1&&page.records[4].fills.empty(),"complete decision stream");}
    {a::Adapter x(file,d::JournalMode::OpenExisting,qt::epoch,scope,512,[&]{return now;});
     qt::require(x.status().high==6&&x.status().sealed_at==end&&x.receipt(identity(17))->outcome==d::CommandOutcome::DomainRejected,"recovery");}
    bool refused=false;try{a::Adapter x(file,d::JournalMode::OpenExisting,qt::epoch);}catch(const std::exception&){refused=true;}
    qt::require(refused,"ordinary V4 adapter cannot open Arena journal");
    std::cout<<"PASS Arena bounded adapter, scope, deadlines, matching, recovery and drain\n";return 0;
}catch(const std::exception& e){std::cerr<<e.what()<<'\n';return 1;}}
