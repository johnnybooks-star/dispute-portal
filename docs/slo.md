# Service level objectives

What "working" means for a client, in numbers, and how each one is measured. The targets are set for the client's
experience, not for what the code happens to do, and they are tested: `make load` (and CI, on every change) drives
the stack with a client's journey and fails if a latency or error target is missed.

## Objectives

| What the client feels | Indicator (measured at the gateway unless stated) | Objective | Window |
|---|---|---|---|
| The app answers | Share of client API requests that do not fail with a 5xx | 99.9% | 30 days |
| Pages load quickly | Read requests (`GET /api/v1/...`) answered within 300 ms | 95%, and 99% within 1 s | 30 days |
| Lodging feels instant | `POST /api/v1/disputes` answered within 500 ms | 95% | 30 days |
| Changes reach the bank's systems | Dispute events published to Kafka within 5 s of the change (`outbox.lag`) | 99% | 30 days |
| The client is told | A message recorded within 60 s of the change, for events that send one | 99% | 30 days |

The first three are what a client waits for. The last two run behind the response and never slow it: a dispute is
saved and answered before its event leaves the outbox ([ADR-0005](adr/0005-transactional-outbox-and-kafka.md)).

**Error budget.** 99.9% over 30 days leaves about 43 minutes of failing requests. When a month's budget is spent,
changes that are not fixes wait until the service is back within its objective.

## How they are measured

- **Requests and latency:** the gateway's `http.server.request.duration` histogram (OpenTelemetry, ASP.NET Core's
  own), by route and status code, exported to the collector. The gateway sees what the client sees, including the
  API's time and its own.
- **Event freshness:** `outbox.lag`, the age of the oldest unpublished event on the database's own clock
  ([operations](operations.md)).
- **Messages:** consumer lag of the `notifications` group, and `notifications.handled` by outcome.

Alerting on these is designed, not built: burn-rate alerts (fast, 2% of the budget in an hour; slow, 5% in six hours)
on the request and latency objectives, and the thresholds in [operations](operations.md) for lag.

## The load test

[`ops/load/client-journey.js`](../ops/load/client-journey.js) is the client's journey as k6 runs it:

- **Browsing**, at a steady 20 journeys a second: the transaction list, the dispute history and one dispute's
  timeline, about 60 requests a second.
- **Retrying a lodging**, at 2 a second: the same dispute sent again with its Idempotency-Key, as a phone on a bad
  connection does. Each must return the original dispute, and no second one may be created.

It fails if any read objective or the lodging objective is missed, if more than 0.1% of requests fail, or if any
response is a 5xx. All requests come from the one fictional demo client, so the run lifts the gateway's per-client
rate limits (`GATEWAY_READS_PER_MINUTE`, `GATEWAY_CHANGES_PER_MINUTE`): it stands in for many clients, and measures
the system's capacity, not one client's allowance. The limits themselves are tested in the gateway's tests.

A CI runner is a small, shared machine with every service on it, so passing there is a floor, not a capacity figure.
Sizing for production is a separate run, against the real topology, with the bank's own traffic figures, which this
project does not have.
