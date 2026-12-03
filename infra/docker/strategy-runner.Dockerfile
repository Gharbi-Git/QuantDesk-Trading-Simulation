
# QuantDesk M05 Strategy Runner.
#
# The build stage compiles the trusted runner.
# The test stage verifies Linux-specific behavior
# under a non-root execution identity.
#
# OCI sandbox supervision remains under development.

FROM rust:1.100.0-bookworm AS build

WORKDIR /repo

COPY rust-toolchain.toml ./

COPY services/strategy-runner/ ./services/strategy-runner/

# Authoritative M03 Unicode case-folding table.

COPY apps/api/src/QuantDesk.Modules/StrategyRegistry/Domain/Rules/Unicode/CaseFolding-16.0.0.txt \
     ./apps/api/src/QuantDesk.Modules/StrategyRegistry/Domain/Rules/Unicode/CaseFolding-16.0.0.txt

WORKDIR /repo/services/strategy-runner

RUN cargo build --release --locked


# Dedicated Linux test target.
#
# This stage is not included in the final
# runner runtime image.

FROM build AS test

WORKDIR /repo

# Existing cross-language archive fixtures.

COPY tests/contracts/fixtures/source-archives/v1/ \
     ./tests/contracts/fixtures/source-archives/v1/

# Allow the non-root test identity to compile
# test targets and create private test directories.

RUN mkdir -p /home/quantdesk \
    && chown -R 65532:65532 \
        /repo \
        /usr/local/cargo \
        /home/quantdesk

ENV HOME=/home/quantdesk

USER 65532:65532

WORKDIR /repo/services/strategy-runner

RUN cargo test --locked --offline


# Minimal trusted runner runtime.

FROM debian:bookworm-slim AS runtime

COPY --from=build \
    /repo/services/strategy-runner/target/release/quantdesk-strategy-runner \
    /usr/local/bin/quantdesk-strategy-runner

USER 65532:65532

ENTRYPOINT ["/usr/local/bin/quantdesk-strategy-runner"]
