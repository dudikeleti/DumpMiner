# 0010. A generated, labelled dump corpus is the basis for testing and accuracy

- Status: Accepted
- Date: 2026-12-05

## Context

Rules and AI answers need dumps whose correct diagnosis is known. Real-world
dumps cannot be shared (see 0003), and hand-collected ones do not cover each
runtime, OS and failure mode systematically.

## Decision

- DumpMiner generates its own corpus: small programs that reproduce one known
  problem each, dumped on every supported runtime, with a `labels.json` that
  states the ground truth.
- Every label is checked against the dump it describes, in CI, before any rule
  is measured against it.
- Control cases with no problem are part of the corpus, so false positives are
  measured too.
- Dumps are generated on demand and never committed.

## Consequences

- Each new rule comes with at least one corpus scenario.
- Runtime changes surface early. For example, on .NET 11 a `lock` deadlock no
  longer appears in sync blocks, which the corpus checks exposed.
