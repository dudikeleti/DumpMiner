# The analysis report

Every DumpMiner front end reads the same report: the command-line tool's JSON
output, the in-process .NET API, and later the MCP server and the desktop app.
It is a public contract, published as a JSON Schema in
[`schemas/analysis-report.schema.json`](../schemas/analysis-report.schema.json).
The schema is generated from the .NET types in `src/DumpMiner.Core/Analysis` and
their documentation, and a test fails if the two drift apart.

## Versioning

`schemaVersion` is `MAJOR.MINOR`. Until 1.0, which comes with the P2 contract
freeze, a minor version may make breaking changes; each one is listed at the end
of this page. From 1.0 on, a minor version only adds properties and enum values,
and a breaking change needs a new major version.

A consumer must:

- ignore properties it does not know;
- treat an enum value it does not know as opaque, in particular new evidence
  kinds, subject kinds and lock kinds;
- treat `problem` as an open set of names.

The .NET types in `DumpMiner.Core`, read with `AnalysisJsonContext`, accept
only reports of the version they were built with: they reject enum values they
do not know. A program that must read reports from other versions should read
the JSON directly and follow the rules above.

## Conventions

- Property names are camelCase. Enum values are kebab-case strings, never numbers.
- Every property is always present. A property with no value is `null`.
- Addresses are strings: lowercase hexadecimal with a `0x` prefix and no padding,
  such as `0x7f3a2b10`. JSON numbers cannot hold every 64-bit address exactly.
- Durations are in milliseconds.
- Output is bounded: a stack keeps at most its 256 innermost frames, and
  `frameCount` gives its depth. Reading stops at 4096 frames, as in runaway
  recursion or a corrupt stack; `frameCountIsLowerBound` is then `true`.
- Methods are named `Namespace.Type.Method`, without a signature.
- The same dump analysed by the same build on the same machine gives the same
  report, except for `timing`, and for where the DAC and missing module images came
  from (`dac.source`, `dacNotes`, `symbolNotes`), which depends on what the symbol
  cache held.
- Paths in `dump` are absolute paths on the machine that ran the analysis, which
  can include a user name. Review a report before you share it.
- A process can contain more than one .NET runtime. The rules analyse the first
  one, in the order of `dump.runtimes`, that could be opened.

## Structure

| Property | Content |
|---|---|
| `schemaVersion` | The version of this format. |
| `tool` | Name and version of the tool that wrote the report. |
| `dump` | The dump's operating system, architecture and .NET runtimes, as `dumpminer info --json` shows them. |
| `status` | `complete`; `partial` when a rule failed or was cancelled, or a runtime in the dump could not be opened; `failed` when nothing could be analysed. |
| `verdict` | The conclusion in one or two sentences, and the findings it rests on. |
| `findings` | What the rules found, in the order the rules ran. |
| `links` | Cause-and-effect links between findings. |
| `evidence` | The evidence that findings cite, keyed by ID (`E1`, `E2`, ...). |
| `rules` | One entry per selected rule, with its outcome, including the problems it ruled out. |
| `timing` | Time to open the dump, to the first finding, to the first verdict, in total, and per rule (`ruleMs`, keyed by rule ID, for the rules that ran). |

## Findings

A finding is one problem or fact, reported by one rule (`ruleId`, such as
`DM0001`). Rule IDs are stable: a published ID always means the same check.
`problem` names the kind of problem (`deadlock`, `memory-growth`, ...); each
rule detects exactly one kind.

Three independent scales describe a finding:

| Scale | Values | Meaning |
|---|---|---|
| `role` | `cause`, `mechanism`, `symptom`, `contributing`, `separate`, `info` | The part the finding plays in the failure. |
| `severity` | `critical`, `high`, `medium`, `low`, `info` | How much harm the problem does. |
| `confidence` | `high`, `medium`, `low` | How strongly the evidence supports it. `high` means the evidence proves it, such as a cycle in the lock wait-for graph. `medium` means strong indicators with at least one alternative not excluded. `low` is a heuristic match. |

