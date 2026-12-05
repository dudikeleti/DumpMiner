# 0002. Apache License 2.0, with a Developer Certificate of Origin

- Status: Accepted
- Date: 2026-12-05

## Context

1.x was released under the MIT License. 2.0 is new code. The license should give
contributors and users clear terms, including an explicit patent grant, and
should not restrict commercial use. Every dependency in use (ClrMD, the .NET
diagnostics libraries, System.CommandLine, the Azure SDK packages that ClrMD
depends on) is MIT-licensed, which is compatible with Apache-2.0.

## Decision

- 2.0 is licensed under the Apache License 2.0, with `NOTICE`,
  `THIRD-PARTY-NOTICES.md` and a trademark policy (`TRADEMARKS.md`).
- Contributions are accepted under the Developer Certificate of Origin
  (`Signed-off-by` on every commit) rather than a contributor license agreement.
- A CI check enforces the sign-off on pull requests from contributors other than
  the maintainer.
- AI tools may help write a contribution, but the human contributor signs off;
  an AI tool never adds `Signed-off-by` on someone's behalf.

## Consequences

- Each dependency change must update `THIRD-PARTY-NOTICES.md`.
- Contributors need no paperwork beyond `git commit -s`.
