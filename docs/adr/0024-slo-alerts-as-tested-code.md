# ADR-0024: Burn-rate alerts as tested code, one set of files for every environment

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

The service level objectives (docs/slo.md) were measured and load-tested, but nothing told anyone when one was being
missed. Alerts that fire on every blip get muted; alerts that fire too late let a month's error budget go in a day.
An alert is also only as good as its query: a metric renamed by an exporter, or a histogram without a bucket at the
threshold, gives an alert that can never fire, and nobody notices until an incident.

## Decision

1. **Multi-window, multi-burn-rate alerts** for each objective: page when 2% of the 30-day budget goes in an hour
   (1-hour and 5-minute rates both over 14.4 times the budget), ticket when 5% goes in six hours (6-hour and 30-minute
   rates both over 6 times). Recording rules compute each bad-request ratio once per window.
2. **Prometheus rules, not Grafana-managed alerts.** The rules file is plain Prometheus, which the Prometheus Operator
   (a PrometheusRule), Amazon Managed Prometheus and the compose stack's Prometheus all load as is.
3. **One copy.** The rules and the dashboard live in the Helm chart's `files/`; the compose stack mounts the same
   files into the Grafana LGTM container, so what is tested locally is what a cluster runs.
4. **Tested like code.** promtool unit tests prove each alert fires when it should and stays quiet when it
   should not (inside the budget, a two-minute blip). Every dashboard query is parsed by promtool. The request-duration
   histogram gets bucket edges at 300 ms, 500 ms and 1 s, tested in the gateway. After the load test, CI checks that the
   running Prometheus loaded every rule and that every metric the rules read exists under the name they use.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Multi-window burn rates (chosen) | Pages on fast budget loss, tickets on slow loss, clears quickly, ignores blips | More rules to read; needs recording rules |
| A fixed error-rate threshold (for example 1% for 5 minutes) | Simple | Pages on short blips that cost little budget, and misses a slow leak that spends the month in a week |
| Grafana-managed alert rules | Edited in the same UI as dashboards | Stored in Grafana's database or its own provisioning format; not portable to the Prometheus Operator or Amazon Managed Prometheus; harder to unit test |
| Rules and dashboard copied into compose and the chart | Each environment self-contained | Two copies drift; one would be untested |

## Consequences

- Turning alerting on in a cluster is two values in the chart; routing pages and tickets is Alertmanager's job and
  depends on the bank's on-call tooling, so it is not configured here.
- Consumer lag of the notifications group has no alert until a Kafka exporter runs; the dead-letter alert covers a
  lost message.
- When the LGTM image is upgraded, its Prometheus settings must be compared with `ops/monitoring/prometheus.yaml`,
  which copies them and adds the rule files.
