# syntax=docker/dockerfile:1.7
#
# Multi-stage build for the Dispute Portal services. Each service is its own target:
#
#   docker build --target gateway -t dispute-portal-gateway .
#   docker build --target api     -t dispute-portal-api .
#
# The .NET SDK and Node.js only exist in the build stages. Runtime images contain the published application on a
# chiseled base image: no shell, no package manager and a non-root user, which leaves very little to attack or patch.

ARG DOTNET_SDK_VERSION=10.0.405
ARG DOTNET_RUNTIME_VERSION=10.0.16
ARG NODE_VERSION=22.24.0

# ---------- Web app ----------
FROM --platform=$BUILDPLATFORM node:${NODE_VERSION}-alpine AS web-build
WORKDIR /web

# Install dependencies from the lock file first, so this layer is reused until a dependency changes.
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN --mount=type=cache,target=/root/.npm npm ci

COPY web/ ./
RUN npm run build

# ---------- .NET services ----------
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:${DOTNET_SDK_VERSION}-noble AS build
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

# Framework-dependent, architecture-neutral output: the same build runs on amd64 and arm64 (AWS Graviton) images.
COPY src/ src/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet publish src/Gateway/Gateway.csproj -c Release --no-restore -p:UseAppHost=false -o /out/gateway && \
    dotnet publish src/Disputes/Disputes.Api/Disputes.Api.csproj -c Release --no-restore -p:UseAppHost=false -o /out/api

# ---------- Runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_RUNTIME_VERSION}-noble-chiseled AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

FROM runtime AS api
COPY --from=build /out/api ./
# The image has no curl, so the application checks its own readiness endpoint (see HealthCheckCommand).
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.Disputes.Api.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.Disputes.Api.dll"]

FROM runtime AS gateway
COPY --from=build /out/gateway ./
COPY --from=web-build /web/dist ./wwwroot
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 \
    CMD ["dotnet", "DisputePortal.Gateway.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DisputePortal.Gateway.dll"]
