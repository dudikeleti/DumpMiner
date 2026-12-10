# DumpMiner

DumpMiner turns a .NET memory dump into an explained diagnosis: what went wrong,
the evidence that shows it, and what to check next.

> [!IMPORTANT]
> **DumpMiner 2.0 is in early development and is not usable yet.**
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

## Roadmap

| Phase | Scope |
|---|---|
| P0 | Repository foundations, CI, generator for a labelled dump corpus |
| P1 | Analysis engine, command-line tool, first rules |
| P2 | MCP server, retained-size (dominator) analysis, dump comparison |
| P3 | Investigation agent |
| P4 | Desktop app |
| P5 | Native code analysis, `.gcdump` support, WinDbg and LLDB extensions |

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
[corpus/README.md](corpus/README.md).

`analyze` writes a report in Markdown, JSON or SARIF. The
[rule index](docs/rules/README.md) lists the checks it runs. The
[command-line documentation](docs/cli.md) lists every command, exit code and
output format.
`info` opens each .NET runtime in a dump with a matching DAC, from this machine or
downloaded from a symbol server and cached; see [Opening dumps](docs/dump-access.md).
`modules` lists the modules in a dump and writes them back as files; see
[Extracting modules](docs/modules.md).
`explain` has a language model, local by default, explain the report in plain
words; every statement must cite the report's evidence, and DumpMiner shows the
ones it does not support as rejected ([details](docs/ai.md)).
`investigate` lets a language model investigate a dump with DumpMiner's own
tools, then checks its conclusion against the results it cites and lowers a
diagnosis they do not hold; the rules' verdict stands ([details](docs/investigate.md)).
`mcp` serves the same analysis to AI agents such as Claude Code over the Model
Context Protocol, with paths and exception messages left out by default
([details](docs/mcp.md)). [AGENTS.md](AGENTS.md) tells agents how to diagnose a
dump with DumpMiner and how to work on this repository.

## Contributing

Contributions are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md) first.
**Never attach a memory dump to an issue or pull request:** see
[SECURITY.md](SECURITY.md) for why and for how to report vulnerabilities.

## License

DumpMiner 2.0 is licensed under the [Apache License 2.0](LICENSE).
Versions up to and including 1.x were released under the MIT License.
The DumpMiner name is covered by the [trademark policy](TRADEMARKS.md).
