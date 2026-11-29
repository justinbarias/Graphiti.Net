# SQL Server 2025 with full-text search, for the driver spike of plan 0008.
# Microsoft supports this image only on x86-64 hosts. On an arm64 host it runs under emulation.
#
# The base image is pinned by digest, and the two packages are pinned to the version of the
# server in that image (17.0.5065.9, RTM-CU11). Change the three values together.
ARG MSSQL_IMAGE=mcr.microsoft.com/mssql/server:2025-latest@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9
FROM --platform=linux/amd64 ${MSSQL_IMAGE}

ARG MSSQL_PACKAGE_VERSION=17.0.5065.9-3

USER root

# The base image holds the server as plain files, not as a package. The package `mssql-server-fts`
# depends on the package `mssql-server`, so both are installed in the same version.
# The base image has the Microsoft signing key in /usr/share/keyrings/microsoft-prod.gpg.
RUN wget -qO /etc/apt/sources.list.d/mssql-server-2025.list \
        https://packages.microsoft.com/config/ubuntu/24.04/mssql-server-2025.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends \
        "mssql-server=${MSSQL_PACKAGE_VERSION}" \
        "mssql-server-fts=${MSSQL_PACKAGE_VERSION}" \
    && rm -rf /var/lib/apt/lists/* \
    && chown -R mssql /var/opt/mssql

USER mssql

HEALTHCHECK --interval=5s --timeout=5s --start-period=60s --retries=30 \
    CMD /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -Q "SELECT 1" -b -o /dev/null || exit 1
