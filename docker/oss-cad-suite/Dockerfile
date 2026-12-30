# OSS CAD Suite Build

# OSS CAD Suite is released daily upstream. This pin moves to the newest release with every release
# of the extension. It stands above both stages, since the final one declares it as well: a new pin then
# installs the packages of that stage again, which the build cache would otherwise keep at their old state.
ARG RELEASE_TAG=2026-12-30

# Stage 1
FROM ubuntu@sha256:a8417def3fc37c2d8cf513fe69ef871d415a45a27847779fae461c5047710edd AS downloader

ENV DEBIAN_FRONTEND=noninteractive

RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates \
    libarchive-tools \
    wget \
    && rm -rf /var/lib/apt/lists/*

ARG RELEASE_TAG
ARG RELEASE_DATE=20261230
ARG ARCH=linux-x64
# SHA-256 of the release asset for the pinned tag/date/arch, as GitHub reports it in the asset's
# digest (GET /repos/YosysHQ/oss-cad-suite-build/releases/tags/<tag>). The build fails closed on a
# mismatch.
ARG OSS_CAD_SUITE_SHA256=8b2c0cdc6ec46ccb56b95962420b6a489040621ba5674ec73e62c8a55bbf83a5

# Download and verify integrity before extraction. bsdtar extracts, since the GNU tar of this base image
# calls openat2, which the x86-64 emulation on Apple Silicon does not implement: there it ends with
# "Function not implemented".
RUN wget --progress=dot:giga --retry-connrefused --read-timeout=60 --timeout=30 -O /tmp/oss-cad-suite.tgz \
    "https://github.com/YosysHQ/oss-cad-suite-build/releases/download/${RELEASE_TAG}/oss-cad-suite-${ARCH}-${RELEASE_DATE}.tgz" \
    && echo "${OSS_CAD_SUITE_SHA256}  /tmp/oss-cad-suite.tgz" | sha256sum -c - \
    && mkdir -p /opt \
    && bsdtar -xzf /tmp/oss-cad-suite.tgz -C /opt \
    && rm -f /tmp/oss-cad-suite.tgz \
    && rm -rf /opt/oss-cad-suite/lib/python3*/test

# Strip any suid/sgid bits from the prebuilt tools, then make the toolchain tree read-only. Fail closed:
# a chmod failure aborts the build rather than shipping an unstripped binary. `find -exec ... +` still
# exits 0 when no suid/sgid files are present. This runs here and not in the final stage, where changing
# the modes would store every file of the suite a second time in a layer of its own.
RUN find /opt/oss-cad-suite -xdev \( -perm -4000 -o -perm -2000 \) -type f -exec chmod a-s {} + \
    && chmod -R a-w /opt/oss-cad-suite

# Stage 2. CI names it to build it without its cache (.github/workflows/docker-build.yml).
FROM ubuntu@sha256:a8417def3fc37c2d8cf513fe69ef871d415a45a27847779fae461c5047710edd AS toolchain

LABEL org.opencontainers.image.authors="YosysHQ, Mert Torun"
LABEL org.opencontainers.image.title="OSS CAD Suite"
LABEL org.opencontainers.image.description="All-in-one container with 40+ open-source FPGA/EDA tools. Hardened for secure execution."
LABEL org.opencontainers.image.source="https://github.com/YosysHQ/oss-cad-suite-build"

ENV DEBIAN_FRONTEND=noninteractive
ENV LC_ALL=C.UTF-8
ENV LANG=C.UTF-8
ENV PYTHONDONTWRITEBYTECODE=1

ARG RELEASE_TAG

# Runtime dependencies. The native toolchain (gcc/g++/make/perl/libc6-dev/zlib1g-dev) is REQUIRED at
# runtime, not build-time scaffolding: the Verilator flow emits C++ from the HDL and compiles it into a
# simulation executable inside the container, so it cannot be dropped without losing Verilator support.
# The in-container-compiler escape exposure is mitigated by the non-privileged, cap-dropped,
# no-new-privileges, read-only-tooling execution posture, as a non-root user or, on a rootless
# runtime, as root of an unprivileged user namespace. python3 backs SymbiYosys and flow
# scripts. The base image is digest-pinned (above); the apt index it points at still serves rolling
# security updates, so a from-source rebuild is not bit-identical — reproducibility is anchored on the
# built image's recorded digest (the evaluation captures it per run), not on a Dockerfile rebuild.
RUN apt-get update && apt-get install -y --no-install-recommends \
    libgomp1 \
    libffi8 \
    tini \
    gcc \
    g++ \
    make \
    perl \
    python3 \
    libc6-dev \
    zlib1g-dev \
    && rm -rf /var/lib/apt/lists/* \
    && apt-get clean

# Copy tools. The parent is copied, since COPY would create the named target folder itself as writable.
COPY --from=downloader /opt /opt

ENV PATH="/opt/oss-cad-suite/bin:${PATH}"
WORKDIR /workspace

RUN (userdel -r ubuntu || true) \
    && (groupdel ubuntu || true) \
    && groupadd -g 1000 oneware \
    && useradd -u 1000 -g oneware -m -s /bin/bash oneware \
    && chown -R oneware:oneware /workspace

ENV TINI_SUBREAPER=1

# Entrypoint
ENTRYPOINT ["/usr/bin/tini", "-s", "--"]

# Non-root user
USER oneware

# Smoke test
RUN yosys --version && \
    nextpnr-ice40 --version && \
    nextpnr-ecp5 --version && \
    ghdl --version
