
# QuantDesk M05 Strategy Runner.
#
# The build stage compiles the trusted runner
# and the dedicated source provisioner.
#
# The test stage verifies Linux-specific behavior
# and strict lint compliance.

FROM rust:1.100.0-bookworm AS build

WORKDIR /repo

COPY rust-toolchain.toml ./

COPY services/strategy-runner/ ./services/strategy-runner/

# Authoritative M03 Unicode case-folding table.

COPY apps/api/src/QuantDesk.Modules/StrategyRegistry/Domain/Rules/Unicode/CaseFolding-16.0.0.txt \
     ./apps/api/src/QuantDesk.Modules/StrategyRegistry/Domain/Rules/Unicode/CaseFolding-16.0.0.txt

WORKDIR /repo/services/strategy-runner

RUN set -eu; \
    cargo build --release --locked --bins \
        --message-format=json-render-diagnostics \
        > /tmp/quantdesk-artifacts.jsonl \
        || { cat /tmp/quantdesk-artifacts.jsonl; exit 1; }; \
    mkdir -p /opt/quantdesk/bin; \
    for binary in quantdesk-strategy-runner source-provisioner; do \
        artifact="$( \
            grep -F '"reason":"compiler-artifact"' \
                /tmp/quantdesk-artifacts.jsonl \
            | grep -F "\"name\":\"${binary}\"" \
            | grep -F '"kind":["bin"]' \
            | sed -n 's/.*"executable":"\([^"]*\)".*/\1/p' \
        )"; \
        test -n "$artifact"; \
        test -f "$artifact"; \
        test -x "$artifact"; \
        install -m 0755 "$artifact" "/opt/quantdesk/bin/$binary"; \
        echo "Exported binary: $binary from $artifact"; \
    done; \
    rm /tmp/quantdesk-artifacts.jsonl; \
    ls -lh /opt/quantdesk/bin


# Dedicated Linux test target.

FROM build AS test

WORKDIR /repo

RUN rustup component add clippy --toolchain 1.100.0

COPY tests/contracts/fixtures/source-archives/v1/ \
     ./tests/contracts/fixtures/source-archives/v1/
COPY tests/contracts/fixtures/source-archives/v2/ \
     ./tests/contracts/fixtures/source-archives/v2/

# Authoritative shared C#/Rust worker protocol fixtures.
# Required by Phase 9B compatibility tests.

COPY contracts/fixtures/worker-private/v1/ \
     ./contracts/fixtures/worker-private/v1/

RUN mkdir -p /home/quantdesk \
    && chown -R 65532:65532 \
        /repo \
        /usr/local/cargo \
        /home/quantdesk

ENV HOME=/home/quantdesk

USER 65532:65532

WORKDIR /repo/services/strategy-runner

RUN cargo test --locked --offline

RUN cargo clippy --all-targets --locked --offline -- -D warnings


# ---------------------------------------------------
# Dedicated trusted source provisioning image
# ---------------------------------------------------
#
# This image receives an immutable input archive
# and a dedicated source volume.
#
# It contains no Python runtime, compiler tools,
# Docker client or Docker socket.

FROM debian:bookworm-slim AS source-provisioner

COPY --from=build \
    /opt/quantdesk/bin/source-provisioner \
    /usr/local/bin/source-provisioner

# Initialize the image directory used for fresh
# Docker volume copy-up.
#
# The source materializer requires non-root
# ownership and exact private directory mode 0700.

RUN install -d -o 65532 -g 65532 -m 0700 /staging \
    && install -d -m 0755 /input \
    && printf 'quantdesk-source-volume-v1\n' \
        > /staging/.quantdesk-source-volume-v1 \
    && chown 65532:65532 \
        /staging/.quantdesk-source-volume-v1 \
    && chmod 0444 \
        /staging/.quantdesk-source-volume-v1

USER 65532:65532

WORKDIR /input

ENTRYPOINT ["/usr/local/bin/source-provisioner"]


# ---------------------------------------------------
# Minimal trusted runner runtime
# ---------------------------------------------------
#
# Keep this as the final default build target.

FROM debian:bookworm-slim AS runtime

COPY --from=build \
    /opt/quantdesk/bin/quantdesk-strategy-runner \
    /usr/local/bin/quantdesk-strategy-runner

USER 65532:65532

ENTRYPOINT ["/usr/local/bin/quantdesk-strategy-runner"]
