# ADR-0003: Five deployable services plus an all-in-one host

- **Status:** Accepted
- **Date:** 2026-12-10
- **Deciders:** John-Sebastian Mphuthi

## Context

The job specification asks for microservice and event-driven design. Splitting a system adds network hops, deployments
and failure modes, so every boundary needs a reason: a different scaling signal, different failure behaviour or a
security edge. A reviewer must also be able to run the whole system quickly.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| One service (modular monolith) | Simplest to build and run | One scaling signal; a slow notification provider or chargeback call shares resources with client requests |
| Five services with clear reasons | Each boundary isolates a failure or scales on its own signal | More moving parts than a monolith |
| A service per concept (evidence, SLA, agents, ...) | Looks "more microservice" | Extra hops and operational cost with no independent scaling or failure benefit at this size |

## Decision

Five deployable services, each with one job:

| Service | Job | Scales on |
|---|---|---|
| Gateway | Security edge: routing, sign-in, CSRF, rate limits, security headers, hosts the web app | Requests per second |
| Disputes API | The fast, synchronous path for clients and agents | CPU and latency |
| Worker | Slow, retryable background work: outbox relay, resolution saga (the SLA sweeper moved into the API, see [ADR-0023](0023-staff-workbench.md)) | Kafka consumer lag |
| Notifications | Turns events into messages; separate so a slow provider can never delay disputes | Kafka consumer lag |
| Bank simulator | Stands in for core banking and the card scheme; outside the system boundary | Not scaled |

Every module registers itself through an `AddXxx()` method, so the same code can also run as one process. The
all-in-one host uses that for the single-container demo. Deployment topology is a configuration choice, not a rewrite.

Only the gateway is exposed to the internet. Internal services are reached through it.

## Consequences

- Positive: failures stay contained (notifications cannot block disputes), each service scales on the signal that
  matters to it, and security controls live in one place at the edge.
- Negative: more containers to run locally, and an extra network hop through the gateway, which costs about a
  millisecond inside a cluster.
- Follow-up: in AWS the gateway's routing role can move to an Application Load Balancer if needed; the BFF sign-in and
  security headers stay in the gateway.

## What would change our mind

Two services that always scale and fail together would be merged. A service needing its own release cadence, or a
team of its own, would justify a further split.
