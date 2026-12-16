# ADR-0020: Kubernetes with a Helm chart, proven on a throwaway kind cluster in CI

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** John-Sebastian Mphuthi

## Context

The services run in docker compose, and CI proves that stack end to end. The target platform is Kubernetes (EKS in
the AWS design). A chart that is only written and linted proves little: probes that never pass, a policy that blocks
the database, or a migration that cannot reach its secret only show up when something is installed. There is no AWS
account for this project, and none should be needed to show the deployment works.

## Options considered

1. **Plain manifests or Kustomize.** Simple, but environments differ in more than a few fields (image digests, TLS to
   the database, SASL, peers for the network policies), and migrations need to run before each release, which Helm
   hooks give for free.
2. **A Helm chart, linted only.** Cheap, and catches syntax, but not behaviour.
3. **A Helm chart installed on a throwaway kind cluster in CI.** A few minutes per pull request; proves the chart
   installs, migrates, serves, enforces its network policies and upgrades. Chosen.

For migrations: running them from the services at start-up (rejected, ADR-0013: every replica would race, and the
services would need the owner's password), an init container (rejected: same password problem, and it runs per pod),
or a Job as a pre-install and pre-upgrade hook (chosen: once per release, as the owner, and the release waits).

For rollouts: Argo Rollouts canaries with automatic rollback on error rate are the target, but they need the Argo
controller and Prometheus analysis to mean anything. Plain rolling Deployments with no unavailable pod were used
first; ADR-0031 adds the canaries.

## Decision

- `deploy/helm/dispute-portal` deploys the four services, the two migration Jobs as hooks, a daily CronJob that
  creates timeline partitions as a login that may only do that, Services, autoscalers for the stateless services,
  disruption budgets, one service account per service, and default-deny network policies. A Gateway API route and a
  KEDA scaler for notifications are optional.
- Pods run non-root with read-only root file systems, no capabilities, the runtime's default seccomp profile and no
  service account token. Probes use the management port.
- Credentials come from an existing Secret only; the chart refuses to render without it. Each container connects as
  one login and gets its password as `PGPASSWORD`, so it is never in a connection string, where a `;` could change
  the rest. The owner's password can sit in a Secret of its own, read only by the migration jobs. With SASL, the
  relay and notifications are separate Kafka users.
- Safe by default: demo mode is off, and the chart refuses to render demo mode with a public route, an image without
  a digest or an unverified database connection outside demo mode, a route without host names, or a gateway Service
  other than ClusterIP. CI checks each refusal by its message.
- `values.schema.json` rejects unknown settings, a malformed digest, an unpinned maintenance image and a Kafka setting
  outside the security prefixes before anything is applied.
- CI lints and renders the chart in a demo and a production shape and checks every object against the Kubernetes
  schemas (kubeconform, with the CRD catalogue for KEDA and Gateway API). It then runs `scripts/kind-smoke.sh`, which
  builds the images, installs the chart on kind next to the same PostgreSQL and Kafka images as compose, and proves:
  the migrations ran; every service is ready, non-root and read-only; a dispute lodged through the gateway becomes
  the client's SMS and push message; the partition job runs; the API's management port serves health only; a pod
  outside the release cannot reach the API but can reach the gateway (each probe reports what happened, so a broken
  probe fails the test rather than passing as "refused"); and an upgrade that changes the pods runs both migrations
  again and rolls every service.
- A blind review of the chart (13 December) found three High, five Medium and eight Low issues. One High, the API
  answering on its management port, was not real: the shared service defaults return 404 for anything but health
  there, judged by the port the connection arrived on; the kind test now checks it. The rest were fixed as above.

## Consequences

- The deployment is tested, not just written, at no cloud cost. `make kind` runs the same locally.
- kind is one node, so zone spreading and disruption budgets are rendered and schema-checked but not exercised. TLS to
  the database, SASL to Kafka, the KEDA scaler and the route are rendered and schema-checked, not run: kind has no
  RDS, MSK or load balancer.
- PostgreSQL and Kafka are the platform's (RDS, MSK); the chart does not deploy them. The test cluster's stand-ins are
  fixtures, not part of the chart.
- **Built since:** the AWS resources (ADR-0021), and Argo Rollouts canaries and ExternalSecret objects (ADR-0031).
  **Not built:** a ServiceMonitor. The partition maintenance image (PostgreSQL's own, for psql) has a shell, unlike
  the services' chiseled images; it runs as a non-root user with a read-only file system. The chart has the seams for each: digests per service, an existing Secret, the
  management port, and peers for the network policies.

## What would change our mind

- If the platform team runs Argo CD, the chart stays and the hooks become sync waves.
- If a future kind stops enforcing network policies, the smoke test fails loudly instead of passing: it was run once
  with the policies switched off and failed at exactly that check.