`message.text` is the finding as a sentence, rendered from the rule's template.
`message.arguments` are the values inserted into the template, each with the
evidence that shows it, so a viewer can make every noun in the sentence open its
evidence.

`subjects` name what the finding is about in a form a program can compare:

| Kind | `id` |
|---|---|
| `thread` | Managed thread ID, such as `4` |
| `type` | Full type name |
| `method` | `Namespace.Type.Method`; an async method or iterator by the name it was written with, such as `Shop.Notifier.OnShipped`, not the `Shop.Notifier+<OnShipped>d__0.MoveNext` that stacks show |
| `object` | Object address |
| `field` | `Namespace.Type.Field` |
| `module` | Module file name |

`links` connect findings: `{ "from": "F2", "to": "F1", "relation": "causes" }`
means F2 causes F1. `contributes-to` means it makes F1 worse or more likely.

## Evidence

Evidence is data from the dump that a viewer can render on its own. Every item
has a `kind` and a one-line `title`; a consumer that does not know a kind shows
the title.

| Kind | Content |
|---|---|
| `thread-group` | Threads with identical stacks, the stack, and a `stackSignature` that is the same for the same stack in another dump of the same code. A single thread's stack is a group of one. |
| `exception` | A managed exception, its stack, inner exceptions, and the thread it was thrown on. |
| `lock-table` | Locks, their owners and their waiters. `sync-block` is a monitor on .NET 10 and earlier; `threading-lock` is a `System.Threading.Lock`, which also backs `Monitor` from .NET 11. |
| `object-path` | A chain of references from a GC root to an object, and a `signature` of that chain without addresses, used to compare dumps. |
| `counter` | One measured value with a unit (`count`, `bytes`, `milliseconds`, `percent`). |
| `gc-state` | Server or workstation GC, the number of heaps, and the size of each generation. |
| `crash` | What the dump file records about the crash it was written for: the OS thread, and the signal of an ELF core or the exception code of a minidump. |

## Rule outcomes

Every selected rule appears in `rules`, whether or not it found anything. A
problem that was looked for and not found is a result, not an absence. Rules
the caller did not select, such as with `--rule`, are left out.

| `outcome` | Meaning |
|---|---|
| `found` | The rule found its problem; `findingIds` lists the findings. |
| `ruled-out` | The rule looked and showed that the problem is not there; `message` says why, and `evidenceIds` and `subjects` show what was examined. |
| `not-applicable` | The rule cannot run on this dump, for example because the dump has no heap. |
| `failed` | The rule threw an error. Its problem is neither confirmed nor ruled out. |
| `skipped` | The rule was not run: its cost is above the limit the caller set, or no runtime in the dump could be opened. |
| `cancelled` | The analysis stopped before the rule finished. |

Rules that only read thread stacks (cost `stacks`) run before rules that walk
the heap (cost `heap`), so a first verdict is available early. `timing.firstVerdictMs`
records when.

## Verdict

The verdict is built from the findings by fixed templates, never by a model.

| `kind` | When |
|---|---|
| `diagnosed` | A finding with role `cause` has high confidence. |
| `inconclusive` | There are findings, but no cause with high confidence. The text names the best candidate. |
| `no-findings` | No rule found its problem. This is not a clean bill of health: the text says what was ruled out and what was not checked. |
| `not-analyzed` | Nothing could be analysed, for example because no .NET runtime in the dump could be opened. |

## Other JSON documents

Three smaller documents share the report's `schemaVersion` and conventions:

- the rule catalog, written by `dumpminer rules --json`
  ([`rule-catalog.schema.json`](../schemas/rule-catalog.schema.json));
- the dump information, written by `dumpminer info --json`
  ([`dump-info.schema.json`](../schemas/dump-info.schema.json));
- the error report, written instead of JSON output when a command cannot run
  ([`error-report.schema.json`](../schemas/error-report.schema.json)).

`dumpminer schema <name>` writes any of the four schemas for the installed
version. In .NET, `PublishedSchema` opens them.

## Changes

### 0.2

- Evidence kind `crash`.

### 0.1

First version.
