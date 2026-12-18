# Dispute Portal

> **Demo environment - fictional data - not a Capitec product.**

A transactions dispute portal built for the Capitec Senior Full Stack Engineer III (Capitec Insurance) assessment,
brief 2: clients view their transactions, dispute the ones that are wrong, and keep a history of every dispute.

It is designed around what South African bank clients complain about most when they dispute a transaction: no
timeline, cases closed in silence, being passed between channels, and losing access to money
([the evidence](docs/customer-research.md)). Each of those is a rule the system enforces and a test proves.

Short on time? [Review it in 10 minutes](docs/reviewing-in-10-minutes.md): run it, try it, and the five things worth reading.

## Try it in one minute

There are three free ways, fastest first. All three start the same demo, with fictional data.

**1. Run the published image (no build, about 20 seconds).** You need Docker. This is the image the pipeline built,
scanned and signed from `main`:

```bash
docker run -p 127.0.0.1:8080:8080 ghcr.io/johnnybooks-star/dispute-portal-demo:latest
```

**2. Open a GitHub Codespace (nothing to install).** On the repository page choose Code, Codespaces, Create. It
starts the same image and opens the portal in your browser; the forwarded port is private to you. The free monthly
allowance of a personal GitHub account is plenty.

**3. Build it yourself.** You need Docker.

```bash
docker build -t dispute-portal .
docker run -p 127.0.0.1:8080:8080 dispute-portal
```

On Windows you can double-click [`scripts/run-demo.cmd`](scripts/run-demo.cmd) instead: it starts Docker Desktop if
needed, runs the same two commands, stops an earlier demo that holds the port, and opens the browser.

Open http://localhost:8080 once the log says `open http://localhost:8080` (a few seconds after it starts). You are
signed in as Thandiwe, a fictional client. Things to try:

1. **Transactions.** Each one says whether it can be disputed and until when, or why not: a pending purchase, money
   received, a debit order past the 60-day limit, a transaction already resolved.
2. **Dispute** the second *Mzansi Online Store* charge as "I was charged twice". Tick "I can't cover essentials" to
   see it marked urgent. You get a reference and the date it will be resolved by.
3. Dispute the **rent payment** to see the scam route ("I was tricked into paying someone") and what it tells you to
   do straight away.
4. **My disputes, History.** Open *Petrol Express*: a declined dispute, the appeal, the final decision with the reasons
   and what was considered, and the ombud's details. *City Parking* (active) shows a resolution date that moved, with
   the reason.
