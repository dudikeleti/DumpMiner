# 0015. Version 1.0 of the JSON contract, and how it may change

- Status: Accepted
- Date: 2026-12-08
- Supersedes: the versioning rules of
  [0012](0012-analysis-report-contract.md): its third and fourth decisions and
  its last two consequences

## Context

Decision 0012 made the analysis report a versioned JSON contract and promised a
freeze at 1.0, after which minor versions only add. It did not say how a reader
of one version reads another. Its rule that consumers ignore unknown enum values
also had an exception: the .NET contract types rejected unknown values, so they
read only their own version.

Readers that must handle other versions are arriving: agents keep reports from
earlier runs, an MCP client is built against one version while the server it
calls may be another, and the desktop app will open files that a newer or older
command-line tool wrote. Three gaps showed up while preparing 1.0:

- Some enums grow (reason codes, subject kinds) and some must not (severity,
  verdict kind), and nothing marked which is which.
- A reader built for a later minor version fails on an older document that lacks
  a property the later version added. System.Text.Json enforces C# `required`
  members when it reads, so a 1.1 type with a new `required` property cannot read
  a 1.0 report.
- Nothing stopped a published schema file from being regenerated after its
  release.

Decision 0012 tied 1.0 to the end of P2. But no one outside the project reads
these documents yet, and the desktop app, which comes after P2, is the front end
most likely to show what the format still lacks. Declaring 1.0 now would bind
the format for nothing.

## Decision

- **When.** The rules below are in force now, and the mechanisms are in place:
  the open enums, the tolerant reading, the frozen-schema test and the golden
  documents. Version 1.0 is declared with DumpMiner's first public release, not
  at the end of P2. Until then the documents stay at 0.x, where a minor version
  may still break compatibility, and each break is listed in the format
  documentation.
- **Scope.** Every document that shares the analysis report's `schemaVersion`
  moves to 1.0 together: the analysis report, rule catalog, dump information, error report,
  module report and explanation, and the documents P2 adds: the diff, retained,
  what-if and memory reports and the MCP tools' results. The evaluation report
  measures DumpMiner's own accuracy on its corpus, keeps its own version, and is
  not covered.
- **Minor versions only add.** Within a major version, a new version may add
  properties, values of open enums, evidence kinds, rules and problem names. It
  never removes or renames a property, changes its type or meaning, makes a
  property nullable, or adds a value to a closed enum. Any of those needs a new
  major version.
- **Open and closed enums.** An enum is open when new values may come in a minor
  version. Its schema marks it with `"x-dumpminer-open": true`, and its .NET type
  has an `Unknown` member that reading maps unknown values to and that is never
  written. A closed enum, such as severity, confidence, role, outcome or verdict
  kind, changes only in a new major version, because a consumer has to handle each
  value.
- **Properties added in a minor version are nullable and not `required` in .NET.**
  DumpMiner always writes them, so the schema of the new version lists them as
  required. A reader of the new version reads an older document, which lacks
  them, as null. Their documentation says what null means.
- **Reading.** `AnalysisJsonContext.Default` reads and writes the version the
  library was built with and rejects anything it does not know.
  `AnalysisJsonContext.Tolerant`, and `TolerantJson.For` for other serializer
  contexts, read every version of the same major: unknown properties are skipped,
  an unknown value of an open enum becomes `Unknown`, and evidence of an unknown
  kind becomes `UnknownEvidence` with its kind and title. A reader checks
  `schemaVersion` and refuses a document of another major version.
- **Text is not contract.** Sentences, titles, notes, descriptions and message
  templates may change in any version. Programs use the codes, kinds, IDs,
  subjects and evidence links. A rule ID and a problem name keep their meaning
  forever.
- **Released schemas never change.** Each version of each schema is published
  once, as `schemas/<version>/<name>.schema.json` with that file's URL as its
  `$id`. `schemas/SHA256SUMS` lists the files of every released version, and a
  test fails when one of them changes. `tests/golden/<version>/` keeps
  documents of each version, named after their schemas: the analysis report and
  each MCP tool result. Every document of the current major version must read
  with the tolerant options, and CI validates each one against the schema of its
  own version.
- **Releasing a version.** The release commit appends the hashes of
  `schemas/<version>/` to `schemas/SHA256SUMS`. After that, a change to any of
  these schemas fails the test until `schemaVersion` moves to the next minor or
  major version. The new version then gets its own schema folder and golden
  documents.

## Consequences

- An agent or viewer can read every report of a major version, older or newer,
  with the .NET types or with the published rules. Only a new major version
  breaks it.
- The golden documents catch a property that a minor version made `required`
  the first time 1.1 has to read a 1.0 document. No reviewer has to remember the
  rule.
- A value known since 1.0 is never null because of age, but a value added later
  is null in older reports. Consumers handle null for those properties, even
  where a new report always has a value.
- A consumer can handle every value of a closed enum, at the cost of a major
  version for a change such as a new severity.
- Wording can improve without a version change. Viewers split a finding's text by
  the template the finding names, and never by a template they kept from another
  version.
- Until the first public release, minor versions may still break compatibility,
  and each break is listed in the format documentation. The desktop app can
  still change the format; agents and scripts written before 1.0 pin a version.
- Practising the rules before 1.0 makes 1.0 a matter of releasing: the release
  commit lists the schema hashes, and nothing else has to change.
