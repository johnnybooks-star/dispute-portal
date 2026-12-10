# Dispute Portal

> **Demo environment - fictional data - not a Capitec product.**

A transactions dispute portal built for the Capitec Senior Full Stack Engineer III (Capitec Insurance) assessment,
brief 2: clients view their transactions, dispute the ones that are wrong and keep a full history of every dispute,
while agents and supervisors work the cases behind it.

**Stack:** C# and .NET 10, ASP.NET Core, PostgreSQL, Apache Kafka, Valkey, React 19 with TypeScript, Docker,
Kubernetes (Helm), Terraform on AWS, GitHub Actions and OpenTelemetry.

## Getting started

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (version pinned in `global.json`) and
Node.js 22 (CI uses the exact version in `.nvmrc`; 22.12 or later works locally).

```bash
dotnet build DisputePortal.slnx
dotnet test --solution DisputePortal.slnx

npm --prefix web ci
npm --prefix web run lint
npm --prefix web run build
npm --prefix web run dev
```

The full stack with `docker compose up --build`, and the single-container demo with
`docker build -t dispute-portal . && docker run -p 8080:8080 dispute-portal`, are on the roadmap below.

## Roadmap

| Step | Scope | Status |
|---|---|---|
| Foundations | Repository layout, build guard rails, architecture tests, CI | Done |
| Walking skeleton | Gateway, API, health checks, compose stack, tracing | Next |
| Domain and data | State machine, eligibility rules, PostgreSQL schema, audit chain | Planned |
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
| Domain has no dependencies; Application depends only on Domain | [`src/Disputes`](src/Disputes) | [`DependencyRuleTests`](tests/Architecture.Tests/DependencyRuleTests.cs) checks lock files and compiled assemblies |
| Packages excluded by [ADR-0015](docs/adr/0015-licence-hygiene.md), and their extensions, never enter the .NET build, directly or transitively | [`Directory.Packages.props`](Directory.Packages.props), lock files | [`LicenceHygieneTests`](tests/Architecture.Tests/LicenceHygieneTests.cs) |
| No `dangerouslySetInnerHTML`, `eval`, `new Function`, string timers or `javascript:` URLs in the front end | [`web/.oxlintrc.json`](web/.oxlintrc.json) | `npm run lint:rules` proves each rule fires on [a fixture](web/lint-fixtures/banned-patterns.tsx) |
| No dependencies with known vulnerabilities | NuGet audit in [`Directory.Build.props`](Directory.Build.props) (moderate and above); `npm audit` (high and above) | Restore and audit steps in [CI](.github/workflows/ci.yml) |
| Packages come only from nuget.org; npm install scripts are disabled | [`nuget.config`](nuget.config), [`web/.npmrc`](web/.npmrc) | Restore and install in [CI](.github/workflows/ci.yml) |
| Reproducible builds | SDK, analyser rules and Node.js pinned; central package versions; committed lock files | Locked-mode restore in [CI](.github/workflows/ci.yml) |
| No secrets in the repository | `.gitignore`, `.env.example` | gitleaks over full history in [CI](.github/workflows/ci.yml), binary verified by a pinned hash |

## Decisions

Architecture decisions are recorded in [`docs/adr`](docs/adr).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md).
