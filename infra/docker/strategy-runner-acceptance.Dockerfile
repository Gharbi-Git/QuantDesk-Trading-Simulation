
# QuantDesk M05 E4 — trusted native acceptance image.
#
# DEVELOPMENT ACCEPTANCE ONLY.
#
# This image is derived from the validated Linux test
# image and adds the Docker CLI.
#
# It must never be used to execute researcher code.
#
# Docker socket access and native host namespace access
# are reserved exclusively for trusted acceptance.

ARG CLI_IMAGE=docker:cli

ARG TEST_IMAGE=quantdesk-strategy-runner:m05-test

FROM ${CLI_IMAGE} AS docker-cli

FROM ${TEST_IMAGE}

USER root

COPY --from=docker-cli \
    /usr/local/bin/docker \
    /usr/local/bin/docker

RUN /usr/local/bin/docker --version

WORKDIR /repo/services/strategy-runner

# Keep the ordinary image identity unprivileged.
#
# The trusted acceptance invocation must explicitly
# request its administrative development identity.
USER 65532:65532
