#include "journal_verify.hpp"
#include "../../test_support.hpp"
#include <fstream>
#include <iostream>
namespace d=quantdesk::exchange;
#ifdef _WIN32
int wmain(int argc,wchar_t** argv){try{
#else
int main(int argc,char** argv){try{
#endif
    if(argc>2) throw std::invalid_argument("Optional new fixture file path only");
    qt::Temp t;
    const auto source=t.dir/"journal",copy=t.dir/"snapshot",bad=t.dir/"bad";
    const d::BookKey book{qt::id(10),"AAPL"};
    const d::LimitOrderRequest sell{qt::id(11),qt::id(12),book.session_id,book.instrument_id,d::Side::Sell,10000,5};
    const d::LimitOrderRequest buy{qt::id(13),qt::id(14),book.session_id,book.instrument_id,d::Side::Buy,10000,2};
    auto refuse=[](auto action){bool rejected=false;try{action();}catch(const std::exception&){rejected=true;}qt::require(rejected,"Expected verification refusal");};
    {d::DurableExchange j(source,d::JournalMode::CreateNew,qt::epoch,d::JournalFormat::OutcomesV4);
     (void)j.register_book(qt::id(1),book);(void)j.submit(qt::id(2),sell);(void)j.submit(qt::id(3),buy);
     refuse([&]{(void)qd_lifecycle::verify_drained(source,qt::epoch,3);});}
    refuse([&]{(void)qd_lifecycle::verify_drained(source,qt::epoch,3);});
    {d::DurableExchange j(source,d::JournalMode::OpenExisting,qt::epoch,d::JournalFormat::OutcomesV4);
     (void)j.cancel(qt::id(4),book,sell.order_id,sell.account_id);}
    std::filesystem::copy_file(source,copy);
    qt::require(qd_lifecycle::verify_drained(copy,qt::epoch,4)==4,"Drained snapshot");
    refuse([&]{(void)qd_lifecycle::verify_drained(copy,qt::epoch,3);});
    refuse([&]{(void)qd_lifecycle::verify_drained(copy,"12345678-1234-4234-8234-123456789abd",4);});
    std::filesystem::copy_file(copy,bad);std::filesystem::resize_file(bad,std::filesystem::file_size(bad)-1);
    refuse([&]{(void)qd_lifecycle::verify_drained(bad,qt::epoch,4);});
    std::filesystem::remove(bad);std::filesystem::copy_file(copy,bad);
    {std::fstream f(bad,std::ios::binary|std::ios::in|std::ios::out);f.seekg(-1,std::ios::end);char ch;f.get(ch);f.seekp(-1,std::ios::end);f.put(static_cast<char>(ch^1));}
    refuse([&]{(void)qd_lifecycle::verify_drained(bad,qt::epoch,4);});
    {d::DurableExchange j(copy,d::JournalMode::OpenExisting,qt::epoch,d::JournalFormat::OutcomesV4);
     qt::require(j.receipt(qt::id(3))->submission->executions.size()==1,"Execution receipt recovered");
     qt::require(j.delivery_after(qt::epoch,2,1).records.front().fills.front().execution_time_utc_unix_micros.has_value(),"Timestamp recovered");}
    qt::require(qd_lifecycle::verify_drained(source,qt::epoch,4)==4,"Original intact");
    if(argc==2) std::filesystem::copy_file(source,std::filesystem::path(argv[1]));
    std::cout<<"PASS: drained snapshot, live lock, open orders, wrong epoch/head, torn/corrupt journal, retained receipts\n";return 0;
}catch(const std::exception& e){std::cerr<<e.what()<<'\n';return 1;}}
