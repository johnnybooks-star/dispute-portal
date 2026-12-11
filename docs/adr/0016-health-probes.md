# ADR-0016: Health probes check only what decides each probe's outcome

- **Status:** Accepted
- **Date:** 2026-12-10
- **Deciders:** John-Sebastian Mphuthi

## Context

Kubernetes and Docker use three probes, and each one triggers a different action:

| Probe | Question | Action on failure |
|---|---|---|
| Liveness | Is the process stuck? | Restart the container |
| Readiness | Can this instance serve requests right now? | Remove it from load balancing, without restarting |
| Startup | Has the process finished starting? | Keep waiting, then restart if it never starts |

A common mistake is to check every dependency in every probe. If liveness checks the database, a short database outage
makes Kubernetes restart every instance at once, and a blip becomes a full outage with a cold start on top.

The same reasoning applies to readiness. The design already keeps working without Kafka (events wait in the
transactional outbox) and without Valkey (the cache falls back to the source). If readiness checked those, a Kafka or
Valkey outage would remove every API instance from service, causing exactly the outage the design avoids.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Check all dependencies in every probe | Simple to explain | Turns dependency blips into restarts and full outages |
| Readiness checks every dependency | Liveness is safe | A soft dependency outage still takes the whole API out of service |
| Liveness checks nothing external; readiness checks hard dependencies only | Each probe's action matches what actually broke | Soft dependency problems need their own monitoring |

## Decision

- **Liveness** (`/health/live`) checks only that the process responds. It never checks another system.
- **Readiness** (`/health/ready`) checks hard dependencies only: for the Disputes API that is PostgreSQL, the system of
  record. Kafka and Valkey are not readiness checks.
- **Startup** (`/health/startup`) has its own endpoint so a slow start can be given extra time without loosening liveness.
- Each dependency check has a two-second timeout, so a hung dependency cannot hang the probe.
- Soft dependencies (Kafka, Valkey, core banking) are watched through metrics, alerts and the operations status page
  instead, where "degraded" is a meaningful state.
- Health responses are never cached, and health requests are left out of traces so they do not drown real traffic.

Container images have no shell or curl, so the image's Docker health check runs the application itself with
`--healthcheck`. That calls **liveness**, not readiness: Docker has only one health check, and platforms such as ECS
restart a container when it fails, so it must behave like liveness. `--healthcheck=ready` calls readiness for tooling
that only routes traffic. CI uses it to prove the API reached PostgreSQL.

## Consequences

- Positive: in Kubernetes, a database outage removes API instances from load balancing but never restarts them, and
  they return on their own when the database recovers. This was verified by stopping PostgreSQL under a running API:
  liveness stayed healthy, readiness failed, and readiness recovered without a restart.
- Docker Compose does not route by health status, so locally every API instance keeps receiving requests during a
  database outage and returns errors. That is acceptable for a development stack.
- Negative: a broken Kafka or Valkey connection does not show in readiness, so alerting must cover it. That is planned
  with the observability work.

## Management port

The gateway is the only service on the internet, so its health endpoints answer only on a management port
(`Management:Port`, 8081 in the image) that is never published, and that port answers nothing else. The check uses the
port the connection arrived on. `RequireHost("*:8081")` was rejected because it matches the `Host` header, which the
caller writes: a request to the public port could simply claim the management port. `--healthcheck` calls the
management port when one is set.

## Known constraint

The gateway rejects requests for unknown host names, on every port. Kubernetes and load balancer health probes call a
pod by its IP address, so the probes must send an allowed host name (an `httpHeaders` entry with `Host: localhost` in
the probe). Exempting the management port from host filtering would avoid that, but it means replacing the framework's
host filtering with our own, which is not worth it before there is a cluster to deploy to.

## What would change our mind

A dependency that becomes essential for every request would move into readiness.
