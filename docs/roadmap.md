# Roadmap

DumpMiner 2.0 is built in phases. Each phase ends with something usable and
tested.

| Phase | Scope | Status |
|---|---|---|
| P0 | Repository foundations, CI on Linux, Windows and macOS, labelled dump corpus generator | In progress |
| P1 | Analysis engine, command-line tool, first rules, AI integration interface | Planned |
| P2 | MCP server, retained-size (dominator) analysis, dump comparison; result format frozen | Planned |
| P3 | Investigation agent | Planned |
| P4 | Desktop app (built alongside P3 once the result format is frozen) | Planned |
| P5 | Native code analysis, `.gcdump` support, WinDbg and LLDB extensions | Planned |

The reasons behind these choices are recorded in the
[architecture decision records](adr/README.md).
