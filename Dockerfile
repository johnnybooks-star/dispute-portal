# syntax=docker/dockerfile:1.7@sha256:a57df69d0ea827fb7266491f2813635de6f17269be881f696fbfdf2d83dda33e
#
# Multi-stage build for the Dispute Portal.
#
#   docker build -t dispute-portal . && docker run -p 127.0.0.1:8080:8080 dispute-portal
#       The default target: the whole portal in one container (PostgreSQL, API and gateway), for trying it out.
#       Open http://localhost:8080.
#
#   docker build --target gateway -t dispute-portal-gateway .
#   docker build --target api     -t dispute-portal-api .
#       The production images, one per service, as docker compose and Kubernetes run them.
#
# The .NET SDK and Node.js only exist in the build stages. Runtime images contain the published application on a
# chiseled base image: no shell, no package manager and a non-root user, which leaves very little to attack or patch.
#
# Every base image is pinned by version and digest. A tag can be moved to point at a different image; a digest cannot.
# Dependabot proposes updates to both.

# ---------- Web app ----------
FROM --platform=$BUILDPLATFORM node:22.24.0-alpine@sha256:2dcba0c1231f6aeb65339ab6c76a46f4c1e5f697de5a48243abdcbf50edbc498 AS web-build
WORKDIR /web

# Install dependencies from the lock file first, so this layer is reused until a dependency changes.
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN --mount=type=cache,target=/root/.npm npm ci

COPY web/ ./
RUN npm run build

# ---------- .NET services ----------
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /src

# Restore from the project and lock files only, so this layer is reused until a dependency changes.
# --locked-mode fails the build if a lock file does not match its project.
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/BuildingBlocks/BuildingBlocks.csproj src/BuildingBlocks/packages.lock.json src/BuildingBlocks/
COPY src/Contracts/Contracts.csproj src/Contracts/packages.lock.json src/Contracts/
COPY src/Disputes/Disputes.Domain/Disputes.Domain.csproj src/Disputes/Disputes.Domain/packages.lock.json src/Disputes/Disputes.Domain/
COPY src/Disputes/Disputes.Application/Disputes.Application.csproj src/Disputes/Disputes.Application/packages.lock.json src/Disputes/Disputes.Application/
COPY src/Disputes/Disputes.Infrastructure/Disputes.Infrastructure.csproj src/Disputes/Disputes.Infrastructure/packages.lock.json src/Disputes/Disputes.Infrastructure/
COPY src/Disputes/Disputes.Api/Disputes.Api.csproj src/Disputes/Disputes.Api/packages.lock.json src/Disputes/Disputes.Api/
COPY src/Gateway/Gateway.csproj src/Gateway/packages.lock.json src/Gateway/
COPY src/Worker/Worker.csproj src/Worker/packages.lock.json src/Worker/
COPY src/Notifications/Notifications.csproj src/Notifications/packages.lock.json src/Notifications/
COPY src/BankSimulator/BankSimulator.csproj src/BankSimulator/packages.lock.json src/BankSimulator/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet restore src/Gateway/Gateway.csproj --locked-mode && \
    dotnet restore src/Disputes/Disputes.Api/Disputes.Api.csproj --locked-mode && \
    dotnet restore src/Worker/Worker.csproj --locked-mode && \
    dotnet restore src/Notifications/Notifications.csproj --locked-mode && \
    dotnet restore src/BankSimulator/BankSimulator.csproj --locked-mode

# The git commit being built. The build context excludes .git, so CI passes it in; it becomes part of the version the
# services report in telemetry, for example 1.0.0+3f2a9c1...
ARG SOURCE_REVISION=""

# Framework-dependent, architecture-neutral output: the same build runs on amd64 and arm64 (AWS Graviton) images.
COPY src/ src/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet publish src/Gateway/Gateway.csproj -c Release --no-restore -p:UseAppHost=false \
        -p:SourceRevisionId="${SOURCE_REVISION}" -o /out/gateway && \
    dotnet publish src/Disputes/Disputes.Api/Disputes.Api.csproj -c Release --no-restore -p:UseAppHost=false \
        -p:SourceRevisionId="${SOURCE_REVISION}" -o /out/api && \
    dotnet publish src/Worker/Worker.csproj -c Release --no-restore -p:UseAppHost=false \
        -p:SourceRevisionId="${SOURCE_REVISION}" -o /out/worker && \
    dotnet publish src/Notifications/Notifications.csproj -c Release --no-restore -p:UseAppHost=false \
        -p:SourceRevisionId="${SOURCE_REVISION}" -o /out/notifications && \
    dotnet publish src/BankSimulator/BankSimulator.csproj -c Release --no-restore -p:UseAppHost=false \
        -p:SourceRevisionId="${SOURCE_REVISION}" -o /out/bank-simulator

# ---------- Runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:b0d2fb5222beaf8dd6501192a8cafbef42a04fcfcc72602ecd4c4e756aacc2fb AS runtime
ARG SOURCE_REVISION=""
LABEL org.opencontainers.image.source="https://github.com/johnnybooks-star/dispute-portal" \
      org.opencontainers.image.revision="${SOURCE_REVISION}"
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

FROM runtime AS api
COPY --from=build /out/api ./
# The image has no curl, so the application checks itself (see HealthCheckCommand). The container health check uses
# liveness: some platforms restart unhealthy containers, and a database outage must never cause restarts (ADR-0016).
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.Disputes.Api.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.Disputes.Api.dll"]

