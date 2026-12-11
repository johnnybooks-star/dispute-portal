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

## Accepted risks

A known vulnerability is accepted only with a reason, an owner and an expiry date of no more than 14 days. Each one is
listed here and in [`.trivyignore.yaml`](.trivyignore.yaml). The image scan in CI stops ignoring it once it expires,
so the build fails and the decision has to be made again.

| Vulnerability | Where | Why it is accepted | Owner | Expires |
|---|---|---|---|---|
| CVE-2026-136270 (glibc, HIGH) | `libc6` 2.39-0ubuntu8.12 in the .NET 10.0.16 chiseled runtime image | Fixed upstream, but no patched .NET runtime image exists yet. Exploiting it needs an attacker who can set environment variables in the container and run a setuid program. The images have no shell and no setuid or setgid files (checked in CI), and run as a non-root user with no-new-privileges and no capabilities | John-Sebastian Mphuthi | 2026-12-25 |

When a patched image is published, update the digest in the `Dockerfile` and remove the entry from both places.
