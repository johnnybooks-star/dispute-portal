# ADR-0031: Canary releases, secrets from the platform, and signed images

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

ADR-0020 deployed with plain rolling updates and an existing Secret, and named three things as the target but not
built: canaries that stop a bad release by themselves, ExternalSecret objects, and a supply chain where a cluster can
prove an image is the one CI built. With the repository public, CodeQL and keyless signing cost nothing, and kind can
run both controllers in CI. A rolling update proves new pods start; it does not prove they work. A Secret made by hand
is a copy nobody tracks. An image named by digest proves it has not changed, not who built it.

## Decision

1. **The gateway and the API are released as Argo Rollouts canaries** when `rollouts.enabled`. They become Rollouts
   with the same pod template as before. A share of pods (25%, then 50%, five minutes each) runs the new version, and
   Argo Rollouts aborts by itself, leaving every pod on the old version, if:
   - the new pods are not ready within the deadline (`progressDeadlineAbort`); or
   - the service's 5xx share passes 2% at any measurement from the first step. Prometheus answers this from a new
     recording rule, `release:requests_failing:ratio_rate2m`, in the same rules file as the SLOs, with a promtool test.

   The worker and notifications keep rolling Deployments: they take no requests to judge them by, and the relay's
   leader lock already keeps one active. The autoscalers target the Rollouts. The chart refuses a canary without
   analysis outside demo mode, without a Prometheus address, without the recording rules loaded, or over plain HTTP.
2. **The Secrets come from AWS Secrets Manager through the External Secrets Operator** when
   `externalSecrets.enabled`. The chart makes a ClusterSecretStore that only its own namespace may use, and an ExternalSecret per Secret,
   each extracting a JSON map whose keys are the chart's key names, the shape Terraform writes. They are hooks before
   the migrations, which need the owner's password. Helm recreates hooks on each upgrade, so the Secrets are not owned
   by their ExternalSecret (creationPolicy Orphan): recreating one never deletes the Secret running pods read. The
   operator uses its own Pod Identity role from the eks module, which may read those two secrets only. Terraform's
   `helm_values` turns this on with the secrets' names.
3. **CodeQL** analyses C#, TypeScript and the workflows on every pull request and weekly, with the security-extended
   queries, over the shipped code only. The job fails on any high or critical finding, through a small gate over the
   SARIF output with its own tests, so the rule does not depend on repository settings.
4. **Images are published, signed and verified from main** by `.github/workflows/images.yml`. Each one is:
   - built and scanned by Trivy before it is pushed;
   - pushed to GitHub Container Registry and named by digest from then on;
   - signed with cosign, keyless, bound to that workflow on this repository through GitHub's OIDC token;
   - given its CycloneDX bill of materials as a signed attestation, plus SLSA build provenance;
   - verified as a cluster would check it.

   `deploy/policies/require-signed-images.yaml` is the Kyverno policy a cluster enforces with: only images signed by
   that workflow on main, with a signed bill of materials, by digest.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Argo Rollouts, canary by pod share, analysis on the service's 5xx share (chosen) | No mesh needed; aborts by itself; reuses the SLO rules and tests | Without a mesh the share is by pod count, and the metric covers every pod, not only the canary's |
| Flagger | Similar | Needs a mesh or ingress controller to shift traffic |
| A mesh with per-version metrics | Exact traffic split; compares canary to stable | A mesh to run and secure for one service pair |
| `workloadRef` to the existing Deployments | Switching on causes no replacement | Two objects per service to reason about; the Deployment lingers at zero replicas |
| A namespaced SecretStore with no sign-in | One object fewer | Any namespace could create the same and read these secrets with the operator's own AWS identity; a ClusterSecretStore limited to the release namespace, and a policy refusing such stores, close that |
| Secrets made by hand or by the pipeline | Nothing to install | Untracked copies; rotation means touching every cluster |
| The ExternalSecrets as ordinary chart objects | Removed with the release | Created after the migration hooks that need them, so a first install would wait forever |
| Signing with a stored key | Works offline | A key to protect, rotate and revoke; keyless binds the signature to the workflow itself |
| Signing without verifying in the pipeline | Faster | A broken signature would first be found by the cluster refusing to start |

## Consequences

- Switching rollouts on replaces each Deployment with a Rollout, once: do it in a quiet period, or first adopt the
  Deployment with `workloadRef`. Afterwards, `kubectl argo rollouts` promotes, aborts and retries a release.
- A release now takes about ten minutes to reach every pod. That is the price of finding a bad one at 25%.
- The analysis judges the whole service. A canary that fails a little (under 2% of all traffic) passes; the SLO burn
  alerts still catch it. With a mesh, the query would compare the canary's own error rate to the stable one's.
- The store and ExternalSecrets, as hooks, are left behind by `helm uninstall`, like the Secrets they fill.
- Changed secrets reach running pods when they restart, as before.
- The two Kyverno policies are checked against the CRD schema in CI but not run: the cluster that enforces them is the
  bank's. They are Configured, not Built.
- The image policy also refuses any other image in the release namespace (the partition job's digest-pinned Postgres
  is the one exception), so a pod cannot avoid the signature check by using a name the rule does not match.
- GitHub Container Registry holds the signatures and attestations beside each image. A bank registry (ECR) gets them
  with `cosign copy`, and the policy then names that registry too.

## How it is proven

- On kind in CI, with the real controllers (charts checked against pinned hashes):
  - the services' Secret is filled by the External Secrets Operator, not owned by its ExternalSecret;
  - an upgrade takes both canaries through every step with the service answering;
  - a release whose new pods never become ready is aborted by itself after the deadline, while the client keeps
    being served by the old version, and putting the old image back recovers at once.
- `promtool test rules`: the per-service ratio, kept apart per service, and a quiet service read as nothing failing.
  Broken once by dropping `by (job)`, and the test failed.
- kubeconform with the CRD catalogue: the Rollouts, AnalysisTemplate, SecretStore, ExternalSecrets and the Kyverno
  policy. Six new refusals, each with its own message.
- CodeQL on every pull request; the severity gate was tested against clean, high, suppressed and pack-defined rules.
- The Images workflow verifies each image's signature, bill of materials and provenance after signing.
