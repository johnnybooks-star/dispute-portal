# syntax=docker/dockerfile:1.7@sha256:a57df69d0ea827fb7266491f2813635de6f17269be881f696fbfdf2d83dda33e
#
# Multi-stage build for the Dispute Portal services. Each service is its own target:
#
#   docker build --target gateway -t dispute-portal-gateway .
#   docker build --target api     -t dispute-portal-api .
#
# The .NET SDK and Node.js only exist in the build stages. Runtime images contain the published application on a
# chiseled base image: no shell, no package manager and a non-root user, which leaves very little to attack or patch.
#
# Every base image is pinned by version and digest. A tag can be moved to point at a different image; a digest cannot.
# Dependabot proposes updates to both.

# ---------- Web app ----------
FROM --platform=$BUILDPLATFORM node:26.13.1-alpine@sha256:6bd9ab43c0ec0190ca7b2d193906cb8b7edf6e7f4afa43ddeccd6452710bffb5 AS web-build
WORKDIR /web

# Install dependencies from the lock file first, so this layer is reused until a dependency changes.
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN --mount=type=cache,target=/root/.npm npm ci

COPY web/ ./
RUN npm run build

# ---------- .NET services ----------
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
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
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet restore src/Gateway/Gateway.csproj --locked-mode && \
    dotnet restore src/Disputes/Disputes.Api/Disputes.Api.csproj --locked-mode

# The git commit being built. The build context excludes .git, so CI passes it in; it becomes part of the version the
# services report in telemetry, for example 1.0.0+3f2a9c1...
ARG SOURCE_REVISION=""

# Framework-dependent, architecture-neutral output: the same build runs on amd64 and arm64 (AWS Graviton) images.
COPY src/ src/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet publish src/Gateway/Gateway.csproj -c Release --no-restore -p:UseAppHost=false \
        -p:SourceRevisionId="${SOURCE_REVISION}" -o /out/gateway && \
    dotnet publish src/Disputes/Disputes.Api/Disputes.Api.csproj -c Release --no-restore -p:UseAppHost=false \
        -p:SourceRevisionId="${SOURCE_REVISION}" -o /out/api

# ---------- Runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:2721816bf06e13da5a162a9e3ee759ae475697f75730e25cca647976034896e0 AS runtime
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
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.Gateway.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.Gateway.dll"]
