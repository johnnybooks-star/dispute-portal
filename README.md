# Dispute Portal

> **Demo environment - fictional data - not a Capitec product.**

A transactions dispute portal built for the Capitec Senior Full Stack Engineer III (Capitec Insurance) assessment,
brief 2: clients view their transactions, dispute the ones that are wrong and keep a full history of every dispute,
while agents and supervisors work the cases behind it.

**Stack:** C# and .NET 10, ASP.NET Core, PostgreSQL, Apache Kafka, Valkey, React 19 with TypeScript, Docker,
Kubernetes (Helm), Terraform on AWS, GitHub Actions and OpenTelemetry.

## Run it with Docker

You need Docker with Compose v2.

```bash
cp .env.example .env          # then set POSTGRES_PASSWORD, or run `make up`, which generates one
docker compose up --build --wait
```

| What | Where |
|---|---|
| Web app | http://localhost:8080 |
| API, through the gateway | http://localhost:8080/api/v1/status |
| Grafana: traces, metrics and logs | http://localhost:3000 |

To follow one request across services, open Grafana, go to **Explore**, choose the **Tempo** data source and search
for traces from the `gateway` service. Each trace shows the gateway span and the `disputes-api` span it called.

Stop with `docker compose down` (keeps the database) or `docker compose down --volumes` (deletes it).

## Develop locally

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (version pinned in `global.json`) and
Node.js 22 (CI uses the exact version in `.nvmrc`; 22.12 or later works locally).

```bash
dotnet build DisputePortal.slnx
dotnet test --solution DisputePortal.slnx

npm --prefix web ci
npm --prefix web run lint
npm --prefix web run build
```

To run the services from source: start the database with `docker compose up postgres --wait`, set `PGPASSWORD` to the
password from `.env`, then run `dotnet run --project src/Disputes/Disputes.Api` (port 5101),
`dotnet run --project src/Gateway` (port 8080) and `npm --prefix web run dev` (port 5173, which sends `/api` calls to
the gateway).

## Architecture so far

```mermaid
flowchart LR
  browser([Browser]) -- HTTP :8080 --> gateway[Gateway<br/>routing, security headers,<br/>hosts the web app]
  gateway -- /api --> api[Disputes API<br/>x2 instances]
  api --> postgres[(PostgreSQL)]
  gateway -. traces, metrics, logs .-> lgtm[(Grafana LGTM)]
  api -. traces, metrics, logs .-> lgtm
```

Only the gateway is exposed. Service boundaries are explained in [ADR-0003](docs/adr/0003-service-boundaries.md).

## Roadmap

| Step | Scope | Status |
|---|---|---|
| Foundations | Repository layout, build guard rails, architecture tests, CI | Done |
| Walking skeleton | Gateway, API, health checks, compose stack, tracing | Done |
| Domain and data | State machine, eligibility rules, PostgreSQL schema, audit chain | Next |
| Core banking simulator | gRPC read path, caching, resilience | Planned |
| Disputes and history | Commands, idempotency, evidence, active and history views | Planned |
| Events | Outbox, Kafka, notifications, live updates | Planned |
| Agents and money | Work queue, approvals, resolution saga, webhooks, SLA sweeper | Planned |
| User interface | Customer app, agent workbench, supervisor and ops views | Planned |
| Security hardening | OIDC with a backend-for-frontend, threat model, security test suite | Planned |
| Operations | SLOs, alerts, runbooks, load and chaos tests, backup and restore | Planned |
| Delivery | Helm chart, Terraform, signed images, single-container demo | Planned |

## Controls

Each control links to where it is implemented and how it is proven.

