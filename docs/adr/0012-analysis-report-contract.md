# 0012. The analysis report is a versioned JSON contract

- Status: Accepted; its versioning rules are superseded by
  [0015](0015-contract-1-0.md)
- Date: 2026-12-05

## Context

The command-line tool, the MCP server, the desktop app and a future WinDbg or
LLDB extension all show the results of the same engine. Automated agents may
become the main users, and they need a stable, machine-readable format rather
than text written for people. Decision 0007 lists what a finding must carry; it
does not say how the result is shaped or how it may change.

## Decision

- The engine produces one report type. Every front end reads it, and none of them
  has a private API to the engine.
- The report is published as a JSON Schema (draft 2020-12) in the repository. The
  schema is generated from the .NET contract types and their documentation, and
  a test fails when the published file and the types differ.
- `schemaVersion` is `MAJOR.MINOR`. Until the P2 freeze (1.0), minor versions may
  break compatibility and every change is listed in the format documentation.
  From 1.0, minor versions are additive only.
- Consumers ignore unknown properties and unknown enum values. Evidence kinds,
  subject kinds and problem names are open sets, and every evidence item has a
  title that can be shown when its kind is unknown.
- Findings carry machine-readable subjects (threads, types, methods, objects,
  fields, modules) and message arguments linked to evidence, so accuracy can be
  measured and every noun in a sentence can open its evidence.
- Every selected rule reports an outcome, including `ruled-out`,
  `not-applicable`, `failed`, `skipped` and `cancelled`, so the absence of a
  finding is never silent.
- The verdict is built from the findings by fixed templates. It says
  `inconclusive` unless a cause is proven with high confidence.

## Consequences

- Agents can validate the output and rely on its shape without parsing prose.
- Adding a rule or an evidence kind does not break existing consumers.
- Changing the contract types requires regenerating the schema in the same pull
  request, which makes contract changes visible in review.
- Until 1.0, consumers must pin a schema version.
- The .NET contract types read only reports of their own version, because they
  reject enum values they do not know. A consumer that must accept newer reports
  reads the JSON directly and follows the rules above.
