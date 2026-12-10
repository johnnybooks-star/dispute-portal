# ADR-0002: .NET 10 LTS and React 19 with TypeScript

- **Status:** Accepted
- **Date:** 2026-12-10
- **Deciders:** John-Sebastian Mphuthi

## Context

The job specification asks for C# and .NET, and React, Angular or Vue with TypeScript. As of December 2026:

- .NET 8 and .NET 9 reached end of support on 10 November 2026 and no longer receive security patches.
- .NET 10 is the current long-term support (LTS) release, supported until 14 November 2028.
- .NET 11 was released in November 2026 as a standard-term support (STS) release.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| .NET 10 LTS | Supported until November 2028; the release enterprises standardise on; mature library support | None significant |
| .NET 11 STS | Newest runtime and language features | One month old; library support still catching up; not the release banks typically run |
| .NET 8 | Familiar | Out of support, so no security patches |
| React | In the job specification and on my CV; large ecosystem | Needs deliberate choices for state and forms |
| Angular | Batteries included | Heavier; not recent on my CV |

## Decision

**Back end:** .NET 10, with the SDK pinned in `global.json` (10.0.405, allowed to roll forward to newer patches only).

**Front end:** React 19, TypeScript 7 in strict mode and Vite 8, on Node.js 22 LTS (exact version in `.nvmrc`).

**Tooling:**

- Tests use xUnit v3 on Microsoft.Testing.Platform, with Shouldly for assertions. The .NET 10 SDK no longer runs
  xUnit v3 through the older VSTest runner.
- Front-end linting uses oxlint rather than ESLint. It covers the rules we need, including bans on
  `dangerouslySetInnerHTML` and `eval`, and runs much faster.

**Build settings** (in `Directory.Build.props` and `Directory.Packages.props`):

- Warnings are treated as errors, and the recommended .NET analyser rules and `.editorconfig` style rules are
  enforced during the build. The analyser rule set is pinned to .NET 10, so a newer SDK cannot fail an unchanged commit.
- Central package management with transitive pinning gives the whole solution one version of every package.
- Lock files are committed and CI restores in locked mode, so CI builds exactly the dependencies that were reviewed.
- NuGet audit checks direct and transitive packages for known vulnerabilities on every restore, and `nuget.config`
  restricts restores to nuget.org.
- On the front end, `npm audit` runs in CI and `web/.npmrc` disables dependency install scripts.

## Consequences

- Positive: a supported runtime for the life of the project, and builds that are reproducible on any machine.
- Negative: TypeScript 7 is a new native compiler, and some tools that call the TypeScript compiler API may lag behind.
  If that happens, those tools can run against their own TypeScript 6 dependency.
- Follow-up: plan the move to .NET 12 LTS before .NET 10 support ends in November 2028.

## What would change our mind

A required library without .NET 10 support, or a team standard on Angular for front ends.
