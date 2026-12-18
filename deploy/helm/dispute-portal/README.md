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
   production the chart's ExternalSecrets fill it from AWS Secrets Manager (`externalSecrets`, below). Each password reaches its container as
   `PGPASSWORD` or a Kafka setting, never inside a connection string. Put the owner's password in a Secret of its own
   (`secrets.ownerSecret`), so only the migration jobs can read it.

   | Key | Used by |
   |---|---|
   | `owner-password` | The migration jobs only, as the schema owner (in `secrets.ownerSecret` when set) |
   | `api-password` | The API, as `disputes_api` |
   | `worker-password` | The outbox relay, as `disputes_worker` |
   | `notifications-password` | Notifications, as `notifications_service` |
   | `maintenance-password` | The partition job, as `disputes_maintainer` |
   | `audit-fingerprint-key` | The API, and the migration job in demo mode only (64 hex characters) |
   | `identity-signing-key` | The gateway and the API: the gateway signs the identity it sends, the API checks it (64 hex characters) |
   | `signin-client-secret` | The gateway, when `signIn.authority` is set: its client secret at the identity provider |
   | `valkey-gateway-password`, `valkey-api-password` | The gateway and the API, as Valkey's `gateway` and `api` users, when `valkey.address` is set |
   | `evidence-secret-key` | The API, at an S3-compatible evidence store, only when `evidence.serviceUrl` is set (never in AWS) |
   | `messaging-provider-key` | Notifications: its key at the bank's messaging gateway |
   | `kafka-worker-password` | The relay, as `kafka.sasl.users.worker`, when `kafka.sasl.enabled` |
   | `kafka-notifications-password` | Notifications and its KEDA scaler, as `kafka.sasl.users.notifications` |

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
   With SASL on, one user per service and ACLs to match: the relay may write the event topic (and use idempotent
   writes); notifications may read the event topic in group `notifications` and write its dead-letter topic. Neither
   can do the other's part, so a compromised consumer cannot publish a forged dispute event.

## Settings that matter

| Setting | Default | Notes |
|---|---|---|
| `database.host`, `kafka.bootstrapServers` | none | Required |
| `database.sslMode` | `VerifyFull` | With `database.caConfigMap` for the RDS CA bundle. `Disable` only on a test cluster |
| `<service>.image.digest` | empty | Required outside demo mode, so what runs is exactly what was scanned. Demo mode may use `image.tag` |
| `demo.enabled` | `false` | Every request is the fictional demo client and the migration seeds its history. For a throwaway cluster only |
| `gateway.allowedHosts` | `[]` | Public host names. `localhost` is always added for the probes |
| `networkPolicy.*Peers` | `[]` | Where the database, Kafka and the collector are. Empty allows any destination on their ports only |
| `networkPolicy.gatewayFrom` | `[]` | Who may reach the gateway. An AWS load balancer with IP targets connects from its subnets: use an `ipBlock` |
| `serviceAccount.annotations.<service>` | `{}` | Per service account, for example an IAM role for one service only |
| `evidence.bucket`, `evidence.clamAv` | none | The bucket with Object Lock for clients' documents, and the ClamAV daemon as host:port (ADR-0030). The bucket is required; the scanner is required outside demo mode. In AWS the API reaches the bucket through its Pod Identity role |
| `messaging.address` | none | The bank's messaging gateway, which sends the client's SMS and push messages (ADR-0029). Required; HTTPS outside demo mode |
| `valkey.address`, `valkey.tls` | empty, `true` | Valkey for shared rate limits, session keys and the core banking cache (ADR-0028). TLS is required outside demo mode. Without it, more than one gateway needs `signIn.dataProtection.existingClaim` |
| `notifications.keda.enabled` | `false` | Scale on consumer lag (needs KEDA) |
| `gateway.httpRoute.enabled` | `false` | Gateway API route (needs the CRDs and a Gateway) |

`ci/production-values.yaml` shows a production shape; CI renders it and checks every object against the Kubernetes
schemas.

**The chart refuses to render** an unsafe combination, and CI checks each refusal: demo mode with a public route; an
image without a digest outside demo mode; a database connection that does not verify the server outside demo mode; a
route without host names; a gateway Service other than ClusterIP (it would sit beside the route and the WAF); SASL
without a user per service; more than one gateway with neither Valkey nor a shared volume for session keys; Valkey
without TLS outside demo mode; no messaging gateway, or one without HTTPS outside demo mode; no evidence bucket, or no malware scanner or a plain
HTTP store outside demo mode; and no Secret.

