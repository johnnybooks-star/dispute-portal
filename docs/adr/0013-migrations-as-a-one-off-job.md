# ADR-0013: Database migrations run as a one-off job, never at start-up

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** John-Sebastian Mphuthi

## Context

EF Core can apply migrations when the application starts. That is convenient, but the API runs as several instances:
they would all try to migrate the same database at once. It would also mean the running API needs the rights to change
the schema, which an attacker who reached the API could use to disable the append-only triggers or drop the audit
trail. And a failed migration would stop every instance from starting.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Migrate on application start-up | Nothing extra to run | Instances race; the API needs schema rights; a bad migration takes the service down |
| A one-off job before each release | One migrator, owner rights only there; the release stops if it fails | One more step in the deployment |
| Generated SQL scripts run by a DBA | Full manual control | Slow, and easy to get out of step with the code |

## Decision

- The API has a `--migrate` command (`src/Disputes/Disputes.Api/Program.cs`): it applies pending migrations, logs what
  it did and exits. It is the same image as the API, so the migrations always match the code being released.
- It runs once per release as the schema owner: the `migrate` service in docker compose today, and a pre-upgrade Job
  once the Helm chart exists. The API waits for it (`service_completed_successfully` in compose).
- The running API connects as `disputes_api`, a login in the least-privilege `disputes_app` role. Its rights are set
  by the migration; the login itself is created by the environment's setup (`deploy/postgres/initdb` locally).
- Until the first release, the initial migration is still being shaped and is changed in place: nothing has run it
  outside tests, and a second migration would have to backfill a timeline its own trigger refuses to update. From the
  first release onwards, every change is a new, forward-only migration, and the initial one is never edited again.
- Migrations are never rolled back. The initial migration's `Down` throws, because rolling it back would delete the
  audit trail. A bad release is fixed by rolling forward with a new migration, or by restoring a backup. Breaking
  schema changes use expand and contract, so the previous release keeps working during a rollout.

## Consequences

- Two jobs can still overlap (a retried deployment while the last job is stopping). Each run therefore holds a
  PostgreSQL advisory lock for its whole length, on the connection that migrates, so another waits and then finds
  nothing to do. EF Core's own lock on the history table was not enough: a test running migrators at once failed in
  CI with a table created twice. The lock ends with the session, so a job that dies cannot leave it held.
- Positive: no race between instances; the API cannot change the schema; a failed migration stops the release before
  any instance runs new code against an old schema. CI proves the API is connected as the least-privilege login.
- Negative: one more step per deployment, and the local database volume must be recreated (`make nuke`) when the
  database set-up changes, because the init script runs only on a new volume.
- In production the owner should itself be a role without a login, assumed only by the migration job and by audited
  break-glass access. That is designed for the Kubernetes and AWS set-up, not built locally.
