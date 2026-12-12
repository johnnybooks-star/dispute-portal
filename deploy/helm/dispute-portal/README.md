# Helm chart: dispute-portal

Deploys the gateway, the disputes API, the outbox relay (worker) and the notifications service to Kubernetes, runs the
database migrations before each release, and creates the timeline's monthly partitions on a schedule. Why it is built
this way is in [ADR-0020](../../../docs/adr/0020-kubernetes-with-helm.md).

CI installs it on a throwaway kind cluster on every pull request and proves it end to end. Run the same locally with
`make kind` (needs docker, kind, kubectl, helm, curl, jq and openssl).

## What the platform provides first

The chart deploys the application only. PostgreSQL and Kafka are managed services (RDS and MSK in the AWS design), and
nothing secret lives in the chart.

1. **A Secret** named by `secrets.existingSecret`, with these keys (names configurable under `secrets.keys`). In
   production an ExternalSecret fills it from AWS Secrets Manager. Passwords must not contain `;`.

   | Key | Used by |
   |---|---|
   | `owner-password` | The migration jobs only, as the schema owner |
   | `api-password` | The API, as `disputes_api` |
   | `worker-password` | The outbox relay, as `disputes_worker` |
   | `notifications-password` | Notifications, as `notifications_service` |
   | `maintenance-password` | The partition job, as `disputes_maintainer` |
   | `audit-fingerprint-key` | The API and the migration job (64 hex characters) |
   | `kafka-sasl-password` | The relay and notifications, when `kafka.sasl.enabled` |

2. **The logins**, each in the role the migrations grant rights to. The migrations create the roles (NOLOGIN) if they
   are missing and refuse to build on one that already holds more than they give it.

   ```sql
   CREATE ROLE disputes_api          LOGIN PASSWORD '...' IN ROLE disputes_app;
   CREATE ROLE disputes_worker       LOGIN PASSWORD '...' IN ROLE disputes_relay;
   CREATE ROLE notifications_service LOGIN PASSWORD '...' IN ROLE notifications_app;
   CREATE ROLE disputes_maintainer   LOGIN PASSWORD '...' IN ROLE disputes_maintenance;
   ```

   `deploy/postgres/initdb/10-application-login.sh` does the first three for docker compose, and
   `deploy/kind/20-maintenance-login.sh` the fourth for the test cluster.

3. **The Kafka topics** `disputes.dispute-events.v1` (keyed by dispute, three partitions) and
   `disputes.dispute-events.v1.notifications-dlq`, both kept seven days. The broker should not create topics on demand.

## Settings that matter

| Setting | Default | Notes |
|---|---|---|
| `database.host`, `kafka.bootstrapServers` | none | Required |
| `database.sslMode` | `VerifyFull` | With `database.caConfigMap` for the RDS CA bundle. `Disable` only on a test cluster |
| `<service>.image.digest` | empty | Set per environment, so what runs is exactly what was scanned. Empty uses `image.tag` |
| `demo.enabled` | `true` | Every request is the fictional demo client until sign-in exists; the migration seeds its history |
| `gateway.allowedHosts` | `[]` | Public host names. `localhost` is always added for the probes |
| `networkPolicy.*Peers` | `[]` | Where the database, Kafka and the collector are. Empty allows any destination on their ports only |
| `notifications.keda.enabled` | `false` | Scale on consumer lag (needs KEDA) |
| `gateway.httpRoute.enabled` | `false` | Gateway API route (needs the CRDs and a Gateway) |

`ci/production-values.yaml` shows a production shape; CI renders it and checks every object against the Kubernetes
schemas.

## How it behaves

- **Migrations.** Two Jobs run before every install and upgrade (Helm hooks), as the schema owner, and the release
  waits for them. A failed job stops the release and is kept until the next attempt, so its logs can be read. The
  services never hold the owner's password.
- **Probes.** All three on the management port (8081), which answers health and nothing else. Liveness never checks a
  dependency, so a database outage takes pods out of rotation without restarting them (ADR-0016).
- **Rollouts.** Rolling, with no pod down before its replacement is ready. The gateway and API wait five seconds
  before stopping, so they leave the Service's endpoints before refusing connections.
- **Scaling.** The gateway and API scale on CPU. The relay does not scale: one instance is active and the others stand
  by on a database lock. Notifications can scale on consumer lag, up to the number of partitions.
- **Disruption.** Each service with more than one replica keeps at least one through node drains.
- **Security.** Non-root, read-only root file system, no capabilities, the runtime's default seccomp profile, no
  service account token, one service account per service.
- **Network.** Default deny for every pod of the release. Allowed: the gateway's public port, gateway to API, the
  services to the database, the relay and notifications to Kafka, everything to DNS, and the management port from
  inside the cluster for probes and metrics.

## Not in the chart yet

Argo Rollouts canaries with automatic rollback, ExternalSecret objects, a ServiceMonitor, and the AWS resources
themselves (Terraform). ADR-0020 says why and what each would take.
