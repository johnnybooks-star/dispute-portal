# Operations

How to release, roll back, back up, restore and look after the Dispute Portal. Commands are for the Docker Compose
stack; the same steps apply to a managed PostgreSQL and a container platform. Nothing is deployed for the
assessment, so the production parts (scheduling, alerting, a secrets manager) are named, not configured.

The targets these runbooks protect, and how they are measured, are in [SLOs](slo.md).

## Releasing

1. CI builds and tests every pull request; `main` is released only when CI is green. The Images workflow then
   publishes each service's image, scanned and signed, and lists the digests for the chart.
2. The migrate job runs once per release, as the schema owner, before the new API starts
   ([ADR-0013](adr/0013-migrations-as-a-one-off-job.md)). In compose, the `migrate` service does this.
3. The API instances start with their least-privilege login and report ready only once PostgreSQL answers.
4. In Kubernetes with canaries on, the gateway and the API reach 25% of pods, then 50%, then all, about ten minutes
   in all. Watch it with `kubectl argo rollouts get rollout dispute-portal-api --watch`. Do not pass `--wait` to Helm 4
   with canaries on: it cannot read a Rollout's status and times out on a healthy release.

Every schema change after the first release is forward-only and must work with the previous API version as well as
the new one (add a column, deploy, then use it; never rename or drop in the same release). That is what makes a
rollback safe.

## Rolling back

With canaries on, a release whose pods do not become ready, or whose service fails more than 2% of requests, is
aborted by Argo Rollouts and every pod stays on the version that was running; nothing to do but fix and release
again. To stop a release by hand: `kubectl argo rollouts abort dispute-portal-api`. After an abort, the Rollout shows
Degraded until a new release, or until `helm rollback` puts the previous version back.

Otherwise, redeploy the previous images. Do not roll back the database: migrations have no `Down`, by design, because undoing
the first one would delete the audit trail. Because every change is backwards compatible, the previous API runs on
the newer schema. If a migration itself is wrong, fix it forward with a new migration.

## Backing up and restoring

Tested on 11 December 2026 against a demo database: the data, every partition and all 32 protective triggers came
back, and the restored audit trail still refused a DELETE.

```bash
# Roles are cluster-wide, so they are saved separately (without passwords).
docker compose exec -T postgres pg_dumpall --username disputes --roles-only --no-role-passwords > roles.sql
docker compose exec -T postgres pg_dump --username disputes --format=custom disputes > disputes.dump
```

To restore into a new database:

```bash
docker compose exec -T postgres psql --username disputes --dbname postgres < roles.sql   # existing roles report an error; that is fine
docker compose exec -T postgres createdb --username disputes disputes_restored
docker compose exec -T postgres pg_restore --username disputes --exit-on-error --dbname disputes_restored < disputes.dump
```

Then set the API login's password again (`ALTER ROLE disputes_api PASSWORD ...`, read from the secrets store), point
the API at the restored database and check the dispute, timeline and audit record counts against the source.
`pg_restore` loads the data before it creates the triggers, so append-only history restores without disabling
anything. In production, use the platform's point-in-time recovery as well, and test a restore every quarter.

## The audit fingerprint key

`Audit:FingerprintKey` (in compose, `AUDIT_FINGERPRINT_KEY` in `.env`) protects the free text in the audit trail
([ADR-0004](adr/0004-dispute-rules-and-persistence.md)).

- Keep it in a secrets manager, never in the repository or an image. The API will not start without it outside
  development.
- Do not change it on a live system: fingerprints made with the old key can only be checked with the old key.
  Rotation needs a key id stored with each fingerprint and the old keys kept for checking; that is designed, not
  built.
- At the end of the retention period, destroying the key makes every fingerprint made with it permanently
  unlinkable to any text. Record when and why it was destroyed.

## Partition maintenance

The timeline is partitioned by month. A scheduled job, connected with a login that is a member of
`disputes_maintenance`, should run monthly:

```sql
SELECT disputes.create_dispute_event_partitions(12);
```

It returns the number of months it could not create. Alert on anything other than 0. A month is skipped when events
for it already landed in the default partition (normally events dated far in the future). To fix it, a database
administrator detaches the default partition, creates the month's partition, moves those rows across and attaches the
default partition again, in one transaction, then runs the function again.

## The outbox relay

The worker publishes dispute events from the outbox to Kafka ([ADR-0005](adr/0005-transactional-outbox-and-kafka.md)).
Run two or more instances: one holds the leader lock and works, the others are standbys. When the active one stops,
a standby takes over within five seconds. When its host dies without closing the connection, the database first has
to notice, which takes about half a minute with TCP keepalives set (`tcp_keepalives_idle` 10, `interval` 5, `count` 3,
as in compose; set the same in the production parameter group, or it can take two hours). Each instance connects with
its own login in `disputes_relay`.

**Metrics to alert on** (meter `DisputePortal.Worker.Outbox`):

Every instance reports these, standbys included, and ages are measured on the database's clock:

| Metric | Alert when | Usually means |
|---|---|---|
| `outbox.lag` | Over 60 seconds for 5 minutes | Kafka is down, no relay is active, or a message is being refused |
| `outbox.active`, summed over instances | Not 1 for 2 minutes | No relay is active (or the metric is missing: no worker is running at all) |
| `outbox.failed` | Above 0 | A message was set aside after its last refusal and needs a decision |
| `outbox.rejected` | A steady rate | Kafka is refusing a message for a reason of its own; the relay's log says which and why |
| `outbox.kafka_unavailable` | A steady rate | Kafka cannot be reached or is misconfigured (for example, the topic is missing) |

**Kafka is down.** Nothing to do for the disputes themselves: changes keep being saved and their events wait in the
outbox. The relay pauses, waiting longer each round up to five minutes, and records nothing against the messages, so
an outage of any length sets nothing aside. When Kafka returns, the relay sends them in order. Watch `outbox.lag` come
back down. A topic that does not exist counts as Kafka being unavailable: create it and the relay carries on.

**A message was set aside.** Kafka refused it for a reason of its own, for example that it is larger than the topic
allows, on every attempt. The relay logs it at error level with its id, dispute and place in order. Everything after
it for the same dispute has carried on, so consumers see a gap in `sequence`. Find out why from `last_error`, fix the
cause, then send it again, as the schema owner:

```sql
SELECT id, message_key, key_sequence, attempts, last_error, failed_at
FROM disputes.outbox_messages WHERE failed_at IS NOT NULL;

UPDATE disputes.outbox_messages
SET failed_at = NULL, attempts = 0, next_attempt_at = NULL
WHERE id = '<id>';
```

It goes out with the status it had when it was queued, older than what consumers have since applied. Consumers apply
state by `sequence` ([docs/events](events/README.md)), so they record the event without going back in time.

**Clean-up.** Sent messages are removed after seven days (`Outbox:Retention`, at least one day). The relay cannot
delete rows itself: it calls `disputes.delete_sent_outbox_messages`, which removes only sent messages and refuses a
period under a day, so waiting and set-aside messages are never removed.

## Notifications

The notifications service reads dispute events, writes the client's SMS and push messages to its outbox, and sends
them through the bank's messaging gateway ([ADR-0019](adr/0019-notifications-service.md),
[ADR-0029](adr/0029-sending-notifications-from-an-outbox.md)). Run two or more instances in the consumer group `notifications`; they
share the topic's partitions. Each connects with its own login in `notifications_app`. Its migrations run as a one-off
job before a release (`--migrate`, as the schema owner).

**Metrics to alert on** (meter `DisputePortal.Notifications`), with the consumer group's lag from Kafka:

| Metric | Alert when | Usually means |
|---|---|---|
| Consumer lag of group `notifications` | Growing for 10 minutes | The database is unreachable, or no instance is running |
| `notifications.retries` | A steady rate | The same message keeps failing; the log says which offset and why. With the database up, it is a fault nobody foresaw: its partition waits until someone fixes the cause |
| `notifications.dead_lettered` | Above 0 | A message could not be read and was moved to the dead-letter topic |
| `notifications.handled`, by `outcome` | `Stale` or `Duplicate` rising sharply | Redelivery after a rebalance or a relay change (normal in small numbers) |
| `notifications.oldest_pending_age` | Over 5 minutes for 5 minutes (alert `NotificationsWaiting`) | The messaging gateway is down, slow or refusing our key |
| `notifications.delivered`, by `outcome` | `Failed` or `Expired` above 0 (alert `NotificationNotSent`) | A message the gateway refused as invalid, or one that waited a day; the log names the notification |

**Sending settings** (`Sending:*`): `ProviderAddress` and `ApiKey` are required; `AttemptTimeout` (5 s), the breaker
(`FailureRatio` 0.5, `MinimumThroughput` 10, `SamplingDuration` 30 s, `BreakDuration` 30 s), `RetryDelay` (30 s,
doubling to `MaxRetryDelay`, 30 minutes), `GiveUpAfter` (24 hours), `BatchSize` (50) and `PollInterval` (2 s).

**The messaging gateway is down.** Messages wait in the outbox with `last_error` set and are sent when it returns:
nothing to do but watch `notifications.oldest_pending_age` fall. To see what is waiting:

```sql
SELECT channel, status, attempts, last_error, next_attempt_at, created_at
FROM notifications.notifications WHERE status = 'Pending' ORDER BY created_at LIMIT 20;
```

**The gateway refuses our key** (`HTTP 401` or `403` in `last_error`, and "refused our credentials" in the log).
Messages keep waiting. Put the right key in the secret (`messaging-provider-key`) and restart the service. Rotating the
key works the same way: the gateway accepts both while the pods restart.

**A message failed or expired.** It will not be sent again by the service. `Failed` with `HTTP 400` or `422` means the
gateway refused the message itself: compare the template with the gateway's rules. An expired message was older than a
day; if the client still needs to know, staff contact them.

**The database is down.** The service pauses each partition at the message that failed and tries it again, waiting up
to a minute between attempts, and commits nothing. It keeps polling meanwhile, so it stays in its group and there is
no rebalance however long the outage lasts. Consumer lag grows. When the database returns, it carries on from where it
stopped and nothing is lost.

**A message reached the dead-letter topic.** It could not be read: an unknown message type, broken JSON, a missing
field, or a value the service cannot trust (a reference that is not a dispute reference, an empty customer, a promised
date outside 2000 to 2100). The headers say why (`dead-letter-reason`) and where it came from (`dead-letter-source`, as topic/partition/
offset). Read it with:

```bash
kafka-console-consumer.sh --bootstrap-server <broker> --topic disputes.dispute-events.v1.notifications-dlq \
  --from-beginning --property print.headers=true --property print.key=true
```

Fix the producer or the consumer, then publish the message again to `disputes.dispute-events.v1` with the same key and
headers. A repeat is harmless: the service skips an event id it has already handled. It is sent only if it is still
true by then (the dispute has not moved on from the status it describes); otherwise it is recorded as stale. The
topic keeps messages for seven days, like the events, because a message there can be a hardship event: only the
service may write to it and only operations may read it (Kafka ACLs in production).

