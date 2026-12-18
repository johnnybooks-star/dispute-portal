# ADR-0028: Valkey for state the instances share

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

Three things in the portal were kept per instance, and each one is wrong as soon as more than one instance runs:

1. **Rate limits.** Each gateway counted on its own, so with three gateways a client had three times their budget.
2. **Session keys.** Session cookies are encrypted with data protection keys. A cookie made on one gateway was
   refused by the next unless every pod mounted the same ReadWriteMany volume, which the cluster had to provide.
3. **Core banking reads.** Every page load asked core banking for the client's profile and transactions again, even
   seconds later, adding load to another team's system for answers that had not changed.

## Decision

1. **One Valkey** (Redis-compatible, open source; ElastiCache for Valkey in AWS), with nothing written to disk.
2. **A user per service.** The gateway's user reaches only `dp:gateway:*` keys and the API's only `dp:api:*`; neither
   may run dangerous or admin commands (no `FLUSHALL`, `KEYS`, `CONFIG`, `DEBUG`), and the default user is off. A
   compromised API pod cannot read or wipe the keys that protect sessions.
3. **Rate limits** use a sliding window of two fixed windows, weighted, checked and counted in one Lua script, so
   every gateway shares a client's budget. If Valkey does not answer within 200 ms, the gateway falls back to its own
   counter and logs a warning: limits get looser for a while, never off, and requests are not slowed.
4. **Session keys** are kept in Valkey under one key. The shared volume is still supported for a cluster without
   Valkey; the Helm chart requires one or the other when more than one gateway runs.
5. **Core banking reads** go through HybridCache: a client's profile for 10 minutes and their transaction list for 60
   seconds, in memory first and in Valkey second, so a second instance answers from the first one's call. The one
   transaction a dispute is lodged on is always read fresh, and a failure is never cached. Entries are written as the
   portal's own small records, with explicit mapping, not as core banking's types.
6. **Without Valkey** (the single-container demo, or `ConnectionStrings:Valkey` unset) everything still works with
   the per-instance behaviour, so the demo keeps starting with one command.
7. **Outside demo mode** the Helm chart requires TLS to Valkey, because the cache holds personal data, and lets only
   the gateway and the API reach it, on its port only.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Valkey (chosen) | One store for all three needs; open source after Redis's licence change; ElastiCache supports it | One more moving part to run and secure |
| PostgreSQL for rate limits and session keys | Already there | A write per request on the database that holds disputes; the wrong tool for counters that expire |
| Sticky sessions at the load balancer | No store at all | Rate limits still split; a pod restart still signs its clients out |
| A token bucket per gateway, with the budget divided by the number of pods | No store | Wrong whenever the autoscaler changes the number of pods |
| A longer cache of transactions | Fewer calls still | A dispute decision on stale data; 60 seconds keeps a list fresh enough for a person paging through it |

## Consequences

- If Valkey loses its data (compose restarts it, or a failover without a replica), everyone signed in is signed out
  once, and rate-limit counts start again. Nothing about a dispute is lost: disputes live in PostgreSQL only.
- Valkey holds a client's transactions for up to a minute. Nothing is written to disk, the API's user is the only one
  that can read them, and traffic is encrypted outside demo mode.
- The circuit breaker stays per instance (ADR-0027). Sharing it would couple instances for little gain.
- ElastiCache itself is not in the Terraform yet. The chart takes its address and the two users' passwords from the
  secret; Terraform still supplies the shared volume for session keys until the ElastiCache resource is added.

## How it is proven

- `SharedValkeyTests` (gateway, against a real Valkey with the same users): a client's budget is shared by two
  gateways; with Valkey unreachable each gateway still limits and requests are not slowed; a session made on one
  gateway is read by another.
- `CachedCoreBankingTests`: a second page load is answered from the cache with the same data; the transaction a
  dispute is lodged on is always read fresh; a failure is not remembered; each client has their own entries.
- `SharedCacheTests`: one API instance's answer serves another through Valkey; the API's user gets NOPERM on the
  gateway's keys and on dangerous commands.
- CI, on the compose stack after the load test and real sign-in: each service's keys are in Valkey under its own
  prefix, the API's user cannot read the gateway's session keys, and the gateway's user cannot run `FLUSHALL`.
- CI's chart checks: more than one gateway without Valkey or a shared volume is refused, as is Valkey without TLS
  outside demo mode.
