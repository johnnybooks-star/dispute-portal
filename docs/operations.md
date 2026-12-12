# Operations

How to release, roll back, back up, restore and look after the Dispute Portal. Commands are for the Docker Compose
stack; the same steps apply to a managed PostgreSQL and a container platform. Nothing is deployed for the
assessment, so the production parts (scheduling, alerting, a secrets manager) are named, not configured.

## Releasing

1. CI builds and tests every pull request; `main` is released only when CI is green.
2. The migrate job runs once per release, as the schema owner, before the new API starts
   ([ADR-0013](adr/0013-migrations-as-a-one-off-job.md)). In compose, the `migrate` service does this.
3. The API instances start with their least-privilege login and report ready only once PostgreSQL answers.

Every schema change after the first release is forward-only and must work with the previous API version as well as
the new one (add a column, deploy, then use it; never rename or drop in the same release). That is what makes a
rollback safe.

## Rolling back

Redeploy the previous images. Do not roll back the database: migrations have no `Down`, by design, because undoing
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

## Where to look

| Question | Where |
|---|---|
| Is a service up? | `/health/live` and `/health/ready` on each service; the gateway answers them only on its management port, 8081 ([ADR-0016](adr/0016-health-probes.md)) |
| What happened to one request? | Grafana, Explore, Tempo: search traces from the `gateway` service. The audit record of every change carries the same trace id, and so does its event, through the worker's publish span |
| Are events going out? | `outbox.lag` and `outbox.failed`; the worker's log names the active relay |
| Why was a request refused? | The problem details body: 401 no identity, 404 not yours, 409 conflict, 412 changed since read, 422 a rule, 428 no version, 429 rate limit |