| Control | Implementation | Proof |
|---|---|---|
| Browser security headers (CSP without inline scripts, HSTS, nosniff, no framing, no referrer) on every response the gateway produces; proxied responses cannot weaken them, and server software headers are removed | [`SecurityHeadersMiddleware`](src/Gateway/SecurityHeadersMiddleware.cs) | [`SecurityHeadersTests`](tests/Gateway.Tests/SecurityHeadersTests.cs) |
| API responses are not cached by browsers or shared caches unless the service allows it | [`SecurityHeadersMiddleware`](src/Gateway/SecurityHeadersMiddleware.cs) | [`SecurityHeadersTests`](tests/Gateway.Tests/SecurityHeadersTests.cs) |
| Requests for unknown host names are rejected | `AllowedHosts` in [gateway settings](src/Gateway/appsettings.json) | [`SecurityHeadersTests`](tests/Gateway.Tests/SecurityHeadersTests.cs) |
| Trace context, baggage and `X-Real-IP` sent by callers are never forwarded; every request starts a new trace at the gateway | [`TraceContextBoundary`](src/Gateway/TraceContextBoundary.cs), [gateway settings](src/Gateway/appsettings.json) | [`RoutingTests`](tests/Gateway.Tests/RoutingTests.cs) |
| One trace follows a request from the gateway into the API | [`Telemetry`](src/BuildingBlocks/Hosting/Telemetry.cs) | [`RoutingTests`](tests/Gateway.Tests/RoutingTests.cs) compares the exported gateway span with the trace the API received |
| Errors are problem details with a trace id; exception messages and stack traces never reach the caller; upstream failures return 502 without internal details | [`ServiceDefaults`](src/BuildingBlocks/Hosting/ServiceDefaults.cs) | [`ErrorHandlingTests`](tests/Disputes.Api.Tests/ErrorHandlingTests.cs), [`StatusEndpointTests`](tests/Disputes.Api.Tests/StatusEndpointTests.cs), [`RoutingTests`](tests/Gateway.Tests/RoutingTests.cs) |
| Liveness never depends on other systems; readiness fails only when PostgreSQL is down | [`ServiceDefaults`](src/BuildingBlocks/Hosting/ServiceDefaults.cs), [ADR-0016](docs/adr/0016-health-probes.md) | [`HealthEndpointTests`](tests/Disputes.Api.Tests/HealthEndpointTests.cs) |
| Hashed assets cached for a year; `index.html` revalidated on every load | [`WebAppHosting`](src/Gateway/WebAppHosting.cs) | [`WebAppHostingTests`](tests/Gateway.Tests/WebAppHostingTests.cs) |
| Runtime images have no shell and no setuid or setgid files, and run as a non-root user; containers run with a read-only file system and no Linux capabilities | [`Dockerfile`](Dockerfile), [`docker-compose.yml`](docker-compose.yml) | Container stack job in [CI](.github/workflows/ci.yml) checks the user, the absence of a shell, and every file in the images for setuid and setgid bits |
| Domain has no dependencies; Application depends only on Domain | [`src/Disputes`](src/Disputes) | [`DependencyRuleTests`](tests/Architecture.Tests/DependencyRuleTests.cs) checks lock files and compiled assemblies |
| Packages excluded by [ADR-0015](docs/adr/0015-licence-hygiene.md), and their extensions, never enter the .NET build, directly or transitively | [`Directory.Packages.props`](Directory.Packages.props), lock files | [`LicenceHygieneTests`](tests/Architecture.Tests/LicenceHygieneTests.cs) |
| No `dangerouslySetInnerHTML`, `eval`, `new Function`, string timers or `javascript:` URLs in the front end | [`web/.oxlintrc.json`](web/.oxlintrc.json) | `npm run lint:rules` proves each rule fires on [a fixture](web/lint-fixtures/banned-patterns.tsx) |
| No dependencies with known vulnerabilities | NuGet audit in [`Directory.Build.props`](Directory.Build.props) (moderate and above); `npm audit` (high and above); Trivy scan of the runtime images, including the .NET runtime and OS packages (high and above, where a fix exists); accepted risks expire, see [SECURITY.md](SECURITY.md#accepted-risks) | Restore, audit and image scan steps in [CI](.github/workflows/ci.yml) |
| Packages come only from nuget.org; npm install scripts are disabled | [`nuget.config`](nuget.config), [`web/.npmrc`](web/.npmrc) | Restore and install in [CI](.github/workflows/ci.yml) |
| Reproducible builds | SDK, analyser rules and Node.js pinned; container images pinned by version and digest; central package versions; committed lock files | Locked-mode restore in [CI](.github/workflows/ci.yml) |
| No secrets in the repository | `.gitignore`, `.env.example` | gitleaks over full history in [CI](.github/workflows/ci.yml), binary verified by a pinned hash |

## Decisions

Architecture decisions are recorded in [`docs/adr`](docs/adr).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md).
