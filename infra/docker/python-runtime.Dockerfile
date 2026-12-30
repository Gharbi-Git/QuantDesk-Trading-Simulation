
# QuantDesk M05 - Python Core execution image.
#
# Phase 6.2: controlled local development only.
# Runtime isolation is enforced by the trusted launcher.
# This image alone is not a security boundary.

ARG PYTHON_BASE=python:3.12-slim-bookworm

FROM ${PYTHON_BASE}

ARG PYTHON_BASE

LABEL org.opencontainers.image.title="QuantDesk Python Core"
LABEL org.opencontainers.image.version="0.1.0"
LABEL org.opencontainers.image.description="QuantDesk isolated research runtime"
LABEL io.quantdesk.environment.id="python-core"
LABEL io.quantdesk.environment.version="0.1.0"
LABEL io.quantdesk.base.reference="${PYTHON_BASE}"

# Require an immutable base image reference.

RUN case "${PYTHON_BASE}" in \
        *@sha256:*) ;; \
        *) echo "A digest-pinned Python base image is required." >&2; exit 1 ;; \
    esac

# Dedicated unprivileged execution identity.

RUN groupadd --gid 65532 quantdesk \
    && useradd \
        --uid 65532 \
        --gid 65532 \
        --home-dir /scratch \
        --no-create-home \
        --no-log-init \
        --shell /usr/sbin/nologin \
        quantdesk

# QEC v1.0 execution filesystem.
#
# Source and input paths remain read-only.
# Writable locations will be mounted separately
# by the trusted execution infrastructure.

RUN mkdir -p \
        /workspace \
        /inputs \
        /datasets \
        /outputs \
        /scratch \
    && chown root:root \
        /workspace \
        /inputs \
        /datasets \
        /outputs \
        /scratch \
    && chmod 0555 \
        /workspace \
        /inputs \
        /datasets \
        /outputs \
        /scratch

# Prevent unnecessary cache and bytecode writes.
# User-specific writable locations are redirected
# into the bounded scratch filesystem.

ENV PYTHONUNBUFFERED=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONNOUSERSITE=1 \
    PYTHONUTF8=1 \
    HOME=/scratch \
    TMPDIR=/scratch \
    TMP=/scratch \
    TEMP=/scratch \
    XDG_CACHE_HOME=/scratch/.cache \
    XDG_CONFIG_HOME=/scratch/.config \
    XDG_DATA_HOME=/scratch/.local/share \
    PIP_NO_INDEX=1 \
    PIP_DISABLE_PIP_VERSION_CHECK=1

WORKDIR /workspace

USER 65532:65532

# The trusted runtime supplies a validated entry
# point using an argument vector, never a shell.

ENTRYPOINT ["/usr/local/bin/python3", "-B", "-u"]

CMD ["--version"]
