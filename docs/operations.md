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

## When the image scan fails

CI scans the service images for HIGH and CRITICAL vulnerabilities that have a fix. If one appears:

1. Check whether a patched base image exists; if so, update the digest in the `Dockerfile`.
2. If not, decide whether to accept it: record it in `.trivyignore.yaml` with an expiry of at most 14 days and in
   [SECURITY.md](../SECURITY.md#accepted-risks) with the reason and the owner. When the acceptance expires, CI fails
   again and the decision is made afresh.

## The demo container

It keeps its data and generated secrets inside the container. To start over, remove the container
(`docker rm -f <name>`) and run it again. It is for local evaluation only: it has no sign-in, so publish it on
loopback (`-p 127.0.0.1:8080:8080`).

## Where to look

| Question | Where |
|---|---|
| Is a service up? | `/health/live` and `/health/ready` on each service; the gateway answers them only on its management port, 8081 ([ADR-0016](adr/0016-health-probes.md)) |
| What happened to one request? | Grafana, Explore, Tempo: search traces from the `gateway` service. The audit record of every change carries the same trace id |
| Why was a request refused? | The problem details body: 401 no identity, 404 not yours, 409 conflict, 412 changed since read, 422 a rule, 428 no version, 429 rate limit |