Install or upgrade with a `--timeout` longer than `migrations.activeDeadlineSeconds` (five minutes), for example
`helm upgrade --install ... --wait --timeout 10m`, so Helm never gives up on a migration that is still running.

## How it behaves

- **Migrations.** Two Jobs run before every install and upgrade (Helm hooks), as the schema owner, and the release
  waits for them. A job is not retried: a migration that failed halfway needs a person, and its job is kept until the
  next attempt so its logs can be read. Two migration jobs at once are safe: each run holds a PostgreSQL advisory lock, so the second waits and then
  finds nothing to do (`MigrationTests` runs four at once; the provider's own lock on its history table was not
  enough, which CI caught). The services never hold
  the owner's password. Migrations are written so the previous release keeps working on the new schema, which is what
  makes `helm rollback` safe: it rolls the pods back, never the schema.
- **Probes.** All three on the management port (8081), which answers health and nothing else. Liveness never checks a
  dependency, so a database outage takes pods out of rotation without restarting them (ADR-0016).
- **Rollouts.** Rolling, with no pod down before its replacement is ready. The gateway and API wait five seconds
  before stopping, so they leave the Service's endpoints before refusing connections. With `rollouts.enabled`, the
  gateway and the API are Argo Rollouts canaries instead (below).
- **Scaling.** The gateway and API scale on CPU. The relay does not scale: one instance is active and the others stand
  by on a database lock. Notifications can scale on consumer lag, up to the number of partitions.
- **Disruption.** A drain takes at most one instance of a service at a time. Pods get 45 seconds to stop: the
  5-second drain plus .NET's 30-second shutdown, with room to spare.
- **Security.** Non-root, read-only root file system, no capabilities, the runtime's default seccomp profile, no
  service account token, one service account per service.
- **Network.** Default deny for every pod of the release. Allowed: the gateway's public port, gateway to API, the
  services to the database, the relay and notifications to Kafka, everything to DNS, and the management port from
  inside the cluster for probes. The management port answers health and nothing else; the API's routes there return
  404, which the kind test checks. The migration hooks run before the release's policies exist on a first install, so
  that one run has the namespace's default network access.
- **Partitions.** The job runs daily, although monthly would do: it skips partitions that exist, so a failed night is
  tried again the next one, and partitions are created a year ahead.

## Canary releases

With `rollouts.enabled` (Argo Rollouts installed), the gateway and the API become Rollouts with the same pods. Each
release runs on 25% of pods, then 50%, five minutes each (`rollouts.steps`), and Argo Rollouts aborts it by itself,
leaving every pod on the old version, if:

- the new pods are not ready within `rollouts.progressDeadlineSeconds`; or
- the service's share of 5xx answers passes `rollouts.analysis.maxErrorRatio` (2%) in two measurements. Prometheus at
  `rollouts.analysis.prometheusAddress` reads this from the recording rule `release:requests_failing:ratio_rate2m`,
  which the chart's PrometheusRule carries.

Outside demo mode the chart refuses a canary without analysis, without a Prometheus address or the rules, or over
plain HTTP. Helm 4's `--wait` cannot read a Rollout's status and times out on a healthy one: install without it (Helm
still waits for the migration hooks) and follow the release with `kubectl argo rollouts status`. Switching it on replaces each Deployment with a Rollout once (ADR-0031). `kubectl argo rollouts get
rollout dispute-portal-api --watch` shows a release; `promote`, `abort` and `retry` act on it.

## Secrets from AWS Secrets Manager

With `externalSecrets.enabled` (the External Secrets Operator installed), the chart makes a ClusterSecretStore, usable from
the release namespace only, and an ExternalSecret for `secrets.existingSecret` from `externalSecrets.applicationKey`, and for `secrets.ownerSecret` from
`externalSecrets.ownerKey`. Each AWS secret is a JSON map with the key names above, as Terraform writes it, and
Terraform's `helm_values` sets all of this. They run as hooks before the migrations. The Secrets outlive their
ExternalSecrets (creationPolicy Orphan), so an upgrade never removes them. kind runs the operator with its fake
provider standing in for Secrets Manager. The store is a cluster object, limited to the release namespace, because a
namespaced store with no sign-in of its own borrows the operator's AWS identity for whoever creates it;
`deploy/policies/no-borrowed-secret-identity.yaml` refuses such stores.

## Not in the chart

A ServiceMonitor, and the AWS resources themselves (Terraform). The cluster's image policy is
`deploy/policies/require-signed-images.yaml`, applied by the platform with Kyverno, with a second one that refuses a
SecretStore with no sign-in of its own.
