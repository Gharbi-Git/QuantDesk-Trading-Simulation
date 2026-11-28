cmake_minimum_required(VERSION 3.25)
project(QuantDeskJournalLifecycle LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
get_filename_component(exchange "${CMAKE_CURRENT_SOURCE_DIR}/../../.." ABSOLUTE)
add_library(qd_lifecycle_domain STATIC
  "${exchange}/src/commands/order.cpp" "${exchange}/src/commands/exchange.cpp"
  "${exchange}/src/orderbook/order_book.cpp" "${exchange}/src/persistence/durable_exchange.cpp"
  "${exchange}/src/persistence/execution_identity.cpp")
target_include_directories(qd_lifecycle_domain PUBLIC "${exchange}/include")
add_executable(qd_journal_verify journal_verify.cpp)
target_link_libraries(qd_journal_verify PRIVATE qd_lifecycle_domain)
add_executable(qd_journal_verify_tests journal_verify_tests.cpp)
target_link_libraries(qd_journal_verify_tests PRIVATE qd_lifecycle_domain)
enable_testing()
add_test(NAME journal_verify COMMAND qd_journal_verify_tests)