5. **Open the staff workbench** (the link under your name, or http://localhost:8080/#/staff) and pick a fictional
   person: Lerato or Sipho (consultants) or Johan (a supervisor). Take the next case, ask the client a question, answer
   it as Thandiwe, then uphold it. A dispute over R5,000 waits for Johan to approve it, and Lerato cannot approve her
   own. The rules are enforced by the API, not the screens.
6. **Add a document** to one of your open disputes: a PDF, JPEG or PNG. A file renamed to look like one is turned
   away, and staff see the document on the case. (The demo keeps documents in the container without a malware scan;
   the full stack scans each one with ClamAV.)

The container runs PostgreSQL, the API and the gateway together, each as its own user, for evaluation only. The data
lives in the container; stop it with Ctrl+C. The command publishes the port on your machine only: the demo has no
sign-in, so anyone who can reach it acts as the demo client or picks a staff persona.

| Transactions | A new dispute | A final decision |
|---|---|---|
| ![Transactions with what can be disputed](docs/images/transactions.png) | ![A lodged dispute with its committed date](docs/images/dispute-lodged.png) | ![The timeline of a final decision](docs/images/final-decision.png) |

| A supporting document | Staff work queue | A case being worked |
|---|---|---|
| ![A document added to a dispute, with how many more can be added](docs/images/documents.png) | ![The staff work queue](docs/images/staff-queue.png) | ![A case with the client's words, the history and the decision panel](docs/images/staff-case.png) |

## What is built, and what is not yet

Honest tiers: **built** means running code with tests; **configured** means set up in the delivery pipeline;
**designed** means decided and documented, not yet built.

| Area | What | Tier |
|---|---|---|
| Client flow | Transactions with eligibility, lodging a dispute, active and history views, timeline, withdraw, answer, appeal, hardship flag | Built |
| Before a consultant | A kind suggestion when the client's words fit another reason better (never a refusal); automatic checks of the client's own transactions at lodging, recorded on the timeline: the matching payment for a duplicate charge, earlier payments for a cancelled subscription ([ADR-0022](docs/adr/0022-helping-before-a-consultant.md)) | Built |
| Dispute rules | State machine with per-action guards, windows per channel (60 days for debit orders), four eyes above R5,000, one appeal then the ombud, committed dates, outcome messages, channels, hardship priority, scam route | Built |
| Data | PostgreSQL schema with constraints, monthly partitions, append-only timeline and audit trail, hash chain per dispute, least-privilege login, migrations as a one-off job | Built |
| Events | Every change queued as an event in the same transaction ([transactional outbox](docs/adr/0005-transactional-outbox-and-kafka.md)), with a versioned contract and [published example](docs/events/README.md) that carry no personal details; a worker publishes them to Kafka in order per dispute, one active instance with standbys | Built |
| Front end | React 19 and TypeScript, mobile first, design tokens, accessible forms, security and privacy lint rules, browser tests with an accessibility scan | Built |
| Gateway | YARP routing, security headers, trace boundary, the client's identity set by the gateway only, forwarding headers from callers removed, health on an unpublished management port | Built |
| Observability | OpenTelemetry traces, metrics and logs to Grafana in the compose stack | Built |
| Observability | Service level objectives for the client's requests, event freshness and messages ([docs/slo.md](docs/slo.md)), with a k6 load test of the client's journey that fails when the latency or error objectives are missed (`make load`, in CI) | Built |
| Observability | Multi-window burn-rate alerts on every objective and alerts on the event pipeline, with unit tests that prove when each fires; a provisioned Grafana dashboard; one set of files for compose and the Helm chart ([docs/slo.md](docs/slo.md#alerts-and-the-dashboard)) | Built |
| Delivery | Production images per service (chiseled, non-root), compose stack, the one-command demo image, CI with tests, image scans and secret scanning, rerun weekly | Built and configured |
| Sign-in | OpenID Connect code flow with PKCE through the gateway as a backend for frontend: a `__Host-` session cookie and no token in the browser, identity from the ID token's claims, a CSRF header on every change, sign-out that ends the identity provider's session too; Keycloak with fictional people locally (`make up-signin`), required by the Helm chart outside demo mode ([ADR-0025](docs/adr/0025-sign-in-through-the-gateway.md)). The demo image keeps the demo identity | Built |
| Abuse controls | Rate limits per client on the gateway over a sliding minute: 10 lodgings, 30 other changes and 300 reads; a caller's own forwarding header is never believed, only a configured proxy's; an Idempotency-Key on lodging, so a retry after a lost response gets the same dispute ([ADR-0018](docs/adr/0018-idempotent-lodging.md)) | Built |
| Shared state | Valkey for what every instance must agree on: one rate-limit budget per client across gateways (falling back to each gateway's own count if Valkey is down, never to none), session keys every gateway can read, and a short cache of core banking reads shared by API instances; a Valkey user per service that reaches only its own keys and no dangerous commands ([ADR-0028](docs/adr/0028-valkey-for-shared-state.md)). The demo image keeps all three per instance | Built |
| Core banking | A versioned gRPC contract, and an adapter with a total and a per-attempt timeout, jittered retries for these read-only calls and a circuit breaker; an outage is a 503 with Retry-After on the transaction list while disputes keep working; the bank simulator serves it in the compose stack with switchable faults ([ADR-0027](docs/adr/0027-core-banking-over-grpc.md)). The demo image simulates it in-process | Built |
| Staff workbench | Work queue with "take the next case" (claimed with `SKIP LOCKED`, so two people never get the same case), the case with the client's words, their other payments to the merchant and the full history, ask the client, uphold, decline, move the date, record the money returned, supervisor approval with four eyes, and a sweep that declines unanswered questions and closes expired appeal windows; demo personas until sign-in ([ADR-0023](docs/adr/0023-staff-workbench.md)) | Built |
| Notifications | A separate service reads the events and records the client's SMS and push message for each change they should hear about, once and only while still true, from templates with the reference and a date only; nothing for hardship; unreadable events to a dead-letter topic ([ADR-0019](docs/adr/0019-notifications-service.md)) | Built |
| Notifications | Sending through the bank's messaging gateway from an outbox: leased with `SKIP LOCKED` so instances share the work, a timeout per call and a circuit breaker, retries kept in the database with capped back-off, the message's id as the idempotency key so a lost answer never sends twice, and nothing stale (a replaced message is superseded, a day-old one expires); the bank simulator serves the gateway with switchable faults ([ADR-0029](docs/adr/0029-sending-notifications-from-an-outbox.md)) | Built (gateway simulated) |
| Platform | Helm chart: the four services, migrations as hooks, a daily partition job, autoscaling, disruption budgets, default-deny network policies, non-root read-only pods; installed on a throwaway kind cluster in CI and proven end to end ([chart](deploy/helm/dispute-portal/README.md), [ADR-0020](docs/adr/0020-kubernetes-with-helm.md)) | Built |
| Platform | Terraform for AWS in Cape Town: VPC over three zones, EKS, RDS for PostgreSQL 18, MSK (Kafka 4.1, SCRAM over TLS), ECR, WAF, KMS and every credential written to Secrets Manager without entering state; outputs the chart's values; fmt, validate, tflint and Checkov in CI; the RDS bootstrap order proven against an empty PostgreSQL with no superuser ([infra/terraform](infra/terraform/README.md), [ADR-0021](docs/adr/0021-aws-with-terraform.md)) | Configured (validated in CI, not applied) |
| Supporting documents | Clients add up to five documents (PDF, JPEG, PNG, 5 MB) to an open dispute and download them; staff open them on the case. The type is read from the bytes, a PDF that can run code (including in its compressed parts) and a picture with a file appended are refused, ClamAV scans each one before it is kept, and it is stored write-once in S3 with Object Lock in compliance mode (SeaweedFS in compose and kind), served only if its SHA-256 still matches ([ADR-0030](docs/adr/0030-supporting-documents.md)) | Built |
| Releases | The gateway and the API released as Argo Rollouts canaries (25%, then 50%) that abort by themselves, leaving every pod on the old version, if new pods are not ready in time or the service's 5xx share passes 2%; the services' Secrets filled from AWS Secrets Manager by the External Secrets Operator; both run for real on kind in CI ([ADR-0031](docs/adr/0031-canaries-platform-secrets-and-signed-images.md)) | Built |
| Supply chain | CodeQL data-flow analysis of C#, TypeScript and the workflows on every change, failing on high findings; images from main scanned, pushed by digest, signed keyless with cosign, with a signed bill of materials and SLSA provenance, verified in the pipeline; a Kyverno policy that admits only those images | Built |
| Platform | ElastiCache for Valkey in Terraform | Designed |

**Stack in use:** C# and .NET 10, ASP.NET Core minimal APIs, EF Core 10 with Npgsql, PostgreSQL 18, React 19 with
TypeScript and Vite, YARP, Apache Kafka 4 (KRaft) with Confluent.Kafka, OpenTelemetry, Docker, Kubernetes with Helm,
GitHub Actions, Terraform for AWS, Valkey with StackExchange.Redis and HybridCache, gRPC with Polly, S3 with Object
Lock (SeaweedFS locally) and ClamAV, Argo Rollouts, the External Secrets Operator, CodeQL, and cosign with Kyverno.

## Run the full stack with Docker Compose

The production-like stack: the gateway, two API instances, a one-off migrate job, PostgreSQL, Valkey, the bank
simulator serving core banking over gRPC and the messaging gateway, SeaweedFS as the evidence store with Object Lock,
ClamAV, Kafka with two worker instances publishing dispute events, two notifications instances consuming them, and
Grafana. You need Docker with Compose v2 and about 6 GB of memory for Docker: ClamAV alone takes 1.5 GB, and on its
first start it downloads its signatures, which takes a minute or two.

```bash
cp .env.example .env          # then set the passwords and the audit key, or run `make up`, which generates them
docker compose up --build --wait
```

The `migrate` service applies the migrations as the schema owner and adds the demo client's history, then the API
starts with its own least-privilege login (`disputes_api`). That login is created when the database volume is first
created, so if you ran the stack before, run `make nuke` once to start from a fresh volume.

| What | Where |
|---|---|
| Web app | http://localhost:8080 |
| API, through the gateway | http://localhost:8080/api/v1/status |
| Grafana: traces, metrics, logs, the SLO dashboard and alerts | http://localhost:3000 |
| Dispute events | `docker compose exec kafka /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server localhost:9092 --topic disputes.dispute-events.v1 --from-beginning` |
| The client's messages | `docker compose exec postgres psql -U disputes -c "SELECT channel, body FROM notifications.notifications ORDER BY created_at DESC LIMIT 6"` |

**With real sign-in.** `make up-signin` adds Keycloak and restarts the gateway as a backend for frontend instead of
the demo identity. Sign in at http://localhost:8080 as `thandiwe` (a client), `lerato` or `sipho` (consultants) or
`johan` (a supervisor), all fictional, with the `DEMO_USER_PASSWORD` it writes to `.env`. `make sign-in-smoke` proves
it end to end.

To follow one request across services, open Grafana, go to **Explore**, choose the **Tempo** data source and search
for traces from the `gateway` service. Each trace shows the gateway span and the `disputes-api` span it called.

Stop with `docker compose down` (keeps the database) or `docker compose down --volumes` (deletes it).

## Deploy to Kubernetes

The Helm chart in [deploy/helm/dispute-portal](deploy/helm/dispute-portal/README.md) deploys the gateway, API, relay
and notifications, and runs the migrations before each release. To see it work end to end on your own machine, with
docker, kind, kubectl, helm, curl, jq, openssl and sha256sum installed:

```bash
make kind                     # or scripts/kind-smoke.sh --keep, to leave the cluster running and look around
```

It builds the images and creates a throwaway kind cluster with the same PostgreSQL, Kafka and SeaweedFS images as
compose, and with Argo Rollouts and the External Secrets Operator installed. Then it:

- installs the chart, with the services' Secret filled by the operator as it would be from AWS Secrets Manager;
- lodges a dispute through the gateway, waits for the client's SMS, and adds a document and downloads it unchanged;
- runs the partition job, and checks that the management port serves health only and that the network policies hold;
- upgrades the release, so the gateway and the API go out as canaries and the other services roll;
- releases an API version whose pods never become ready, and checks it is aborted by itself while the client keeps
  being served.

CI runs the same on every pull request. It refuses to touch a kind cluster it did not create. The chart's
README lists what a real environment must provide first (the Secrets, the logins, the topics and Kafka users), and
the chart is safe by default: demo mode is off, and it refuses to render an unsafe combination.

**On AWS**, [infra/terraform](infra/terraform/README.md) builds that environment in Cape Town and outputs the chart's
values for it. CI validates it, lints it and scans it with Checkov; it has not been applied. Its README gives the
one-off bootstrap in order, and `scripts/migrate-without-superuser.sh` proves the database part of it in CI, because
RDS, unlike compose and kind, has no superuser to run the migrations as.

## Test it

```bash
dotnet test --solution DisputePortal.slnx   # the database and API tests start PostgreSQL in Docker (Testcontainers)

npm --prefix web ci
npm --prefix web run lint                   # includes security and privacy rules
npm --prefix web run lint:rules             # proves each of those rules fires
npm --prefix web run verify:npm-settings    # proves .npmrc stops dependency install scripts
npm --prefix web run build                  # type check and build

python3 tests/BuildingBlocks.Tests/Auditing/verify-audit-vectors.py   # the audit format, checked outside .NET
```

`make test` runs all of these. `make e2e` builds the demo image, starts a fresh container and runs the browser tests
(Playwright, at phone size, with an axe accessibility scan of every screen against WCAG 2.2 A and AA). Without Docker,
the database tests can use an existing PostgreSQL: set `TEST_POSTGRES_CONNECTION` to an administrator connection string. Each run creates its own database and login, and
removes both afterwards.

`make load`, with the stack running (`make up`), drives it with a client's journey for a minute and fails if the
[service level objectives](docs/slo.md) are missed: reads under 300 ms and lodging under 500 ms at the 95th
percentile, no server errors, and every retried lodging answered with the original dispute. CI runs it on every
change.

| Tests | What they prove |
|---|---|
| `tests/Disputes.Domain.Tests` | Every rule, every action from every status, the calendar, and that the client terms match the rules |
| `tests/Disputes.Infrastructure.Tests` | Against real PostgreSQL: migrations, constraints, triggers, roles, partitions, the audit trail and the outbox. Also the core banking adapter's timeouts, retries and circuit breaker, the Valkey cache, ClamAV against a stand-in daemon, and the evidence store against SeaweedFS with Object Lock |
| `tests/Disputes.Api.Tests` | The client and staff flows over HTTP against PostgreSQL as the least-privilege login: identity, ownership, roles, four eyes, versions, documents, errors |
| `tests/Gateway.Tests` | Routing, security headers, the identity header, sign-in and sessions, forwarding headers, rate limits shared through Valkey, request size limits, trace boundary, caching, no cookies, and health on the management port only (on real ports) |
| `tests/BuildingBlocks.Tests` | The audit hash chain and its shared test vectors |
| `tests/Contracts.Tests` | Integration events on the wire match the published examples, and carry nothing personal |
| `tests/Notifications.Tests` | Against real PostgreSQL and real Kafka: message text, once per event, late events only while still true, untrustworthy values refused, two consumers racing, staying in the group through an outage, the dead-letter topic, committing only after handling, sending through the messaging gateway without ever sending twice, the service's database rights and start-up checks |
| `tests/Worker.Tests` | The outbox relay against real PostgreSQL and real Kafka: order per dispute, retries, setting aside, one active relay, failover, clean-up, trace context, and the whole path to the topic |
| `tests/Architecture.Tests` | Layer rules, banned packages, lock files, no writes around the audit trail, every image and CI action pinned by digest |
| `web/e2e` | The client flow in a real browser at phone size, keyboard access, and no WCAG 2.2 A or AA violations on any screen |

CI also builds the service images and scans them for vulnerabilities, starts the compose stack and the demo container,
runs the browser tests against the demo, and checks the client flow, the users each process runs as, and the
least-privilege login in each. It runs Semgrep and CodeQL, gitleaks over the whole history, the SLO rule tests,
Terraform's checks and the kind install. From main, the Images workflow publishes the four service images, signed
and verified. The demo image itself is not scanned: it is for local evaluation, not deployment.

## Develop locally

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (version pinned in `global.json`) and
Node.js 22 (CI uses the exact version in `.nvmrc`; 22.12 or later works locally).

Start the database with `docker compose up postgres --wait`, set `PGPASSWORD` to `POSTGRES_PASSWORD` from `.env`, and
apply the migrations and demo data with `dotnet run --project src/Disputes/Disputes.Api -- --migrate --seed-demo`.
Then run `dotnet run --project src/Disputes/Disputes.Api` (port 5101), `dotnet run --project src/Gateway` (port 8080)
and `npm --prefix web run dev` (port 5173, which sends `/api` calls to the gateway). For convenience the API then
connects as the database owner; the compose stack, the demo image and CI use the least-privilege login.

To run the outbox relay too, start Kafka with `docker compose up kafka kafka-topics --wait` and run
`dotnet run --project src/Worker` with `ConnectionStrings__Outbox` (a login in `disputes_relay`) and
`Kafka__BootstrapServers=localhost:9092`; publish port 9092 from the kafka service first if you run it outside compose.
After pulling a change to the database set-up, such as a new login, run `make nuke` once to start from a fresh volume.

## Architecture

```mermaid
flowchart LR
  browser([Browser]) -- HTTP :8080 --> gateway[Gateway<br/>routing, security headers,<br/>sets the client's identity,<br/>hosts the web app]
  gateway -- /api + X-Customer-Id --> api[Disputes API<br/>x2 instances]
  api -- gRPC --> core[Core banking<br/>bank simulator locally]
  api --> postgres[(PostgreSQL)]
  api -- documents, write-once --> s3[(S3 with Object Lock<br/>SeaweedFS locally)]
  api -- scan before keeping --> clamav[ClamAV]
  gateway -- rate limits, session keys --> valkey[(Valkey)]
  api -- core banking cache --> valkey
  migrate[Migrate job<br/>runs once per release] -- schema owner --> postgres
  worker[Worker x2<br/>outbox relay,<br/>one active] -- reads the outbox --> postgres
  worker -- dispute events, in order --> kafka[(Kafka)]
  kafka -- consumer group --> notifications[Notifications x2<br/>SMS and push<br/>from an outbox]
  notifications -- HTTP --> messaging[Messaging gateway<br/>bank simulator locally]
  notifications -- own schema --> postgres
  gateway -. traces, metrics, logs .-> lgtm[(Grafana LGTM)]
  api -. traces, metrics, logs .-> lgtm
  worker -. traces, metrics, logs .-> lgtm
  notifications -. traces, metrics, logs .-> lgtm
```

Only the gateway is exposed. Inside the API, the layers point inwards: the domain holds the rules and depends on
nothing; the application layer holds the use cases and the interfaces it needs (`ICoreBanking`, `IDisputeStore`);
infrastructure implements them. Service boundaries are explained in [ADR-0003](docs/adr/0003-service-boundaries.md).

### API

All under `/api/v1`, for the signed-in client only. Errors are RFC 9457 problem details.

| Method and path | What it does |
|---|---|
| `GET /me` | The client's first name |
| `GET /transactions` | Transactions, each with whether it can be disputed, until when, the reasons that apply, or what blocks it |
| `POST /disputes/reason-check` | Before lodging: whether the description fits the chosen reason, with a better-fitting reason to suggest or null. Stores nothing |
| `POST /disputes` | Lodge a dispute: 201 with the dispute and its ETag; 422 with every broken rule; 409 with the open dispute's reference. An optional `Idempotency-Key` (a UUID works) makes a retry return the same dispute with `Idempotent-Replayed: true`; the same key with a different request is 422 |
| `GET /disputes?view=active\|history` | The client's disputes still open, or ended |
| `GET /disputes/{id}` | One dispute with its timeline and the actions available now; 404 if it is not the client's |
| `POST /disputes/{id}/withdraw`, `/answer`, `/appeal`; `PUT /disputes/{id}/hardship` | Act on a dispute; need `If-Match` with the ETag: 428 without it, 412 if the dispute has changed |
| `POST /disputes/{id}/evidence` | Add a supporting document (multipart, one `file`; PDF, JPEG or PNG up to 5 MB, five per dispute); needs `If-Match`. 415 or 422 for a file that is refused, 503 if it cannot be scanned or kept right now |
| `GET /disputes/{id}/evidence/{evidenceId}` | Download one of the client's documents, as an attachment, only if it still matches its SHA-256 |

Staff routes are under `/api/v1/staff`, for staff signed in through the gateway only: `GET /work` and
`POST /work/claim-next` for the queue; `GET /disputes/{id}` and the document download for a case; and `POST
/disputes/{id}/` `claim`, `request-info`, `uphold`, `decline`, `resolution-date`, `complete`, `approve` and `reject`,
each with `If-Match`. Which roles may do what is in [ADR-0023](docs/adr/0023-staff-workbench.md).

## Controls

Each control links to where it is implemented and how it is proven.

| Control | Implementation | Proof |
|---|---|---|
| Browser security headers (CSP without inline scripts, HSTS, nosniff, no framing, no referrer) on every response the gateway produces; proxied responses cannot weaken them, and server software headers are removed | [`SecurityHeadersMiddleware`](src/Gateway/SecurityHeadersMiddleware.cs) | [`SecurityHeadersTests`](tests/Gateway.Tests/SecurityHeadersTests.cs) |
| API responses are never stored by browsers or shared caches; a service behind the gateway cannot override that | [`SecurityHeadersMiddleware`](src/Gateway/SecurityHeadersMiddleware.cs) | [`SecurityHeadersTests`](tests/Gateway.Tests/SecurityHeadersTests.cs) |
| Requests for unknown host names are rejected with an empty 400 that still carries the security headers | `AllowedHosts` in [gateway settings](src/Gateway/appsettings.json), [`SecurityHeadersMiddleware`](src/Gateway/SecurityHeadersMiddleware.cs) | [`SecurityHeadersTests`](tests/Gateway.Tests/SecurityHeadersTests.cs) |
| Trace context and baggage sent by callers are never forwarded; every request starts a new trace at the gateway | [`TraceContextBoundary`](src/Gateway/TraceContextBoundary.cs) | [`RoutingTests`](tests/Gateway.Tests/RoutingTests.cs) |
| Headers only a trusted proxy may write (the caller's address, host or scheme, or a method or path override) are removed; the standard forwarding headers are overwritten | [`UntrustedRequestHeaders`](src/Gateway/UntrustedRequestHeaders.cs) | [`ForwardedHeaderTests`](tests/Gateway.Tests/ForwardedHeaderTests.cs) |
| One trace follows a request from the gateway into the API | [`Telemetry`](src/BuildingBlocks/Hosting/Telemetry.cs) | [`RoutingTests`](tests/Gateway.Tests/RoutingTests.cs) compares the exported gateway span with the trace the API received |
| Errors are problem details with a trace id; exception messages and stack traces never reach the caller; upstream failures return 502 without internal details | [`ServiceDefaults`](src/BuildingBlocks/Hosting/ServiceDefaults.cs) | [`ErrorHandlingTests`](tests/Disputes.Api.Tests/ErrorHandlingTests.cs), [`StatusEndpointTests`](tests/Disputes.Api.Tests/StatusEndpointTests.cs), [`RoutingTests`](tests/Gateway.Tests/RoutingTests.cs) |
| Liveness never depends on other systems; readiness fails only when PostgreSQL is down | [`ServiceDefaults`](src/BuildingBlocks/Hosting/ServiceDefaults.cs), [ADR-0016](docs/adr/0016-health-probes.md) | [`HealthEndpointTests`](tests/Disputes.Api.Tests/HealthEndpointTests.cs) |
| The gateway's health endpoints answer only on management port 8081, which is never published, and that port serves nothing else | `Management:Port` in [`ServiceDefaults`](src/BuildingBlocks/Hosting/ServiceDefaults.cs), [`Dockerfile`](Dockerfile) | [`ManagementPortTests`](tests/Gateway.Tests/ManagementPortTests.cs) on real ports; the demo job in [CI](.github/workflows/ci.yml) checks 404 on the published port |
| Hashed assets cached for a year; `index.html` revalidated on every load | [`WebAppHosting`](src/Gateway/WebAppHosting.cs) | [`WebAppHostingTests`](tests/Gateway.Tests/WebAppHostingTests.cs) |
| Runtime images have no shell and no setuid or setgid files, and run as a non-root user; containers run with a read-only file system and no Linux capabilities | [`Dockerfile`](Dockerfile), [`docker-compose.yml`](docker-compose.yml) | Container stack job in [CI](.github/workflows/ci.yml) checks the user, the read-only file system, the dropped capabilities, that the shell is missing rather than failing for another reason, and every file in the images for setuid and setgid bits |
| Each dispute action is possible only from the statuses where it makes sense; the transition table is checked on every change | [`Dispute`](src/Disputes/Disputes.Domain/Dispute.cs), [`DisputeTransitions`](src/Disputes/Disputes.Domain/DisputeStatus.cs) | [`DisputeActionGuardTests`](tests/Disputes.Domain.Tests/DisputeActionGuardTests.cs) tries every action from every status; [`DisputeTransitionsTests`](tests/Disputes.Domain.Tests/DisputeTransitionsTests.cs) |
| Four eyes: a credit above the threshold is approved by someone other than the agent who asked for it, in the domain and in the database | [`Dispute`](src/Disputes/Disputes.Domain/Dispute.cs), [`DisputeConfiguration`](src/Disputes/Disputes.Infrastructure/Persistence/Configurations/DisputeConfiguration.cs) | [`DisputeTests`](tests/Disputes.Domain.Tests/DisputeTests.cs), [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs) |
| A wrong reason is caught before lodging without ever refusing the client: their words are checked against the reason, and a better fit is suggested only when it is clear and applies to the transaction | [`ReasonCheck`](src/Disputes/Disputes.Domain/ReasonCheck.cs), [`DisputeFormPage`](web/src/pages/DisputeFormPage.tsx) | [`ReasonCheckTests`](tests/Disputes.Domain.Tests/ReasonCheckTests.cs), [`CustomerFlowTests`](tests/Disputes.Api.Tests/CustomerFlowTests.cs), a [browser test](web/e2e/client-flow.spec.ts) |
| Evidence is gathered before a consultant looks: the client's own transactions are checked at lodging and the findings recorded on the timeline, never worded as an accusation | [`AutomaticChecks`](src/Disputes/Disputes.Domain/AutomaticChecks.cs), [`ClientDisputes`](src/Disputes/Disputes.Application/ClientDisputes.cs) | [`AutomaticChecksTests`](tests/Disputes.Domain.Tests/AutomaticChecksTests.cs), [`CustomerFlowTests`](tests/Disputes.Api.Tests/CustomerFlowTests.cs), a [browser test](web/e2e/client-flow.spec.ts) |
| Dispute windows follow the payment rules per channel, including 60 days for debit orders, in South African dates | [`DisputePolicy`](src/Disputes/Disputes.Domain/DisputePolicy.cs) | [`DisputePolicyTests`](tests/Disputes.Domain.Tests/DisputePolicyTests.cs) |
| Nothing closes in silence: every decline gives the reasons and what was considered, and every decline, withdrawal and closure tells the client what happens next, with the ombud's details on a final decision. The words are kind: bad news opens with an apology and ends with the client's options, and no text message says "declined" | [`Dispute`](src/Disputes/Disputes.Domain/Dispute.cs), [`ClientWording`](src/Disputes/Disputes.Domain/ClientWording.cs) | [`ClientCommitmentTests`](tests/Disputes.Domain.Tests/ClientCommitmentTests.cs) walks every way a dispute can end and checks the apology; [`DisputeTermsTests`](tests/Disputes.Domain.Tests/DisputeTermsTests.cs) checks the ombud's details; [`NotificationTemplateTests`](tests/Notifications.Tests/NotificationTemplateTests.cs) checks the text messages |
| A resolution date moves only with a reason the client sees, only into the future, and at most 30 days past the date first promised | [`Dispute.ChangeResolutionDate`](src/Disputes/Disputes.Domain/Dispute.cs) | [`ClientCommitmentTests`](tests/Disputes.Domain.Tests/ClientCommitmentTests.cs) |
| Every promised date comes with its reason: how long this kind of dispute takes and why, whether an appeal or a consultant set it again, and that an urgent case is dealt with first; the days come from the same policy as the date, so they cannot disagree | [`ClientWording.WhyThisDate`](src/Disputes/Disputes.Domain/ClientWording.cs), [`DisputePage`](web/src/pages/DisputePage.tsx) | [`WhyThisDateTests`](tests/Disputes.Domain.Tests/WhyThisDateTests.cs), [`CustomerFlowTests`](tests/Disputes.Api.Tests/CustomerFlowTests.cs), a [browser test](web/e2e/client-flow.spec.ts) |
| One client cannot flood the API: lodgings, other changes and reads have separate per-client budgets over a sliding minute, refused with 429 and Retry-After; a made-up X-Forwarded-For cannot buy a new budget; the web app's own files are not limited | [`RateLimits`](src/Gateway/RateLimits.cs) | [`RateLimitTests`](tests/Gateway.Tests/RateLimitTests.cs) |
| Only the gateway decides who the client is: an `X-Customer-Id` sent by the browser is removed on every route | [`DemoIdentity`](src/Gateway/DemoIdentity.cs) | [`IdentityTests`](tests/Gateway.Tests/IdentityTests.cs) |
| Sign-in keeps every token out of the browser: the gateway holds the session in a `__Host-`, `HttpOnly`, `SameSite=Lax` cookie that ends after 15 idle minutes; changes need the app's own header (CSRF); sign-out needs the session's own id and ends the identity provider's session; a deployment cannot be both signed in and in demo mode | [`SignIn`](src/Gateway/SignIn.cs), [`validate.yaml`](deploy/helm/dispute-portal/templates/validate.yaml) | [`SignInTests`](tests/Gateway.Tests/SignInTests.cs), [`sign-in-smoke.sh`](scripts/sign-in-smoke.sh) against Keycloak in [CI](.github/workflows/ci.yml) |
| Nothing but the gateway can act as anyone: it signs the identity it sends with a key shared with the API only, bound to the request and the minute; the API refuses unsigned or wrongly signed identities, and both refuse to start without the key outside development | [`IdentitySignature`](src/BuildingBlocks/Hosting/IdentitySignature.cs), [`IdentitySigningKey`](src/Disputes/Disputes.Api/IdentitySigningKey.cs) | [`IdentitySignatureTests`](tests/BuildingBlocks.Tests/Hosting/IdentitySignatureTests.cs), [`SignedIdentityTests`](tests/Disputes.Api.Tests/SignedIdentityTests.cs) |
| A slow or failing core banking system costs a client at most three seconds and a clear "try again in a minute"; their disputes keep working; a circuit breaker stops the portal adding load while core banking recovers | [`CoreBankingResilience`](src/Disputes/Disputes.Infrastructure/CoreBanking/CoreBankingResilience.cs), [`GrpcCoreBanking`](src/Disputes/Disputes.Infrastructure/CoreBanking/GrpcCoreBanking.cs) | [`GrpcCoreBankingTests`](tests/Disputes.Infrastructure.Tests/CoreBanking/GrpcCoreBankingTests.cs), [`CoreBankingOutageTests`](tests/Disputes.Api.Tests/CoreBankingOutageTests.cs), and an outage on the real stack in [CI](.github/workflows/ci.yml) |
| Only the gateway decides who the member of staff is and their role: `X-Staff-*` headers from the browser are removed on every route, staff are signed in on the staff area only and never with a client identity, and the API refuses the staff area to anyone else | [`DemoIdentity`](src/Gateway/DemoIdentity.cs), [`StaffIdentity`](src/Disputes/Disputes.Api/StaffIdentity.cs) | [`StaffIdentityTests`](tests/Gateway.Tests/StaffIdentityTests.cs), [`StaffFlowTests`](tests/Disputes.Api.Tests/StaffFlowTests.cs) |
| Only a supervisor approves a large credit, and never their own; an appeal never goes back to the person who decided it | [`StaffDisputes`](src/Disputes/Disputes.Application/StaffDisputes.cs), [`Dispute`](src/Disputes/Disputes.Domain/Dispute.cs), [`DisputeQueue`](src/Disputes/Disputes.Infrastructure/Persistence/DisputeQueue.cs) | [`StaffFlowTests`](tests/Disputes.Api.Tests/StaffFlowTests.cs), [`StaffWorkTests`](tests/Disputes.Infrastructure.Tests/StaffWorkTests.cs) |
| Consultants pressing "take the next case" at the same moment each get a different case | [`DisputeQueue`](src/Disputes/Disputes.Infrastructure/Persistence/DisputeQueue.cs) | [`StaffWorkTests`](tests/Disputes.Infrastructure.Tests/StaffWorkTests.cs) claims with six agents at once |
| Time limits nobody acts on are kept: an unanswered question ends in a decline with the appeal route, and a decline closes when its appeal window has passed, on one instance at a time | [`SlaSweep`](src/Disputes/Disputes.Application/SlaSweep.cs), [`SlaSweeper`](src/Disputes/Disputes.Infrastructure/Persistence/SlaSweeper.cs) | [`StaffWorkTests`](tests/Disputes.Infrastructure.Tests/StaffWorkTests.cs) |
| A client can only read or change their own disputes; anyone else's is a 404, never a 403 that confirms it exists | [`DisputeStore`](src/Disputes/Disputes.Infrastructure/Persistence/DisputeStore.cs), [`CustomerIdentity`](src/Disputes/Disputes.Api/CustomerEndpoints.cs) | [`CustomerFlowTests`](tests/Disputes.Api.Tests/CustomerFlowTests.cs) |
| A change is never made to a version the client has not seen: If-Match is required (428) and checked (412), backed by the database version check | [`CustomerEndpoints`](src/Disputes/Disputes.Api/CustomerEndpoints.cs), [`ClientDisputes`](src/Disputes/Disputes.Application/ClientDisputes.cs) | [`CustomerFlowTests`](tests/Disputes.Api.Tests/CustomerFlowTests.cs) |
| A refunded or finally declined transaction cannot be disputed again; the client is pointed to the ombud instead | [`ClientDisputes`](src/Disputes/Disputes.Application/ClientDisputes.cs) | [`CustomerFlowTests`](tests/Disputes.Api.Tests/CustomerFlowTests.cs) |
| Every screen passes an automated WCAG 2.2 A and AA scan; keyboard users can skip to the content without leaving the screen | [`AppShell`](web/src/components/AppShell.tsx), the screens in [`web/src/pages`](web/src/pages) and [`web/src/staff`](web/src/staff) | [`client-flow.spec.ts`](web/e2e/client-flow.spec.ts) and [`staff-flow.spec.ts`](web/e2e/staff-flow.spec.ts) with axe, in the demo job in [CI](.github/workflows/ci.yml) |
| Staff identities never reach the client; the timeline says "Our team" | [`CustomerContracts`](src/Disputes/Disputes.Api/CustomerContracts.cs) | [`CustomerFlowTests`](tests/Disputes.Api.Tests/CustomerFlowTests.cs) |
| In the demo container each process runs as its own user, PostgreSQL listens on loopback only, and the API's user cannot read the owner password or the database files, so its least-privilege login is all a bug in it can reach | [`start.sh`](deploy/demo/start.sh), [`Dockerfile`](Dockerfile) | Single-container demo job in [CI](.github/workflows/ci.yml) |
| Every timeline event records its channel, in the domain, the database and the audit trail; consultants can act for a client on the same case | [`ContactChannel`](src/Disputes/Disputes.Domain/ContactChannel.cs), channel check in [`InitialSchemaSql`](src/Disputes/Disputes.Infrastructure/Persistence/Sql/InitialSchemaSql.cs) | [`ClientCommitmentTests`](tests/Disputes.Domain.Tests/ClientCommitmentTests.cs), [`DisputeStorageTests`](tests/Disputes.Infrastructure.Tests/DisputeStorageTests.cs) stores every channel, [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs) |
| A client in hardship is worked first; only a flag and a time are stored, and consent can be withdrawn | [`Dispute.DeclareHardship`](src/Disputes/Disputes.Domain/Dispute.cs), queue index and checks in [`DisputeConfiguration`](src/Disputes/Disputes.Infrastructure/Persistence/Configurations/DisputeConfiguration.cs) | [`ClientCommitmentTests`](tests/Disputes.Domain.Tests/ClientCommitmentTests.cs), [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs) |
| One open dispute per transaction, even when two submissions arrive at once | Partial unique index in [`DisputeConfiguration`](src/Disputes/Disputes.Infrastructure/Persistence/Configurations/DisputeConfiguration.cs) | [`DisputeStorageTests`](tests/Disputes.Infrastructure.Tests/DisputeStorageTests.cs) |
| A change and the event that announces it are saved in one transaction, so neither exists without the other; events carry no amounts, merchants, card digits or free text; the API can queue an event but cannot read, mark or delete one | [`DisputesDbContext`](src/Disputes/Disputes.Infrastructure/Persistence/DisputesDbContext.cs), [`OutboxMessage`](src/Disputes/Disputes.Infrastructure/Persistence/Outbox/OutboxMessage.cs), [`OutboxSql`](src/Disputes/Disputes.Infrastructure/Persistence/Sql/OutboxSql.cs), [`DisputeEventV1`](src/Contracts/Disputes/DisputeEventV1.cs) | [`OutboxTests`](tests/Disputes.Infrastructure.Tests/OutboxTests.cs), [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs), [`DisputeEventV1Tests`](tests/Contracts.Tests/DisputeEventV1Tests.cs) against the [published example](docs/events/dispute-event-v1.json) |
| Events reach Kafka at least once and in each dispute's order: a Kafka outage of any length pauses the relay and changes nothing; a message Kafka refuses holds back only its own dispute and is set aside after its last attempt; one relay works at a time; configuration can add security settings only; consumers apply state by `sequence` for the rare late arrival |  [`OutboxRelay`](src/Worker/Outbox/OutboxRelay.cs), [`OutboxStore`](src/Worker/Outbox/OutboxStore.cs), [`KafkaPublisher`](src/Worker/Kafka/KafkaPublisher.cs) | [`OutboxRelayTests`](tests/Worker.Tests/OutboxRelayTests.cs), [`KafkaPublisherTests`](tests/Worker.Tests/KafkaPublisherTests.cs), [`RelayToKafkaTests`](tests/Worker.Tests/RelayToKafkaTests.cs); the container stack job in [CI](.github/workflows/ci.yml) lodges a dispute and reads it from the topic |
| The client hears about each change once and is never told something no longer true: an event is committed only after it is handled, a repeat or a race is recorded once, and a late event is sent only while the dispute is still where it describes; a database outage pauses the partition without skipping or leaving the consumer group, and an unreadable or untrustworthy event goes to a dead-letter topic while the rest carry on | [`DisputeEventConsumer`](src/Notifications/Kafka/DisputeEventConsumer.cs), [`DisputeEventHandler`](src/Notifications/Messages/DisputeEventHandler.cs), [`DisputeEventRules`](src/Notifications/Messages/DisputeEventRules.cs), [ADR-0019](docs/adr/0019-notifications-service.md) | [`DisputeEventConsumerTests`](tests/Notifications.Tests/DisputeEventConsumerTests.cs) against real Kafka, [`DisputeEventHandlerTests`](tests/Notifications.Tests/DisputeEventHandlerTests.cs) |
| Messages to the client carry the reference and a date only, fit one SMS, and say nothing about hardship; the notifications login can write only to its own schema and cannot read disputes; Kafka settings from configuration cannot change delivery, load code or skip certificate checks | [`NotificationTemplates`](src/Notifications/Messages/NotificationTemplates.cs), [`NotificationsSql`](src/Notifications/Persistence/NotificationsSql.cs) | [`NotificationTemplateTests`](tests/Notifications.Tests/NotificationTemplateTests.cs), [`NotificationsPermissionTests`](tests/Notifications.Tests/NotificationsPermissionTests.cs), [`KafkaConnectionSettingsTests`](tests/BuildingBlocks.Tests/Messaging/KafkaConnectionSettingsTests.cs), and the CI stack check of the running login |
| A lodging retried after a lost response, even at the same moment as the original, returns the dispute it created and never lodges twice; a key reused for a different request is refused; a key can never move to another dispute | [`ClientDisputes`](src/Disputes/Disputes.Application/ClientDisputes.cs), [`SubmissionKey`](src/Disputes/Disputes.Domain/SubmissionKey.cs), unique index per client in [`DisputeConfiguration`](src/Disputes/Disputes.Infrastructure/Persistence/Configurations/DisputeConfiguration.cs) | [`IdempotencyTests`](tests/Disputes.Api.Tests/IdempotencyTests.cs) (with requests held so they really race), [`DisputeStorageTests`](tests/Disputes.Infrastructure.Tests/DisputeStorageTests.cs), [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs); a [browser test](web/e2e/client-flow.spec.ts) drops the first response and presses again |
| A stale update fails instead of overwriting someone else's change | `version` concurrency token in [`DisputeConfiguration`](src/Disputes/Disputes.Infrastructure/Persistence/Configurations/DisputeConfiguration.cs) | [`DisputeStorageTests`](tests/Disputes.Infrastructure.Tests/DisputeStorageTests.cs), [`AuditTrailTests`](tests/Disputes.Infrastructure.Tests/AuditTrailTests.cs) |
| The timeline and audit trail refuse updates, deletes and truncation from every role, including the schema owner, on every partition (an owner can still detach or disable; see ADR-0004) | Triggers in [`InitialSchemaSql`](src/Disputes/Disputes.Infrastructure/Persistence/Sql/InitialSchemaSql.cs) | [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs) |
| The API connects with a least-privilege login: it cannot delete disputes, change who a dispute belongs to or what was disputed, rewrite history, change the schema or run maintenance | Roles and grants in [`InitialSchemaSql`](src/Disputes/Disputes.Infrastructure/Persistence/Sql/InitialSchemaSql.cs), [login set-up](deploy/postgres/initdb/10-application-login.sh), [`docker-compose.yml`](docker-compose.yml) | [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs); the container stack job in [CI](.github/workflows/ci.yml) checks the running API's login |
| Every change to a dispute is audited in the same transaction, in a hash chain per dispute that pinpoints any record changed, inserted, deleted or reordered | [`DisputesDbContext`](src/Disputes/Disputes.Infrastructure/Persistence/DisputesDbContext.cs), [`AuditHash`](src/BuildingBlocks/Auditing/AuditHash.cs) | [`AuditTrailTests`](tests/Disputes.Infrastructure.Tests/AuditTrailTests.cs), [`AuditHashTests`](tests/BuildingBlocks.Tests/Auditing/AuditHashTests.cs). Limits are in [ADR-0004](docs/adr/0004-dispute-rules-and-persistence.md) |
| The audit format can be verified with standard tools, independently of .NET | [`AuditHash.CanonicalJson`](src/BuildingBlocks/Auditing/AuditHash.cs) | [`AuditHashVectorTests`](tests/BuildingBlocks.Tests/Auditing/AuditHashVectorTests.cs) and [`verify-audit-vectors.py`](tests/BuildingBlocks.Tests/Auditing/verify-audit-vectors.py) check the same vectors in CI |
| Free text a person wrote is kept out of the permanent audit trail; only a keyed fingerprint (HMAC-SHA256) is stored, which nobody without the key can test a guess against, and destroying the key unlinks it for good | [`AuditFingerprint`](src/Disputes/Disputes.Infrastructure/Persistence/AuditFingerprint.cs), [`DisputesDbContext`](src/Disputes/Disputes.Infrastructure/Persistence/DisputesDbContext.cs) | [`AuditFingerprintTests`](tests/Disputes.Infrastructure.Tests/AuditFingerprintTests.cs), [`AuditTrailTests`](tests/Disputes.Infrastructure.Tests/AuditTrailTests.cs), [`StartupTests`](tests/Disputes.Api.Tests/StartupTests.cs) |
| The application cannot backdate an audit record, rewrite history at the privilege level, or build on a pre-existing role that has more power than it should; partition maintenance runs as a dedicated owner with no login, never a superuser | Column grants and role checks in [`InitialSchemaSql`](src/Disputes/Disputes.Infrastructure/Persistence/Sql/InitialSchemaSql.cs) | [`DatabasePermissionTests`](tests/Disputes.Infrastructure.Tests/DatabasePermissionTests.cs) |
| A document's type comes from its own bytes; a renamed program, anything but PDF, JPEG or PNG, a PDF that can run code or carry other files (compressed parts opened and checked), and a picture with anything after it are turned away before anything is kept | [`EvidenceRules`](src/Disputes/Disputes.Domain/Evidence.cs), [`DisputeEvidence`](src/Disputes/Disputes.Application/DisputeEvidence.cs) | [`EvidenceInspectionTests`](tests/Disputes.Domain.Tests/EvidenceInspectionTests.cs), [`EvidenceApiTests`](tests/Disputes.Api.Tests/EvidenceApiTests.cs) |
| Every document is scanned for malware before it is kept, and nothing is kept if the scanner does not answer | [`ClamAvScanner`](src/Disputes/Disputes.Infrastructure/Evidence/ClamAvScanner.cs) | [`ClamAvScannerTests`](tests/Disputes.Infrastructure.Tests/Evidence/ClamAvScannerTests.cs); CI has the real ClamAV find EICAR and scan a client's document on the compose stack |
| Documents are kept write-once: S3 Object Lock in compliance mode, a role that cannot delete, an append-only record, and a document served only if its SHA-256 still matches; the API will not start against an unlocked bucket | [`S3EvidenceStore`](src/Disputes/Disputes.Infrastructure/Evidence/S3EvidenceStore.cs), [`EvidenceRegistration`](src/Disputes/Disputes.Infrastructure/Evidence/EvidenceRegistration.cs), [evidence module](infra/terraform/modules/evidence/main.tf) | [`S3EvidenceStoreTests`](tests/Disputes.Infrastructure.Tests/Evidence/S3EvidenceStoreTests.cs), [`EvidenceApiTests`](tests/Disputes.Api.Tests/EvidenceApiTests.cs) |
| Only the document upload route takes a large body (5 MB and the form); every other request keeps the 64 KiB limit | [`LargeRequestBody`](src/BuildingBlocks/Hosting/ServiceDefaults.cs), [`DocumentUploads`](src/Gateway/DocumentUploads.cs) | [`RequestLimitTests`](tests/Gateway.Tests/RequestLimitTests.cs) |
| Settings that would break a promise to clients (a missing reason, a zero-day window) stop the service starting; text with invisible or half characters is refused | [`DisputePolicy`](src/Disputes/Disputes.Domain/DisputePolicy.cs), [`Dispute`](src/Disputes/Disputes.Domain/Dispute.cs) | [`DisputePolicyTests`](tests/Disputes.Domain.Tests/DisputePolicyTests.cs), [`DisputeTests`](tests/Disputes.Domain.Tests/DisputeTests.cs) |
| No code can change data around the audit trail with set-based updates or raw SQL | [`DisputesDbContext`](src/Disputes/Disputes.Infrastructure/Persistence/DisputesDbContext.cs) | [`AuditBypassTests`](tests/Architecture.Tests/AuditBypassTests.cs) |
| Migrations run once per release as the owner, never at start-up, and are never rolled back | `--migrate` in [`Program`](src/Disputes/Disputes.Api/Program.cs), [ADR-0013](docs/adr/0013-migrations-as-a-one-off-job.md) | [`MigrationTests`](tests/Disputes.Infrastructure.Tests/MigrationTests.cs) |
| The client terms state exactly the time limits, resolution times, appeal window, approval threshold, date-move limit and ombud details the system applies | [Terms](docs/legal/terms-and-conditions.md), [`DisputePolicy`](src/Disputes/Disputes.Domain/DisputePolicy.cs) | [`DisputeTermsTests`](tests/Disputes.Domain.Tests/DisputeTermsTests.cs) fails the build if either changes without the other |
| No cookies and no browser storage, as the cookie policy promises | [Cookie policy](docs/legal/cookie-policy.md), [`.oxlintrc.json`](web/.oxlintrc.json) | Gateway [`CookieTests`](tests/Gateway.Tests/CookieTests.cs) and API [`CookieTests`](tests/Disputes.Api.Tests/CookieTests.cs) check every kind of response; `npm run lint:rules` proves the storage and `document.cookie` bans fire |
| Domain has no dependencies; Application depends only on Domain | [`src/Disputes`](src/Disputes) | [`DependencyRuleTests`](tests/Architecture.Tests/DependencyRuleTests.cs) checks lock files and compiled assemblies |
| Packages excluded by [ADR-0015](docs/adr/0015-licence-hygiene.md), and their extensions, never enter the .NET build, directly or transitively | [`Directory.Packages.props`](Directory.Packages.props), lock files | [`LicenceHygieneTests`](tests/Architecture.Tests/LicenceHygieneTests.cs) |
| No `dangerouslySetInnerHTML`, `eval`, `new Function`, string timers or `javascript:` URLs in the front end | [`web/.oxlintrc.json`](web/.oxlintrc.json) | `npm run lint:rules` proves each rule fires on [a fixture](web/lint-fixtures/banned-patterns.tsx) |
| No dependencies with known vulnerabilities, rechecked weekly even without a change | NuGet audit in [`Directory.Build.props`](Directory.Build.props) (moderate and above); `npm audit` (high and above); Trivy scan of the runtime images, including the .NET runtime and OS packages (high and above, where a fix exists); accepted risks expire, see [SECURITY.md](SECURITY.md#accepted-risks) | Restore, audit and image scan steps in [CI](.github/workflows/ci.yml) |
| What shipped is on record: a CycloneDX bill of materials for every image, kept with each build for 90 days, so a vulnerability announced later can be checked without rebuilding | Trivy in the stack job of [CI](.github/workflows/ci.yml) | Each bill must list a package its service really uses (Npgsql, YARP, Confluent.Kafka), or the job fails; signing the images waits on a registry to push them to |
| Packages come only from nuget.org; npm install scripts are disabled | [`nuget.config`](nuget.config), [`web/.npmrc`](web/.npmrc) | Restore in [CI](.github/workflows/ci.yml); `npm run verify:npm-settings` installs [a package with an install script](web/npm-fixtures/runs-install-script/package.json) and fails if it runs, and checks it does run without `.npmrc` |
| Reproducible builds | SDK, analyser rules and Node.js pinned; CI's Python tools installed from hash-locked files ([`.github/requirements`](.github/requirements)) and Terraform checked against a hash pinned in the workflow; container images pinned by version and digest; central package versions; committed lock files | Locked-mode restore in [CI](.github/workflows/ci.yml); [`ImagePinTests`](tests/Architecture.Tests/ImagePinTests.cs) fails if an image or CI action loses its digest |
| A bad release stops by itself at a quarter of the pods, and the version already running keeps serving | [Rollouts in the chart](deploy/helm/dispute-portal/templates/_helpers.tpl), [`rollouts.yaml`](deploy/helm/dispute-portal/templates/rollouts.yaml), the recording rule in [`slo-rules.yaml`](deploy/helm/dispute-portal/files/slo-rules.yaml) | [`kind-smoke.sh`](scripts/kind-smoke.sh) aborts a release whose pods never become ready while the client is served; [`slo-rules.test.yaml`](ops/monitoring/slo-rules.test.yaml) |
| Credentials come from the platform's secret manager, never from a hand-made copy | [`external-secrets.yaml`](deploy/helm/dispute-portal/templates/external-secrets.yaml), Terraform's [`helm_values`](infra/terraform/modules/platform/outputs.tf) | [`kind-smoke.sh`](scripts/kind-smoke.sh) runs the External Secrets Operator; the Terraform test checks the wiring |
| Data-flow analysis on every change, failing on high or critical findings | [`codeql.yml`](.github/workflows/codeql.yml), [`high-severity.py`](.github/codeql/high-severity.py) | CodeQL in CI; the gate tested on clean, high, suppressed and pack-defined findings |
| Only images CI built and scanned can run: signed keyless by the release workflow, with a signed bill of materials and provenance | [`images.yml`](.github/workflows/images.yml), [`require-signed-images.yaml`](deploy/policies/require-signed-images.yaml) | The workflow verifies every signature and attestation it makes; the policy is checked against Kyverno's schema in CI |
| No secrets in the repository | `.gitignore`, `.env.example` | gitleaks over full history in [CI](.github/workflows/ci.yml), binary verified by a pinned hash |
| The project's standards hold in every change: time from `TimeProvider`, UUIDv7 IDs, money in whole cents, no SQL built from strings, no weak hashes or predictable randomness, no client text (descriptions, answers, merchants, amounts, card or contact details) in log templates; plus the public rule packs for C#, TypeScript, React, Dockerfiles, workflows, Kubernetes (the chart as rendered) and Terraform | [`.semgrep/dispute-portal.yaml`](.semgrep/dispute-portal.yaml) | Semgrep in [CI](.github/workflows/ci.yml), failing on any finding; each project rule has examples that must and must not match, tested first ([`.semgrep/dispute-portal.cs`](.semgrep/dispute-portal.cs)) |

## Privacy, terms and cookies

The client-facing [privacy notice](docs/legal/privacy-notice.md), [dispute terms and conditions](docs/legal/terms-and-conditions.md)
and [cookie policy](docs/legal/cookie-policy.md) are written for the product as a bank would launch it, under POPIA and
in plain language. They are part of the demonstration, not the documents of any real bank. Their promises are tested
like any other control: the terms are checked against the rules the system applies, and the "no cookies, no browser
storage" promise is checked on every kind of response and in the web app's code. See [docs/legal](docs/legal/README.md).

## Trade-offs and what I would do next

- **Sign-in.** Step-up authentication for approving large credits.
- **Valkey in AWS.** The chart takes Valkey's address and users already; next is the ElastiCache resource in
  Terraform, with a replica, so a failover does not sign everyone out.
- **Notifications.** A retention job for sent messages, and a delivery receipt from the gateway (delivered, not just
  accepted) shown to staff on the case.
- **Staff.** Roles from sign-in instead of the demo persona picker; team leader views of the queue by SLA; bulk
  reassignment when someone is away.
- **Platform.** The Helm chart is proven on kind, canaries and secrets from the platform included, and the Terraform
  for AWS is validated in CI. Next are a first apply in a sandbox account, canaries judged by their own error rate
  with a service mesh, and rotation functions for the credentials. Nothing is deployed to a cloud, deliberately: no
  cloud spend for an assessment.
- **Open review findings** are tracked, not hidden: the audit table still needs a retention path, which is in the
  [threat model](docs/threat-model.md)'s residual risks with what closes it. CI runs Semgrep, with the project's own
  rules, and CodeQL's data-flow analysis. There are no accepted image vulnerabilities; the last one was closed when a patched runtime image
  was published ([SECURITY.md](SECURITY.md#accepted-risks)).

## Decisions and further reading

- Architecture decisions: [`docs/adr`](docs/adr).
- What can go wrong, the control for each threat and the test that proves it: [threat model](docs/threat-model.md).
- Releasing, rolling back, backups and restores, the audit key and partition maintenance: [operations](docs/operations.md).
- What clients complain about, and how the design answers it: [customer research](docs/customer-research.md).
- The privacy notice, terms and cookie policy written for this product: [`docs/legal`](docs/legal).
- What changed in each release: [changelog](CHANGELOG.md).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md).
