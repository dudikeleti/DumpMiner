# 0007. A deterministic rule engine is the source of every finding

- Status: Accepted
- Date: 2026-12-05

## Context

Users need to trust a diagnosis enough to act on it. A model that reads raw
debugger output can produce a plausible but wrong explanation, and the same dump
can yield different answers on different runs.

## Decision

- Findings come from deterministic rules with stable IDs (`DM0001`, `DM0002`, ...).
  The same dump and the same version always produce the same findings.
- Each finding has a severity and, separately, a confidence. It also has a role
  (cause, mechanism, symptom, contributing, separate, or informational) and
  causal links to related findings.
- Every finding cites evidence that can be shown on its own: a thread group, a
  stack, source code, an object path, a counter, a lock table or the GC state.
- Rules that ran and found nothing are reported as "ruled out", with their
  evidence.
- Threads with identical stacks are grouped. Retained memory is keyed by a stable
  root-path signature, so two dumps can be compared.
- The one-sentence verdict is generated from rule templates, not by a model.
- Cheap rules publish a first verdict before expensive analyses, such as the
  dominator tree, complete.
- Output formats: JSON, SARIF and Markdown.

## Consequences

- Each rule must be tested against labelled dumps (see 0010), and its accuracy
  is measured.
- The result format is a public contract; it is frozen before the MCP server and
  desktop app are built on it.
