#pragma once
#include "quantdesk/exchange/durable_exchange.hpp"
#include <stdexcept>
namespace qd_lifecycle {
namespace d=quantdesk::exchange;
inline std::int64_t verify_drained(const std::filesystem::path& file,const std::string& epoch,std::int64_t expected) {
    if(expected<0||expected>2048) throw std::invalid_argument("Expected head outside current V4 capacity");
    d::DurableExchange journal(file,d::JournalMode::OpenExisting,epoch,d::JournalFormat::OutcomesV4);
    const auto head=journal.delivery_after(epoch,0,1).high_watermark;
    if(!journal.healthy()||head!=expected) throw std::runtime_error("Journal head mismatch");
    if(journal.view().open_order_count()!=0) throw std::runtime_error("Journal has open orders");
    return head;
}
}
