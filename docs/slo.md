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
| The client is told | A message accepted by the messaging gateway within 60 s of the change, for events that send one | 99% | 30 days |

The first three are what a client waits for. The last two run behind the response and never slow it: a dispute is
saved and answered before its event leaves the outbox ([ADR-0005](adr/0005-transactional-outbox-and-kafka.md)).

**Error budget.** 99.9% over 30 days leaves about 43 minutes of failing requests. When a month's budget is spent,
changes that are not fixes wait until the service is back within its objective.

## How they are measured

- **Requests and latency:** the gateway's `http.server.request.duration` histogram (OpenTelemetry, ASP.NET Core's
  own), by route and status code, exported to the collector. The gateway sees what the client sees, including the
  API's time and its own. Its buckets have an edge at every threshold here (300 ms, 500 ms, 1 s), so "within 300 ms"
  is counted, not estimated (`SloMetricTests`).
- **Lodging latency** is measured at the API, on its `POST /api/v1/disputes` route: at the gateway every API call
  shares one proxy route, so a lodging cannot be told apart from other changes.
- **Event freshness:** `outbox.lag`, the age of the oldest unpublished event on the database's own clock
  ([operations](operations.md)).
- **Messages:** consumer lag of the `notifications` group, `notifications.handled` by outcome, and on the sending
  side `notifications.oldest_pending_age` (how long the oldest unsent message has waited) and
  `notifications.delivered` by outcome.

## Alerts and the dashboard

Every objective has two burn-rate alerts (the multi-window method from Google's SRE workbook):

| Alert | Fires when | Severity |
|---|---|---|
| Fast burn | 2% of the month's budget goes in an hour: the 1-hour **and** 5-minute rates are both over 14.4 times the budget | Page |
| Slow burn | 5% of the budget goes in six hours: the 6-hour **and** 30-minute rates are both over 6 times the budget | Ticket |

The short window has to agree, so an alert clears within minutes of the problem stopping, and a brief blip never
pages anyone. The event pipeline has alerts on the thresholds in [operations](operations.md): events waiting over a
minute, not exactly one active relay, a message set aside, a notification dead-lettered, client messages waiting over
five minutes to be sent, and a message failed or expired.

| Where | What |
|---|---|
| [`slo-rules.yaml`](../deploy/helm/dispute-portal/files/slo-rules.yaml) | Recording rules for each objective's bad-request ratio over 5 minutes, 30 minutes, 1 hour and 6 hours, and the alerts |
| [`slo-rules.test.yaml`](../ops/monitoring/slo-rules.test.yaml) | Unit tests: the failing ratio reads 0, not nothing, before the first 5xx; a sustained failure rate pages, failures inside the budget and a two-minute blip do not, slow reads page while very slow ones do not, and each event alert fires only after its delay |
| [`dispute-portal-dashboard.json`](../deploy/helm/dispute-portal/files/dispute-portal-dashboard.json) | The objectives, the budget left, burn rates against the alert lines, traffic by status, latency, and the event pipeline |

Both files are used as they are by the compose stack (Grafana at http://localhost:3000, under Dashboards and
Alerting) and by the Helm chart (`monitoring.prometheusRule.enabled` and `monitoring.dashboard.enabled`, for the
Prometheus Operator and Grafana's dashboard sidecar). CI checks the rules and every dashboard query with promtool,
runs the unit tests, and after the load test checks that Grafana loaded the rules and dashboard and that every metric
the rules read exists under the name they use.

Consumer lag of the `notifications` group has no alert yet: it needs a Kafka exporter, which the compose stack
does not run. The dead-letter alert, the waiting-message alert and `notifications.handled` cover the failures that
lose or delay a message.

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
