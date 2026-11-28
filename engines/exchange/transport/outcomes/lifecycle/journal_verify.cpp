#include "journal_verify.hpp"
#include <charconv>
#include <iostream>
#include <string>
#ifdef _WIN32
int wmain(int argc,wchar_t** argv) {
#else
int main(int argc,char** argv) {
#endif
    try {
        if(argc!=4) throw std::invalid_argument("Usage: qd_journal_verify SNAPSHOT EPOCH EXPECTED_HEAD");
        const auto epoch=std::filesystem::path(argv[2]).string();
        const auto text=std::filesystem::path(argv[3]).string();
        std::int64_t expected=0;
        auto [end,ec]=std::from_chars(text.data(),text.data()+text.size(),expected);
        if(ec!=std::errc{}||end!=text.data()+text.size()) throw std::invalid_argument("Invalid expected head");
        auto head=qd_lifecycle::verify_drained(std::filesystem::path(argv[1]),epoch,expected);
        std::cout<<"VERIFIED V4 DRAINED "<<head<<'\n';return 0;
    } catch(const std::exception& e) {std::cerr<<"Journal verification refused: "<<e.what()<<'\n';return 1;}
}
