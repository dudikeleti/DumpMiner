# 0014. A rule rules out a problem only when the dump holds what it reads

- Status: Accepted
- Date: 2026-12-05
- Refines: [0007](0007-deterministic-rule-engine.md), which reports a rule that
  ran and found nothing as ruled out, and the rule outcomes of
  [0012](0012-analysis-report-contract.md)

## Context

A dump can open without error and still lack most of the managed heap. A mini
dump of a Linux process listed every heap segment, but held 2 of its 21,092
object pages; a Windows mini dump listed no segments at all. Rules that found
nothing in such dumps reported their problems as ruled out, and the report read
like the one for a full dump of the same process: a silent false negative.

A dump can also lack a little of the heap. macOS dumps leave out pages that were
never written, such as the unused end of a large byte array, so a full macOS heap
dump of a corpus scenario held 98.5% of the heap's object bytes. Every object and
every reference were still readable.

A thread's in-flight exception is not at risk: the runtime writes it even into
mini and triage dumps. On Linux mini and triage dumps of every corpus scenario,
on .NET 10 and 11, the exception rule gave the same result as on the full dump.

## Decision

- When a runtime opens, DumpMiner measures what the dump holds of its heap: the
  share of object bytes (`managedHeapCoverage`) and whether a heap walk sees
  every object and reference (`managedHeapWalkable`).
- Every rule declares what it must read before it can rule its problem out:
  nothing beyond thread stacks and in-flight exceptions, the objects and
  references, or also the contents of strings and arrays of values. Objects and references need a walkable heap;
  contents need the whole heap.
- When the dump lacks it, the runner reports a rule that found nothing as
  `inconclusive`, with a machine-readable reason, and never as `ruled-out`. The
  report is then `partial`, and the verdict says what is missing and, when a new
  dump can help, how to capture one.
- A rule still reports what it finds in part of the heap, except findings that
  rest on counts or sizes, which part of the heap would distort.
- There is no threshold to tune: the conditions are exact.

## Consequences

- A report never claims a problem is absent because the data to see it was
  missing.
- Mini and triage dumps give `partial` reports and exit code 1 when a rule that
  reads the heap finds nothing. Rules that read only stacks and in-flight
  exceptions still rule their problems out there.
- Measuring costs time when the runtime opens: about a millisecond for a 4.4 GB
  heap where the dump lists the memory it holds, and a read of every heap page
  where it does not.
- A rule author must choose the heap access of every rule; the type requires it.
