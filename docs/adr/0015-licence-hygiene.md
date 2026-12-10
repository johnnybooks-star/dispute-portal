# ADR-0015: Exclude commercially licensed and untrusted packages

- **Status:** Accepted
- **Date:** 2026-12-10
- **Deciders:** John-Sebastian Mphuthi

## Context

Several popular .NET libraries changed their licensing recently:

- **FluentAssertions** moved to a commercial licence from version 8 (January 2025).
- **MassTransit** moved to a commercial licence from version 9 (2025).
- **MediatR** and **AutoMapper** moved to commercial licences in 2025.

**Moq** version 4.20 (August 2023) shipped a dependency that collected hashed developer email addresses during builds.
It was removed after public objection, but it damaged trust in the package.

In a bank, a surprise licence change is a cost and compliance risk, and a dependency that misbehaves at build time is a
supply-chain risk. Older free versions of these libraries remain available, but they are frozen and will not receive
fixes.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Buy licences | Keep familiar libraries | Cost and procurement for an assessment; licence terms can change again |
| Pin the last free versions | No code changes | Frozen dependencies with no security fixes |
| Replace them with simple code and permissively licensed libraries | No licence risk; code is explicit and easy to debug | Slightly more code to write |

## Decision

We do not use MediatR, AutoMapper, MassTransit, FluentAssertions or Moq, in any version, including their extension
packages. Instead:

| Instead of | We use |
|---|---|
| MediatR | Plain handler classes registered in dependency injection |
| AutoMapper | Explicit mapping methods |
| MassTransit | Confluent.Kafka (Apache 2.0) with our own transactional outbox and inbox |
| FluentAssertions | Shouldly (BSD) and xUnit assertions |
| Moq | NSubstitute (BSD), when test doubles are needed |

`LicenceHygieneTests` enforces this decision. It scans every project file, props file and NuGet lock file, so a banned
package fails the build even when it arrives as a dependency of another package. Dependabot pull requests run the same
test.

## Consequences

- Positive: no licence exposure, and request handling, mapping and messaging are plain code that is easy to read,
  step through and test.
- Negative: we write and maintain a little more code, mainly the outbox and inbox, which also gives us full control
  over delivery guarantees.

## What would change our mind

An organisation that already holds commercial licences and a support agreement for these libraries.
