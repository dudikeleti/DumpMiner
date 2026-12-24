# DumpMiner documentation

- [Practise on a dump](practice.md): a crash to take apart, from the question to the
  answers, with a dump that comes with each release.
- [Command-line tool](cli.md): commands, output formats, exit codes and errors.
- [The analysis report](analysis-report.md): the JSON format every DumpMiner front
  end reads, its versioning rules and the meaning of each field.
- [Analysis rules](rules/README.md): what each rule detects and when it can be wrong.
- [Comparing dumps](diff.md): `dumpminer diff`, what counts as growth, the diff
  report and its limits.
- [Opening dumps](dump-access.md): how DumpMiner finds the DAC for a dump, the
  symbol server and cache options, offline use, and error codes.
- [Memory composition](memory.md): where a dumped process's memory goes, each
  byte counted once, and what each kind of dump can tell.
- [Retained size and owners](retained-report.md): `dumpminer retained`, what
  keeps the heap alive by root and by owner, and the owner signatures that
  compare dumps.
- [What if](whatif-report.md): `dumpminer whatif`, what the garbage collector
  would free if some references were gone, to check a fix before making it.
- [Heap queries](heap-queries.md): finding and counting objects by the values of
  their fields, the queries that come with DumpMiner, and the format of your own.
- [Extracting modules](modules.md): listing a dump's modules and writing them
  back as files, where the bytes come from, and what can be missing.
- [Explanations by a language model](ai.md): `dumpminer explain`, the supported
  model providers, what is sent to a model and how its statements are checked.
- [Investigations by a language model](investigate.md): `dumpminer investigate`,
  how a model calls DumpMiner's tools to test hypotheses, how its conclusion is
  checked and lowered, and what is sent.
- [Serving AI agents over MCP](mcp.md): `dumpminer mcp`, setting it up in an AI
  client, its tools, results and privacy settings.
- [The engine protocol](engine.md): how a host runs one engine process per dump
  and talks to it, for front ends such as the MCP server and the desktop app.
- [The desktop app](desktop.md): its processes, and the protocol between its page
  and `dumpminer host`.
- [Troubleshooting](troubleshooting.md): when the app does not start, a dump does
  not open, or the host ends; where the app's log is, and what to put in a report.
- [Privacy](privacy.md): when DumpMiner uses the network and what it sends, and
  what it keeps on this machine.
- [Roadmap](roadmap.md): the phases DumpMiner 2.0 was built in, and what comes next.
- [Architecture decision records](adr/README.md): the significant decisions behind
  DumpMiner 2.0, with their context and consequences.
