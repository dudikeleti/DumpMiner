# Command-line tool

`dumpminer` analyses a dump and writes the result for people (Markdown) or for
programs (JSON, SARIF). Every command runs without prompts, so scripts, CI jobs
and AI agents can call it directly.

```shell
dumpminer analyze crash.dmp                 # Markdown report on standard output
dumpminer analyze crash.dmp --json          # the analysis report as JSON
dumpminer analyze crash.dmp --format sarif --output crash.sarif
dumpminer explain crash.dmp                 # a language model explains the report
dumpminer rules --json                      # the rules this version runs
dumpminer schema                            # the JSON Schema of the report
dumpminer eval artifacts/corpus             # precision and recall of the rules on a labelled corpus
dumpminer mcp                               # serve AI agents over the Model Context Protocol
```

## Commands

### `analyze <dump>`

Runs the analysis rules on the dump and writes the report: the verdict, each
finding with its evidence, and the outcome of every rule, including the
problems it ruled out.

| Option | Meaning |
|---|---|
| `--format markdown\|json\|sarif` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json`. |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. The file cannot be the dump or the DAC. |
| `--rule <id>` | Run only this rule. Repeat the option to run several: `--rule DM0001 --rule DM0002`. Default: all rules. |
| `--max-cost stacks\|heap` | `stacks` runs only the rules that read thread stacks, which is fast on any dump; `heap` (default) also runs the rules that walk the heap. |
| `--dac <file>` | The DAC library to use instead of searching for one. |
| `--no-verify-dac-signature` | Do not check the DAC signature on Windows. Use it only for dumps from a trusted source. |
| `--symbol-server <url>`, `--symbol-cache <dir>`, `--offline` | Where to download the DAC from and keep it; see [Opening dumps](dump-access.md). |

The JSON report is described in [The analysis report](analysis-report.md). The
SARIF report follows SARIF 2.1.0: findings are `fail` results; ruled-out,
not-applicable and inconclusive rules are `pass`, `notApplicable` and `open`
results; and rules that failed, were skipped or were cancelled are tool
notifications. The role, confidence, subjects and `notChecked` of a finding
are in its `properties`, and so is the `reasonCode` of a rule that was skipped
or inconclusive.

Ctrl+C cancels the analysis. The report is still written: the rules that did not
finish are marked `cancelled`, and the exit code is 1. If the dump is still being
opened, there is no report yet, and the command ends with the error `cancelled`.
A second Ctrl+C ends the process at once.

A badly damaged dump can crash the process inside the .NET runtime's data access
library (DAC), which DumpMiner cannot catch. The exit code is then the operating
system's code for a crash, and nothing is written to standard output.

Reports contain absolute paths on the machine that ran the analysis (the dump,
the runtime module, the DAC), which can include a user name. Review a report
before you attach it to an issue or share it.

### `explain <dump or report>`

Asks a language model, on this machine by default, to explain a dump's analysis
or a report written by `analyze --json`. Every statement must cite the report's
evidence; statements the evidence does not support are shown as rejected.
Exception messages and file paths are not sent unless asked for, and
`--dry-run` shows exactly what would be. A dump is opened with the same DAC and
symbol options as `analyze`. [Explanations by a language model](ai.md) describes
the options, the providers, what is sent and how statements are checked.

### `info <dump>`

Shows the dump's operating system and architecture and the .NET runtimes in it,
and opens each runtime with a matching DAC, from this machine or a symbol server.
It takes the same DAC and symbol options as `analyze`. When a runtime cannot be
opened, `errorCode` says why; the codes are listed in
[Opening dumps](dump-access.md#errors). `--json` writes the same data as the
`dump` property of the analysis report
([`dump-info.schema.json`](../schemas/0.2/dump-info.schema.json)).

`managedHeapCoverage` is the share of the managed heap's objects that the dump
holds, from 0 to 1. A dump written without the heap (for example a crash dump of
type Normal) still lists every heap segment, so `managedHeapBytes` looks normal;
only a coverage of 1 means the dump holds every object byte.
`managedHeapWalkable` says whether a heap walk still sees every object and
reference: macOS leaves memory a process never touched out of its dumps, such
as the unused end of a large array. That memory reads as zeros, so it costs
coverage but no object or reference. A
dump written in the middle of a garbage collection is never walkable, even when
it holds every byte, because the collector can leave objects in a state a walk
cannot step over.

### `modules <dump>`

Lists the PE modules in the dump. `--extract <folder>` writes them as files into
a new or empty folder, `--name <text>` keeps only modules whose file name
contains the text (repeat it for several), and `--json` writes the result
([`module-report.schema.json`](../schemas/0.2/module-report.schema.json)). It takes
the same DAC and symbol options as `analyze`. The exit code is 1 when a runtime
could not be opened or a module could not be extracted complete. See
[Extracting modules](modules.md).

### `mcp`

Serves DumpMiner to AI agents over the Model Context Protocol on standard input
and output, until the input ends. Each open dump is analysed in its own engine
process, so a dump that crashes the runtime's DAC does not stop the server, and a
call that runs past `--call-time-limit` (600 seconds by default) is stopped. Paths
and exception messages are left out of results unless
`--include-paths` or `--include-exception-messages` is given. See
[Serving AI agents over MCP](mcp.md) for the setup, the tools and the options.

### `rules`

Lists the rules of this version. `--json` writes them with their descriptions
and message templates ([`rule-catalog.schema.json`](../schemas/0.2/rule-catalog.schema.json)).

### `eval <corpus>`

Measures the accuracy of the rules on a labelled dump corpus, such as the one the
[corpus generator](../corpus/README.md) writes. Each case is analysed as `analyze`
would, and its findings are compared with the case's labels:

- A finding that matches an expected label is a true positive. Another finding of
  the same rule that matches the same label is a duplicate, counted neither way.
- A finding that matches a tolerated label is correct but not required.
- Any other finding is a false positive, including one with the right problem but
  the wrong subjects.
- An expected label that no rule found is a false negative. If the rule for that
  problem reported it as ruled out, it is also counted as ruled out wrongly: a
  confident wrong answer.
- A tolerated label is still true, so a rule's recall also counts the tolerated
  labels of its own problem: one the rule did not report is a miss for that rule
  (and ruled out wrongly if the rule ruled its problem out). Recall per problem
  and for all rules counts expected labels only, so a problem that is only ever
  tolerated has no recall there.
- A rule that does not repeat what an earlier rule's finding already reports
  cites that finding in its `findingIds`. A label of the rule's problem whose
  subjects the cited finding names counts as found by the rule.
- A rule that could not decide because the dump lacks data it reads, such as the
  heap, is not scored on that case; the report counts such cases per rule as
  inconclusive.

The report gives precision and recall, with their 95% Wilson intervals, for all
rules together, for each rule, for each rule on each OS and runtime, and for each
problem category; it lists every false positive and missed finding by case, and
the analysis time per dump. A problem that has expected findings but no rule yet
has a recall of 0%, so the overall recall is the share of the corpus's ground
truth that DumpMiner finds today.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`evaluation-report.schema.json`](../schemas/0.2/evaluation-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--markdown-output <file>` | Also write the Markdown report to a file, for example for a CI job summary. |
| `--rule <id>` | Run only this rule; repeat the option to run several. The other rules count as not applicable. |
| `--max-cost stacks\|heap` | As for `analyze`. |
| `--no-verify-dac-signature` | As for `analyze`. |

