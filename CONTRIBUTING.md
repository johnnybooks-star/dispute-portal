# Contributing

## Setup

1. Install the .NET SDK version in `global.json` and Node.js from `.nvmrc`.
2. `cp .env.example .env` and fill in local values. `.env` is never committed.
3. Build and test before opening a pull request:

   ```bash
   dotnet build DisputePortal.slnx
   dotnet test --solution DisputePortal.slnx
   npm --prefix web ci && npm --prefix web run lint && npm --prefix web run lint:rules && npm --prefix web run build
   ```

   `web/.npmrc` disables dependency install scripts. If a new package genuinely needs one, discuss it in the pull
   request first.

## Branches and commits

- Branch from `main` as `feature/<short-description>`, `bugfix/<short-description>` or `docs/<short-description>`.
- Use [Conventional Commits](https://www.conventionalcommits.org/): `feat(disputes): add withdraw endpoint`,
  `fix(gateway): reject requests without a CSRF header`. The body explains why, not what.
- Keep commits small enough to review in one sitting.

## Pull requests

- Fill in the pull request template, including the test plan and review checklist.
- CI must be green: build, tests, lint and secret scan.
- Significant decisions get an ADR in `docs/adr`, or an update to an existing one.

## Engineering standards

- Write the test first for domain rules and for every security control. A control without a test does not count.
- Keep the synchronous request path lean. Side effects go through the outbox.
- Money is a `long` in minor units. Time comes from `TimeProvider`. Identifiers are UUIDv7.
- Do not add MediatR, AutoMapper, MassTransit, FluentAssertions or Moq. See ADR-0015.
- Never store full card numbers, secrets or real personal data. Seed data is fictional; cards are stored as last-4 only.
- The UI uses design tokens only. Never use the Capitec logo or wordmark, and keep the demo banner on every screen.
- Write documentation in plain South African English.
