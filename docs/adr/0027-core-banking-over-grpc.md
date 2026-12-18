# ADR-0027: Core banking over gRPC, behind a resilient adapter

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

The portal needs core banking for three things: who the client is, their transactions, and one transaction when a
dispute is lodged. Until now it was simulated in-process behind `ICoreBanking`. In a bank, core banking is another
team's system on another network. It is sometimes slow and sometimes down, and the portal must not make a client's
experience worse than it has to, or make core banking's bad day worse with a flood of retries.

## Decision

1. **A versioned gRPC contract** (`src/Contracts/Protos/CoreBanking/V1/core_banking.proto`): read-only calls, money in
   minor units with its currency, card numbers as the last four digits only. Breaking changes go into v2; within v1
   fields are only added. Client and server code are generated from the same file, so they cannot drift.
2. **A resilient adapter** (`GrpcCoreBanking`), with Polly v8, outermost first:
   - a total timeout of 3 seconds, so the slowest answer a client can get is bounded;
   - two retries with exponential, jittered back-off, safe because every call is a read; only failures another
     attempt could fix are retried (unavailable, deadline exceeded, aborted, resource exhausted, internal, a
     timeout), never "not found" or "invalid argument";
   - a circuit breaker: when half of at least ten calls in 30 seconds fail, calls fail at once for 15 seconds, so a
     struggling core banking system gets room to recover;
   - a timeout of 1 second per attempt.
3. **Degrade, do not fail.** "Core banking can't answer" is one exception the API turns into a 503 with `Retry-After:
   30` and a message saying the client's disputes are safe. Disputes are stored by the portal and never need core
   banking to load. Lodging still works without the list of the client's other transactions (the automatic checks
   are skipped), and a staff case opens without the client's other payments to the merchant.
4. **The bank simulator** serves the same fictional ledger over gRPC in the compose stack, with faults that can be
   switched on (`Chaos:FailureRate`, `Chaos:LatencyMilliseconds`, `Chaos:FailFirstCalls`). The single-container demo
   keeps the in-process simulation, so it still starts with one command.
5. **Outside demo mode**, the Helm chart requires the core banking address over HTTPS and lets the API reach it on
   that port only.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| gRPC with a versioned contract (chosen) | Typed, fast, HTTP/2; a contract both sides compile against; the stack in the job spec | Needs HTTP/2 end to end; less readable on the wire than JSON |
| REST with OpenAPI | Familiar, easy to inspect | Contract drift unless generated both ways; more parsing per call |
| Retries in the HTTP handler (Microsoft's standard resilience handler) | One line to add | gRPC reports most failures in trailers with HTTP 200, which an HTTP handler cannot see, so it would not retry them |
| No circuit breaker, retries only | Simpler | Every client request multiplies load on core banking exactly when it is failing |
| Cache transactions to ride out outages | Fewer calls | Stale balances and statuses in a dispute decision; planned only as a short cache for reads (Valkey) |

## Consequences

- Two findings while building it are now tested: an attempt cut short by its timeout must surface as .NET's own
  cancellation, or Polly sees gRPC's CANCELLED and never retries; and Polly's logs would have included each call's
  result, which here is a client's transactions, so only the type of result is logged.
- The circuit is per API instance. With several instances each one learns about an outage on its own, which costs a
  few extra calls to a failing system; a shared breaker is not worth its coordination.

## How it is proven

- `GrpcCoreBankingTests`, against the simulator over real gRPC in memory: every field crosses the contract; "not
  found" is not retried; a short outage is retried away; a persistent one is reported unavailable after the retries;
  a slow attempt is cut short and retried; slow core banking is given up on within the total time; the circuit
  opens and calls stop reaching it; the logs never carry client data, and an outage is a warning, not an error.
  Removing the circuit breaker, and the timeout handling, each made a test fail.
- `CoreBankingOutageTests`: the transaction list answers 503 with Retry-After while disputes still load; a dispute is
  lodged without the automatic checks; a staff case opens without the other payments.
- In CI on the real stack: the simulator is switched to fail every call, the list must answer 503 quickly while
  disputes load, and it must recover by itself once the simulator is back.