Output files cannot be in a case folder, which holds only the inputs. Progress,
one line per case, goes to standard error. The exit code is 0 when every case was
analysed completely, whatever the accuracy, and 1 when a case could not be
analysed or only partly; each case's `status` and `error` say which. The `timing`
section differs from run to run; ignore it when comparing reports.

The JSON report's `schemaVersion` follows the rules of the
[analysis report](analysis-report.md#versioning). Version 0.2 counts the tolerated
labels of a rule's problem in that rule's recall.

CI runs `eval` on the corpus it generates on each OS, adds the Markdown report to
the job summary, and uploads both reports as the `rule-accuracy-<os>` artifact.

### `schema [<name>]`

Writes the JSON Schema of one of DumpMiner's JSON outputs, for the version that
is installed: `analysis-report` (the default), `rule-catalog`, `dump-info`,
`error-report`, `module-report`, `explanation`, `evaluation-report`, or the result
of an [MCP tool](mcp.md#tools): `mcp-opened-dump`, `mcp-closed-dump`,
`mcp-analysis-overview`, `mcp-finding-detail`, `mcp-evidence-list`,
`mcp-module-list`.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The command ran and its result is complete. Findings do not change the exit code. |
| 1 | The result is incomplete: a runtime in the dump could not be opened, a rule failed, a rule could not decide because the dump lacks part of the heap, a module could not be extracted complete, the command was cancelled, or the model could not explain the report. The report or output (status `partial` or `failed` for an analysis) says which. For `eval`, a case was not analysed completely. |
| 2 | The command could not run: invalid arguments, a missing setting, or a dump, report, DAC, corpus or output file that cannot be used. |
| 3 | DumpMiner failed unexpectedly. This is a bug: please [report it](https://github.com/dudikeleti/DumpMiner/issues). |

## Errors

Error messages go to standard error, and nothing else goes to standard output.
When the output format is JSON or SARIF (`--json`, `--format json`,
`--format sarif`),
an error is also written to standard output as JSON
([`error-report.schema.json`](../schemas/0.2/error-report.schema.json)), so a
program that expects JSON always gets it:

```json
{
  "schemaVersion": "0.2",
  "error": {
    "code": "unknown-rule",
    "message": "There is no rule DM0999.",
    "hint": "Run dumpminer rules to list the rules."
  }
}
```

| `code` | Meaning |
|---|---|
| `invalid-arguments` | An unknown option, a missing argument or a malformed value. |
| `dump-not-found` | The dump file does not exist. |
| `dump-unreadable` | The file is not a dump, or it is damaged or cannot be opened. |
| `dac-not-found` | The file given with `--dac` does not exist. |
| `unknown-rule` | A rule given with `--rule` does not exist in this version. |
| `corpus-not-found` | The corpus folder given to `eval` does not exist. |
| `corpus-invalid` | The corpus folder has no `labels.json`, or one cannot be read. |
| `output-not-writable` | An output file cannot be written, or it would overwrite an input, such as the dump, the DAC, or a file in a corpus case folder; or the folder given with `--extract` is not empty or cannot be written. |
| `report-unreadable` | The input of `explain` is JSON but not an analysis report of this version. |
| `ai-not-configured` | `explain` has no model to use, or its API key is missing. |
| `ai-unavailable`, `ai-model-not-found`, `ai-request-failed`, `ai-answer-unusable` | The model could not explain the report. These are written in the explanation's `error`, with exit code 1; see [Explanations by a language model](ai.md#exit-codes-and-errors). |
| `cancelled` | The command was cancelled before it had a result. Exit code 1. |
| `internal-error` | DumpMiner failed unexpectedly. Exit code 3. |
| `unknown-handle`, `unknown-item`, `engine-crashed` | Only in the results of the MCP server; see [Serving AI agents over MCP](mcp.md#results). |

New codes may be added; treat an unknown code as a generic failure.
