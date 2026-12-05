# 0001. Rewrite DumpMiner 2.0 in this repository and preserve 1.x

- Status: Accepted
- Date: 2026-12-05

## Context

DumpMiner 1.x is a WPF application in which the analysis logic is coupled to the
user interface. That makes it Windows-only, hard to test, and impossible to use
from a command line, a CI pipeline or an AI assistant. The repository already has
users, stars and links pointing to it.

## Decision

DumpMiner 2.0 is a rewrite around a headless analysis engine, developed on
`master` in this repository. The last 1.x commit is preserved unchanged on the
`legacy/wpf` branch and the `v1-wpf` tag. No 1.x code is carried into 2.0.

## Consequences

- Existing links, stars and watchers keep pointing at the active project.
- `master` has no usable application until the 2.0 engine and command-line tool
  land. The README says so.
- 1.x receives no further development.
