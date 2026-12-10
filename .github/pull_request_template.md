## Summary

- What changed and why (one to three bullets)

## Changes

-

## Test plan

- [ ] Unit, integration or end-to-end tests added or updated
- [ ] `dotnet test --solution DisputePortal.slnx` passes locally
- [ ] `npm --prefix web run lint`, `npm --prefix web run lint:rules` and `npm --prefix web run build` pass locally

## Review checklist

- [ ] No secrets, tokens or real personal data
- [ ] Every new endpoint has an authorisation policy and an ownership check
- [ ] Input is validated; no string-built SQL; no `dangerouslySetInnerHTML`
- [ ] Money-moving and state-changing operations are idempotent and audited
- [ ] New queries reviewed with `EXPLAIN (ANALYZE, BUFFERS)`; no N+1 queries
- [ ] Every outbound call has a timeout; only transient, idempotent operations are retried
- [ ] Metrics, logs and traces added for new behaviour; no personal data in logs
- [ ] Database migrations are backwards compatible and safe to roll back
- [ ] Accessibility checked: keyboard, focus, labels, contrast
- [ ] ADR added or updated if a decision changed
- [ ] README updated if features or controls changed

## Security review findings

| Severity | File and line | Finding | Fix |
|---|---|---|---|
