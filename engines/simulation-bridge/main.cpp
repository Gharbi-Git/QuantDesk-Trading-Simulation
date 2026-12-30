// Stateless, local-only adapter to the existing native order book. No network or persistence.
// Input: QD_SIM_1 <open-count>, ordered resting rows, then one incoming row.
// Row: order-id account-id B|S price-units quantity GTC|IOC.
#include "quantdesk/exchange/order_book.hpp"
#include <iostream>
#include <stdexcept>
#include <string>
using namespace quantdesk::exchange;
static LimitOrderRequest read_order() {
    std::string id,account,side,tif; Price price; Quantity qty;
    if (!(std::cin>>id>>account>>side>>price>>qty>>tif) ||
        (side!="B"&&side!="S") || (tif!="GTC"&&tif!="IOC") ||
        price<=0 || price>100000000 || qty<=0 || qty>1000)
        throw std::invalid_argument("Invalid bridge row");
    return {id,account,"session","SIM-EQ",side=="B"?Side::Buy:Side::Sell,price,qty,
        tif=="GTC"?TimeInForce::GoodTillCancelled:TimeInForce::ImmediateOrCancel};
}
int main() {
    try {
        std::string protocol; int n;
        if (!(std::cin>>protocol>>n) || protocol!="QD_SIM_1" || n<0 || n>1000)
            throw std::invalid_argument("Invalid header");
        OrderBook book("session","SIM-EQ");
        for(int i=0;i<n;++i) {
            auto r=read_order(); auto qty=r.quantity;
            if(r.time_in_force!=TimeInForce::GoodTillCancelled) throw std::invalid_argument("Invalid resting policy");
            auto result=book.submit(std::move(r));
            if(!result.executions.empty() || result.open_quantity!=qty) throw std::invalid_argument("Crossed persisted book");
        }
        auto incoming=read_order(); auto side=incoming.side;
        std::string extra; if(std::cin>>extra) throw std::invalid_argument("Trailing input");
        auto result=book.submit(std::move(incoming));
        std::cout<<"OK "<<result.executions.size()<<"\n";
        for(const auto& e: result.executions)
            std::cout<<(side==Side::Buy?e.sell_order_id:e.buy_order_id)<<" "<<e.quantity<<" "<<e.price<<"\n";
        return 0;
    } catch(const std::invalid_argument& e) {
        if(std::string(e.what())=="Self-trade prevented") {std::cout<<"SELF_TRADE\n";return 0;}
        std::cerr<<"Invalid native bridge input\n";return 2;
    } catch(...) { std::cerr<<"Native bridge failed\n";return 3; }
}
