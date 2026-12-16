# Security policy

## Scope

This is an assessment and demonstration project. It is not a Capitec product, it holds no real customer data, and it
must never be connected to real banking systems or used with real credentials.

## Reporting a vulnerability

Please report vulnerabilities privately through GitHub: open the repository's **Security** tab and choose
**Report a vulnerability**. Do not open a public issue.

Include the affected component, steps to reproduce, the impact you expect and, if possible, a suggested fix.
Reports are acknowledged within five working days.

## Supported versions

Only the latest commit on `main` is supported.

## Verifying an image

Every image published from `main` is signed keyless by the Images workflow, with a signed CycloneDX bill of materials
and SLSA provenance (ADR-0031). To check one before running it:

```bash
image=ghcr.io/johnnybooks-star/dispute-portal-api@sha256:<digest>
signer=https://github.com/johnnybooks-star/dispute-portal/.github/workflows/images.yml@refs/heads/main
cosign verify --certificate-identity "$signer" --certificate-oidc-issuer https://token.actions.githubusercontent.com "$image"
cosign verify-attestation --type cyclonedx --certificate-identity "$signer" \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com "$image"
gh attestation verify "oci://$image" --repo johnnybooks-star/dispute-portal
```

A cluster enforces the same with `deploy/policies/require-signed-images.yaml`.

## Accepted risks

A known vulnerability is accepted only with a reason, an owner and an expiry date of no more than 14 days. Each one is
listed here and in [`.trivyignore.yaml`](.trivyignore.yaml). The image scan in CI stops ignoring it once it expires,
so the build fails and the decision has to be made again.

There are no accepted risks today.

| Closed | Vulnerability | How it was handled |
|---|---|---|
| 2026-12-15 | CVE-2026-136270 (glibc, HIGH) in the .NET 10.0.16 chiseled runtime image | Accepted on 11 December by John-Sebastian Mphuthi with compensating controls (no shell, no setuid or setgid files, non-root, no capabilities) while no patched image existed. Microsoft then rebuilt the 10.0.16 image with `libc6` 2.39-0ubuntu8.13; the `Dockerfile` pins that build by digest and the exception was removed, so the CI image scan now proves it gone. |

When a patched image is published for an accepted risk, update the digest in the `Dockerfile` and remove the entry
from both places.