**Replaying events.** Moving the group's offsets back (stop every instance, then `kafka-consumer-groups.sh
--reset-offsets --group notifications --to-datetime ...`) re-reads events but never sends one twice: every event
already handled is skipped. Use it to recover events that were never handled, for example after offsets were reset
forward by mistake. There is no way to make the service send a message again, on purpose.

## When the image scan fails

CI scans the service images for HIGH and CRITICAL vulnerabilities that have a fix. If one appears:

1. Check whether a patched base image exists; if so, update the digest in the `Dockerfile`.
2. If not, decide whether to accept it: record it in `.trivyignore.yaml` with an expiry of at most 14 days and in
   [SECURITY.md](../SECURITY.md#accepted-risks) with the reason and the owner. When the acceptance expires, CI fails
   again and the decision is made afresh.

## The demo container

It keeps its data and generated secrets inside the container. It runs no outbox relay and no Kafka, so the events of
every change made in it stay queued in its outbox and are never sent or removed; that is fine for an evaluation
container, and the compose stack shows the whole path. To start over, remove the container
(`docker rm -f <name>`) and run it again. It is for local evaluation only: it has no sign-in, so publish it on
loopback (`-p 127.0.0.1:8080:8080`).

## Core banking

The API calls core banking over gRPC (ADR-0027). When it cannot get an answer, clients see "We cannot load this right
now" on their transactions, with a suggestion to try again in a minute; their disputes keep loading, lodging still
works, and staff cases open without the client's other payments to the merchant.

| Setting | Default | What it does |
|---|---|---|
| `CoreBanking:Address` | none (simulated in-process) | The gRPC endpoint. Required outside demo mode, over HTTPS |
| `CoreBanking:AttemptTimeout` | 1 second | How long one call may take |
| `CoreBanking:TotalTimeout` | 3 seconds | How long a request may wait for core banking in all, retries included |
| `CoreBanking:Retries` | 2 | Retries after the first attempt, with jittered back-off |
| `CoreBanking:FailureRatio`, `MinimumThroughput`, `SamplingDuration` | 0.5, 10, 30 seconds | When the circuit opens |
| `CoreBanking:BreakDuration` | 15 seconds | How long calls fail at once before core banking is tried again |

- **Spotting an outage:** the API logs a warning for each retry and when the circuit opens (category `Polly`), and the
  `Polly` meter counts them. Client requests answering 503 on `/api/v1/transactions` count against the availability
  objective, so a long outage pages through the burn-rate alert.
- **Trying it locally:** `CHAOS_FAILURE_RATE=1 docker compose up -d --no-deps --force-recreate bank-simulator` makes
  every core banking call fail; set it back to 0 the same way. `CHAOS_LATENCY_MS` adds delay instead.

## Sign-in

The gateway signs people in with the bank's identity provider and keeps each session in an encrypted cookie (ADR-0025).

| Setting | What it is |
|---|---|
| `SignIn:Authority` | The identity provider's issuer, over HTTPS. Setting it turns sign-in on; the demo identity must then be absent |
| `SignIn:ClientId`, `SignIn:ClientSecret` | The gateway's confidential client. The secret comes from the secret store |
| `ConnectionStrings:Valkey` | Where the keys that encrypt session cookies live, shared by every gateway (see Valkey below) |
| `DataProtection:KeyDirectory` | Without Valkey: a directory every gateway pod must share, or a session made on one pod is refused by the next |

- **A session** ends after 15 minutes without use, or when the person signs out, which ends their session at the
  identity provider too.
- **To sign everyone out at once** (for example after a suspected cookie leak), delete the key
  `dp:gateway:data-protection-keys` in Valkey as the gateway user (or remove the key files from the shared directory)
  and restart the gateways: every existing cookie stops being readable.
- **To rotate the client secret**, issue a new one at the identity provider, write it to the secret store, and
  restart the gateways once it has reached them; then revoke the old one.
- **If nobody can sign in**, check the gateway's log for the identity provider's metadata address: the gateway must
  reach it on port 443 (`networkPolicy.identityProviderPeers` in the chart).

## Valkey

The gateway and the API share state through Valkey (ADR-0028), each as its own user that reaches only its own keys.

| Key prefix | Owner | What it holds | How long |
|---|---|---|---|
| `dp:gateway:data-protection-keys` | gateway | The keys that encrypt session cookies | No expiry, so never evicted |
| `dp:gateway:rate:*` | gateway | Rate-limit counts per client and window | Two minutes |
| `dp:api:core-banking:*` | API | Clients' profiles and transaction lists | 10 minutes and 60 seconds |

- **Settings:** `ConnectionStrings:Valkey` on each service, for example
  `valkey:6379,user=api,password=...,abortConnect=false`. In the chart, `valkey.address` and `valkey.tls`, with the
  passwords as `valkey-gateway-password` and `valkey-api-password` in the secret. `CoreBanking:CacheProfileFor` and
  `CoreBanking:CacheTransactionsFor` set how long reads are kept; zero turns that cache off.
- **If Valkey is down:** the gateway logs "Valkey did not answer the rate-limit check ...; this gateway is counting on its own" and limits
  each client per gateway; the API reads core banking directly. Nobody is refused because of it. Sessions made
  before the outage keep working while the gateways stay up.
- **If Valkey lost its data:** everyone signed in is signed out once and must sign in again. Disputes are not affected.
- **Rotating a password:** the users are defined on the server's command line in compose and by the platform in AWS.
  Add the new password to the user, update the secret, restart the service, then remove the old password.

## Supporting documents

Clients add documents to their disputes; each is checked, scanned by ClamAV and kept write-once (ADR-0030).

- **Settings** (`Evidence:*`): `Bucket`, `Region` and `RetentionDays` (2557, seven years); `ServiceUrl`, `AccessKey`
  and `SecretKey` for an S3-compatible store only (in AWS the API's Pod Identity role is used, and no key exists);
  `ClamAv` as host:port; `Timeout` (15 s) for each scan and storage call. `Directory` and `AllowUnscanned` are for the
  single-container demo only.
- **The API will not start** and logs "does not have Object Lock enabled": the bucket was made without Object Lock. It
  cannot be added later; make a new bucket with it (Terraform's `evidence` module does) and point `Evidence:Bucket`
  at it.
- **The API will not start** and logs "not allowed to read the Object Lock setting": its role or identity is missing
  `s3:GetBucketObjectLockConfiguration` on the bucket. It cannot prove documents are kept write-once, so it will not
  take any. If the store cannot be reached at all, the API starts and only warns: uploads wait for the store.
- **Clients are told "We can't take documents right now"** (503): ClamAV or the store did not answer. Nothing is kept,
  and the client is asked to try again in a minute; their dispute is unaffected. Check `clamav` (its health check runs
  `clamdcheck.sh`) and the store. ClamAV downloads signatures on start and refuses scans until it has them.
- **A document cannot be opened** (500, "does not match its recorded SHA-256" in the log): the stored file differs
  from what the client added. This should be impossible with Object Lock. Treat it as a security incident: the
  document is not served, and the earlier version is still in the bucket.
- **A client asks for a document to be deleted.** It cannot be, before its retention ends: the bank must keep dispute
  records, as the privacy notice says. Explain that, and offer to note on the case that the client asked.
- **Locally**, SeaweedFS keeps documents in the `evidence-data` volume; `make nuke` removes it with everything else.

## The identity signing key

The gateway signs the identity it sends the API with `IdentitySigning:Key`, which only the gateway and the API hold
(ADR-0026). Both refuse to start without it outside development. Requests the API refuses for a bad signature answer
401, like any request without a signed-in user.

**Rotating it**, without refusing anyone in between:

1. Put the new key in `IdentitySigning:Key` and the current one in `IdentitySigning:PreviousKey` (in Kubernetes,
   `identity-signing-key` and `identity-signing-previous-key` in the secret).
2. Restart the API, then the gateways. The API accepts both keys meanwhile.
3. Remove the previous key and restart the API.

If many requests suddenly get 401 after a change, check the gateway and the API have the same key, and that their
clocks agree to within a minute.

## Alerts

The alerts are Prometheus rules in [`slo-rules.yaml`](../deploy/helm/dispute-portal/files/slo-rules.yaml), explained
in [docs/slo.md](slo.md). A page needs someone now; a ticket can wait for working hours. Each alert's description
points to the section here that says what it usually means. In the compose stack, open Grafana at
http://localhost:3000 and look under Alerting, or the *Dispute Portal: service level objectives* dashboard.

## When an objective is burning

The burn-rate alerts (docs/slo.md) say clients are getting errors or waiting, not why. Start with the dashboard: the
*Dispute Portal: service level objectives* dashboard shows traffic by status and latency, so you can see when it
started and which answers are bad. Then, in order:

1. **Did it start with a release?** With canaries on, a release that fails 2% of requests aborts by itself; a smaller
   rise passes the canary and shows up here. Roll back with `helm rollback` (see Rolling back): the schema is safe
   either way. Without canaries, roll back first and look afterwards.
2. **Is it one route?** In Grafana's Explore, Tempo, find slow or failing traces from the `gateway` service and open
   the `disputes-api` span under them.
   - 503s on `/api/v1/transactions` only: core banking is down or slow (see Core banking). Disputes still work, and
     nothing here fixes it: tell the core banking team and watch the circuit breaker close once they recover.
   - 503s on document uploads only: ClamAV or the evidence store (see Supporting documents).
   - Every route slow, or 5xx with database errors in the API log: PostgreSQL. Check its connections and CPU, and
     whether a partition is missing (see Partition maintenance). Readiness takes pods out while it is down, so the
     gateway answers 502 or 503 for those requests.
   - 429s are not in these objectives: a rate limit is a client being refused on purpose.
3. **Did Valkey go?** The gateways fall back to their own rate limits and the API to its own cache; clients are signed
   out once (see Valkey). That shows as a short burst of sign-ins, not lasting errors.
4. **Lodging slow, reads fine:** the lodging transaction writes the dispute, its audit record and its outbox event
   together. Look for lock waits on `disputes.outbox` or the audit table in PostgreSQL's activity view.

A fast-burn page means the month's budget goes in about two days at this rate: act now. A slow-burn ticket can wait
for working hours, but find the cause that week.

## The SLA sweep

Each API instance runs a sweep once a minute; a PostgreSQL advisory lock lets only one sweep at a time. It declines
disputes whose question was not answered by the date given (with the reasons and the appeal route) and closes declines
whose appeal window has passed. It logs one line when it changes anything, and an error, retried on the next tick,
when it fails.

| Setting | Default | What it does |
|---|---|---|
| `SlaSweeper:Enabled` | `true` | Turn the sweep off, for example on instances kept for read traffic |
| `SlaSweeper:Interval` | `00:01:00` | How often each instance tries to sweep |

If a client says their dispute should have closed and has not, check the API's log for `SLA sweep failed`.

## Where to look

| Question | Where |
|---|---|
| Is a service up? | `/health/live` and `/health/ready` on each service; the gateway answers them only on its management port, 8081 ([ADR-0016](adr/0016-health-probes.md)) |
| What happened to one request? | Grafana, Explore, Tempo: search traces from the `gateway` service. The audit record of every change carries the same trace id, and so does its event, through the worker's publish span |
| Are events going out? | `outbox.lag` and `outbox.failed`; the worker's log names the active relay |
| Why was a request refused? | The problem details body: 401 no identity, 404 not yours, 409 conflict, 412 changed since read, 422 a rule, 428 no version, 429 rate limit |


## Running behind a load balancer

The gateway counts rate limits per client, and with no signed-in client, per address. Behind a load balancer every
connection comes from the load balancer, so set `TrustedProxies__Networks__0` (and `__1` and so on) to the network
the load balancer runs in, for example the VPC range. Only then does the gateway read the caller's address from
X-Forwarded-For, and only from those networks. Leave it empty when the gateway is reached directly: a header a caller
writes is then never believed.
