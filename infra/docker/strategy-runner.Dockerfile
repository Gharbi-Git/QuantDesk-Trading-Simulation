
# QuantDesk M05 Strategy Runner.
#
# The build stage compiles the trusted runner.
# The test stage verifies Linux-specific behavior
# and strict lint compliance under a non-root identity.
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
# Compiler tools and test fixtures are not copied
# into the final runner runtime image.

FROM build AS test

WORKDIR /repo

# Linux-specific lint validation requires Clippy.

RUN rustup component add clippy --toolchain 1.100.0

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

# Standard Linux regression suite.
#
# Storage fault injection is executed separately
# with a dedicated bounded tmpfs.

RUN cargo test --locked --offline

# Validate all Linux-specific library, binary,
# example and integration test code.

RUN cargo clippy --all-targets --locked --offline -- -D warnings


# Minimal trusted runner runtime.

FROM debian:bookworm-slim AS runtime

COPY --from=build \
    /repo/services/strategy-runner/target/release/quantdesk-strategy-runner \
    /usr/local/bin/quantdesk-strategy-runner

USER 65532:65532

ENTRYPOINT ["/usr/local/bin/quantdesk-strategy-runner"]
