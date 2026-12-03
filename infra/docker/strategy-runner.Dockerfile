
# QuantDesk M05 Strategy Runner.
#
# Source archive and workspace validation are implemented.
# OCI sandbox supervision remains under development.

FROM rust:1.100.0-bookworm AS build

WORKDIR /repo

COPY rust-toolchain.toml ./

COPY services/strategy-runner/ ./services/strategy-runner/

# Authoritative M03 Unicode 16.0 case-folding table.
# The Rust runner embeds the exact same data.

COPY apps/api/src/QuantDesk.Modules/StrategyRegistry/Domain/Rules/Unicode/CaseFolding-16.0.0.txt \
     ./apps/api/src/QuantDesk.Modules/StrategyRegistry/Domain/Rules/Unicode/CaseFolding-16.0.0.txt

WORKDIR /repo/services/strategy-runner

RUN cargo build --release --locked

FROM debian:bookworm-slim

COPY --from=build \
    /repo/services/strategy-runner/target/release/quantdesk-strategy-runner \
    /usr/local/bin/quantdesk-strategy-runner

USER 65532:65532

ENTRYPOINT ["/usr/local/bin/quantdesk-strategy-runner"]