FROM runtime AS gateway
COPY --from=build /out/gateway ./
COPY --from=web-build /web/dist ./wwwroot
# Health answers only on 8081, which is never published, so it is not reachable from the internet (see
# ServiceDefaults). Only 8080 is exposed.
ENV ASPNETCORE_HTTP_PORTS="8080;8081" \
    Management__Port=8081
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.Gateway.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.Gateway.dll"]

# The outbox relay (ADR-0005). It serves nothing but health checks, so it listens only on the management port.
FROM runtime AS worker
COPY --from=build /out/worker ./
ENV ASPNETCORE_HTTP_PORTS=8081 \
    Management__Port=8081
EXPOSE 8081
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.Worker.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.Worker.dll"]

# Reads dispute events and records client messages (ADR-0019). Like the worker, it serves only health checks.
FROM runtime AS notifications
COPY --from=build /out/notifications ./
ENV ASPNETCORE_HTTP_PORTS=8081 \
    Management__Port=8081
EXPOSE 8081
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.Notifications.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.Notifications.dll"]

# The bank's systems the portal calls, with fictional data, for the compose stack (the demo image simulates core
# banking in-process and sends no messages). Core banking over gRPC on 8080, HTTP/2 only; the messaging gateway on
# 8082 and health on 8081, both HTTP/1.
FROM runtime AS bank-simulator
COPY --from=build /out/bank-simulator ./
ENV ASPNETCORE_HTTP_PORTS="8080;8081;8082" \
    Management__Port=8081 \
    Messaging__Port=8082
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.BankSimulator.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.BankSimulator.dll"]

# ---------- Single-container demo (the default target, so it must stay last) ----------
# PostgreSQL comes from the same pinned image that docker compose and the database tests use, so the demo runs the
# schema on the same version. The .NET runtime comes from Microsoft's image for the same Alpine release.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine3.25@sha256:3ba74c4b828c5a814f17b7089997ad2f03833b660349d0e2b1f6ef986260026a AS dotnet-alpine

FROM postgres:18.7-alpine@sha256:4239b4eefbca93fc6c8acc998198c6fdccfdf74d1c05f4aebf882998bdc01411 AS demo
ARG SOURCE_REVISION=""
LABEL org.opencontainers.image.source="https://github.com/johnnybooks-star/dispute-portal" \
      org.opencontainers.image.revision="${SOURCE_REVISION}" \
      org.opencontainers.image.description="Dispute Portal demo: fictional data, not a Capitec product"

# The native libraries .NET needs that the PostgreSQL image does not already have, su-exec to start each process as
# its own user, and one user each for the API and the gateway (no shell, no home).
# krb5-libs is upgraded because the base image's copy has a fixed denial-of-service flaw, and busybox with its two
# companion packages (busybox-binsh, ssl_client) because CVE-2026-124747 is fixed in 1.38.0-r12, which the base image
# does not carry yet. gosu, which the PostgreSQL image ships for its own entry point, is removed: this image starts
# everything with su-exec, and gosu's Go runtime carries dozens of known flaws that would never be exercised here.
RUN apk add --no-cache libgcc libstdc++ ca-certificates-bundle su-exec \
    && apk upgrade --no-cache krb5-libs busybox busybox-binsh ssl_client \
    && rm -f /usr/local/bin/gosu \
    && adduser -S -D -H -s /sbin/nologin api \
    && adduser -S -D -H -s /sbin/nologin gateway
COPY --from=dotnet-alpine /usr/share/dotnet /usr/share/dotnet
RUN ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet

COPY --from=build /out/api /app/api
COPY --from=build /out/gateway /app/gateway
COPY --from=web-build /web/dist /app/gateway/wwwroot
COPY --chmod=0755 deploy/demo/start.sh /usr/local/bin/dispute-portal-demo

# Everyone who opens the demo is signed in as its one fictional client, and the staff workbench offers three fictional
# personas (see src/Gateway/DemoIdentity.cs).
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true \
    ASPNETCORE_HTTP_PORTS="8080;8081" \
    Management__Port=8081 \
    AllowedHosts="localhost;127.0.0.1" \
    DemoIdentity__CustomerId=0193f1a2-5a1e-7000-8000-00000000d001 \
    DemoIdentity__Staff__lerato__Id=0193f1a2-5a1e-7000-8000-00000000a001 \
    DemoIdentity__Staff__lerato__Role=Agent \
    DemoIdentity__Staff__lerato__Name=Lerato \
    DemoIdentity__Staff__sipho__Id=0193f1a2-5a1e-7000-8000-00000000a002 \
    DemoIdentity__Staff__sipho__Role=Agent \
    DemoIdentity__Staff__sipho__Name=Sipho \
    DemoIdentity__Staff__johan__Id=0193f1a2-5a1e-7000-8000-00000000b001 \
    DemoIdentity__Staff__johan__Role=Supervisor \
    DemoIdentity__Staff__johan__Name=Johan

# The entry point starts as root only to start PostgreSQL, the API and the gateway as their own users, and to stop
# them cleanly; it runs no application code itself. See deploy/demo/start.sh.
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=5s --start-period=60s --retries=3 \
    CMD ["su-exec", "gateway", "dotnet", "/app/gateway/DisputePortal.Gateway.dll", "--healthcheck"]
ENTRYPOINT ["/usr/local/bin/dispute-portal-demo"]
CMD []
