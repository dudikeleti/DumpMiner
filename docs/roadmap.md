# Roadmap

DumpMiner 2.0 is built in phases. Each phase ends with something usable and
tested.

| Phase | Scope | Status |
|---|---|---|
| P0 | Repository foundations, CI on Linux, Windows and macOS, labelled dump corpus generator | Done |
| P1 | Analysis engine, command-line tool, first rules, AI integration interface | Done |
| P2 | MCP server, retained-size (dominator) analysis, dump comparison; versioning rules for the result format (1.0 comes with the first public release) | In progress |
| P3 | Investigation agent: `dumpminer investigate`, and its accuracy measured on the corpus | In progress |
| P4 | Desktop app (built alongside P3 on the result format) | In progress |
| P5 | Native code analysis, `.gcdump` support, WinDbg and LLDB extensions | Planned |

The reasons behind these choices are recorded in the
[architecture decision records](adr/README.md).
