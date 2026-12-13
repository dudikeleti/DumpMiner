# DumpMiner

DumpMiner turns a .NET memory dump into an explained diagnosis: what went wrong,
the evidence that shows it, and what to check next.

> [!IMPORTANT]
> **DumpMiner 2.0 is a pre-release.** The command-line tool, the MCP server and
> the desktop app work when built from source, but no release has been
> published yet, and the JSON formats may still change until version 1.0
> ([ADR 0015](docs/adr/0015-contract-1-0.md)).
> The previous WPF application (1.x) is preserved on the
> [`legacy/wpf`](https://github.com/dudikeleti/DumpMiner/tree/legacy/wpf) branch and the
> [`v1-wpf`](https://github.com/dudikeleti/DumpMiner/releases/tag/v1-wpf) tag.

## Why

A crash or memory dump usually holds the answer, but reading it takes debugger
expertise: knowing which SOS or WinDbg commands to run, in which order, and how to
interpret the output. Most tools show the data. Few say what it means, how sure
they are, or what was ruled out.

DumpMiner 2.0 is being rebuilt around that gap, for developers who rarely open a
dump as much as for those who do it every week.

## What 2.0 is designed to do

- **Explain, with evidence.** Deterministic analysis rules with stable IDs
  (`DM0001`, `DM0002`, ...) report findings with a severity, a confidence level and
  links to the evidence behind them: threads, stacks, objects, GC roots.
- **Show what was ruled out.** Checks that ran and found nothing are reported as
  clearly as findings, so a clean result is still informative.
- **Compare dumps.** Show what grew between two dumps and which references keep it
  alive.
- **Meet you where you work.** A command-line tool, an
  [MCP](https://modelcontextprotocol.io) server for AI assistants, and a desktop app.
- **Use AI as an optional layer.** Bring any model, local or hosted. Answers must
  cite evidence produced by the engine, and you can see exactly what was sent.
- **Cover the .NET estate.** .NET (Core) dumps from Windows, Linux and macOS, and
  .NET Framework dumps on Windows.

## Principles

- **Local-first.** Dumps contain secrets and personal data. DumpMiner never uploads
  them. AI integrations receive metadata only by default, with redaction, and a
  local model is the default.
- **Deterministic before generative.** Every finding comes from a rule that can be
  tested and reproduced. Models explain findings; they do not invent them.
- **Measured accuracy.** Rules and AI answers are evaluated against a corpus of
  generated dumps whose root cause is known, and the results are published.

## What you can use today

The command-line tool, `dumpminer`, runs without prompts, so scripts, CI jobs and
AI agents can call it as well as people. The
[command-line documentation](docs/cli.md) lists every command, option, exit
code and output format.

| Task | Commands |
|---|---|
| Diagnose a dump | `analyze` runs the [rules](docs/rules/README.md) and writes the verdict, the findings and their evidence as Markdown, JSON or SARIF. `rules` lists the rules. |
| Open a dump | `info` shows the dump's system and .NET runtimes and finds a matching DAC, on this machine or from a symbol server ([Opening dumps](docs/dump-access.md)). |
| Look inside | `threads` (every thread's stack, grouped), `locks` (who holds and who waits), `types` (live objects by type), `objects` (the objects of one type), `object` (one object's fields, elements or text), `roots` (why an object is alive), `modules` (list the modules, and write them back as files: [Extracting modules](docs/modules.md)). |
| Rerun a crash | `reproduce` runs the program's own frames of a dump's exception again in a sandbox (Linux), with the arguments and state the dump holds, and tells whether they throw it again, and whether a fixed build still does ([details](docs/cli.md#reproduce-dump)). |
| Find where memory goes | `memory` (the whole process, each byte counted once: [Memory composition](docs/memory.md)), `retained` (what keeps the heap alive, by root and owner: [details](docs/retained-report.md)), `whatif` (what removing some references would free: [details](docs/whatif-report.md)), `diff` (what grew between dumps of one process: [Comparing dumps](docs/diff.md)). |
| Use AI, optionally | `explain` has a language model, local by default, explain the report; statements the evidence does not support are shown as rejected ([details](docs/ai.md)). `investigate` lets a model investigate with DumpMiner's own tools and lowers a diagnosis their results do not hold ([details](docs/investigate.md)). `mcp` serves the same analysis to AI agents over the Model Context Protocol ([details](docs/mcp.md)). |
| Measure accuracy | `eval` and `eval-investigate` score the rules and a model's investigations on a labelled dump corpus. `schema` writes the JSON Schema of each output. |

The [desktop app](docs/desktop.md) is for Windows, macOS and Linux. Open a dump,
watch the rules run, and read the verdict; the words in it that cite evidence
open that evidence. A Memory tab shows where the process's memory goes and what keeps the
heap alive, a Compare tab finds what grows across dumps of one process, an
Expert view adds rule IDs, addresses, full stacks and the matching SOS commands,
and an optional Ask AI panel answers questions about the dump or the view on
screen, with each statement checked against what DumpMiner's tools read.

[AGENTS.md](AGENTS.md) tells AI agents how to diagnose a dump with DumpMiner and
how to work on this repository.

## Roadmap

| Phase | Scope | Status |
|---|---|---|
| P0 | Repository foundations, CI, generator for a labelled dump corpus | Done |
| P1 | Analysis engine, command-line tool, first rules | Done |
| P2 | MCP server, retained-size (dominator) analysis, dump comparison | Done |
| P3 | Investigation agent | In progress |
| P4 | Desktop app | In progress |
| P5 | Native code analysis, `.gcdump` support, WinDbg and LLDB extensions | Planned |

The [roadmap](docs/roadmap.md) has the detail for each phase, and the
[architecture decision records](docs/adr/README.md) explain the choices behind it.

## Building from source

Requirements: the .NET 11 SDK (the exact version is pinned in
[`global.json`](global.json)).

```shell
dotnet build
dotnet test
dotnet run --project src/DumpMiner.Cli -- analyze path/to/dump
```

To generate the labelled dump corpus used by the tests, see
[corpus/README.md](corpus/README.md). Building and running the desktop app, and
its installers, are described in [The desktop app](docs/desktop.md#building-and-running-the-app).

## Contributing

Contributions are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md) first.
**Never attach a memory dump to an issue or pull request:** see
[SECURITY.md](SECURITY.md) for why and for how to report vulnerabilities.

## License

DumpMiner 2.0 is licensed under the [Apache License 2.0](LICENSE).
Versions up to and including 1.x were released under the MIT License.
The DumpMiner name is covered by the [trademark policy](TRADEMARKS.md).
