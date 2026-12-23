# dumpminer

DumpMiner turns a .NET memory or crash dump into an explained diagnosis: what went
wrong, the evidence in the dump that shows it, and what to check next. Deadlocks,
blocked threads, leaks, crashes and more, each finding with the threads, stacks,
objects and GC roots behind it.

This package is DumpMiner's command-line tool, `dumpminer`, which also serves AI
agents over the [Model Context Protocol](https://modelcontextprotocol.io) (MCP).

<!-- mcp-name: io.github.dudikeleti/dumpminer -->

## Install

```shell
dotnet tool install --global dumpminer
```

Installing needs the .NET 10 SDK or later. The tool brings its own .NET runtime, so
it runs without one installed. It is built for Windows x64, Linux x64 with glibc
and macOS on Apple silicon. It does not run on Alpine or other Linux built on musl,
and does not install on other systems.

## Use

```shell
dumpminer --help
dumpminer analyze crash.dmp          # the verdict, the findings and their evidence, as Markdown
dumpminer analyze crash.dmp --json   # the same report as JSON, for programs
dumpminer mcp                        # serve AI agents over MCP on standard input and output
```

To let an AI assistant use DumpMiner, register `dumpminer mcp` as an MCP server.
In Claude Code:

```shell
claude mcp add --transport stdio dumpminer -- dumpminer mcp
```

On Windows the tool's command is a batch file, `dumpminer.cmd`, which clients
start through `cmd`: `claude mcp add --transport stdio dumpminer -- cmd /c dumpminer mcp`.

Without installing the tool, `dnx --verbosity quiet dumpminer --yes -- mcp`
downloads its latest release and starts the server; on Windows, put `cmd /c`
before it. `--verbosity quiet` keeps `dnx`'s own messages off the output the
server answers on.

## Documentation

- [DumpMiner on GitHub](https://github.com/dudikeleti/DumpMiner)
- [The command-line tool](https://github.com/dudikeleti/DumpMiner/blob/master/docs/cli.md): every command, option, exit code and output format
- [The MCP server](https://github.com/dudikeleti/DumpMiner/blob/master/docs/mcp.md): setting up clients, its options and tools
- [The analysis rules](https://github.com/dudikeleti/DumpMiner/blob/master/docs/rules/README.md)
- [Opening dumps](https://github.com/dudikeleti/DumpMiner/blob/master/docs/dump-access.md): how DumpMiner finds the runtime's DAC, which reads a dump

DumpMiner is licensed under the Apache License 2.0. The package carries the
license, and the notices of the .NET runtime and the libraries it ships, in
`LICENSE.txt`, `NOTICE.txt` and `THIRD-PARTY-NOTICES.txt` next to `dumpminer`.
