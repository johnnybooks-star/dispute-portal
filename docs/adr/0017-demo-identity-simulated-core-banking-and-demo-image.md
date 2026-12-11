# ADR-0017: A demo identity, simulated core banking and a single-container demo

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** John-Sebastian Mphuthi

## Context

The assessment must run with `docker build` and `docker run` alone, with a working client flow, and be submitted by
12 December 2026. Three real dependencies are not built yet: sign-in (OIDC with a backend-for-frontend), a core
banking service for transactions, and a deployment platform. Each needs a stand-in that is honest about being one and
can be replaced without changing the code behind it.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Identity from a header the browser sends | Trivial | Anyone could read anyone's disputes |
| **Identity set by the gateway, from configuration** | The browser can never choose; same header a real session would set | One fictional client only |
| Keycloak in the demo container | Real sign-in | Heavy, slow to start, out of time |
| **Simulated core banking behind `ICoreBanking`** | Fictional data that shows every rule; swap the adapter later | Not a network call, so no resilience to show yet |
| gRPC bank simulator service | Closer to production | Another service to build and run |
| **Demo image with PostgreSQL inside** | The real schema, migrations, roles and triggers | Not how production runs |
| Demo image with SQLite | Smaller | The schema relies on PostgreSQL partitions, triggers, roles and checks |

## Decision

- **Identity:** the gateway removes any `X-Customer-Id` from the browser on every route and sets the signed-in
  client's. Until sign-in exists, that is one fictional client from `DemoIdentity:CustomerId`. The API refuses
  requests without it (401), and every query filters by client, so another client's dispute is a 404.
- **Core banking:** `SimulatedCoreBanking` implements `ICoreBanking` with fictional transactions dated relative to
  today, chosen so each rule is visible. `--seed-demo` adds four past disputes through the domain's own methods.
- **Demo image:** the default Docker target runs PostgreSQL (the same pinned image as compose and the tests), the API
  and the gateway in one container, started in order by `deploy/demo/start.sh`. The script is PID 1 and runs as root
  only to supervise; PostgreSQL, the API and the gateway each run as their own user. The generated passwords are in
  a root-only file, so the API's user cannot read the owner password or the database files, and its least-privilege
  login really is the limit of what a bug in it can do. Compose and the per-service images are unchanged.

## Consequences

- Positive: a reviewer gets the whole client flow with one command; every boundary (gateway identity, `ICoreBanking`,
  separate images) is where the real component plugs in.
- Negative, or costs we accept: one demo client, and no sign-in, so the README publishes the port on loopback only;
  no network resilience on the transaction read yet; the demo container is not a production deployment model and is
  not scanned like the service images. A first version ran everything as one user, which meant a bug in the API
  could have read the owner password; the blind review caught that and it was fixed before release.
- Follow-ups: OIDC sign-in in the gateway sets the same header from the session; a gRPC core banking adapter with
  timeouts, retries and a cache; Helm and Terraform for the real deployment.

## What would change our mind

If reviewers need several clients, add a small client picker to the demo identity, still set by the gateway.
