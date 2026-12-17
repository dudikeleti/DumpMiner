# Roadmap

DumpMiner 2.0 was built in phases P0 to P4, each ending with something usable
and tested. P5 comes after it.

| Phase | Scope | Status |
|---|---|---|
| P0 | Repository foundations, CI on Linux, Windows and macOS, labelled dump corpus generator | Done |
| P1 | Analysis engine, command-line tool, first rules, AI integration interface | Done |
| P2 | MCP server, retained-size (dominator) analysis, dump comparison; versioning rules for the result format (1.0 comes with the first public release) | Done |
| P3 | Investigation agent: `dumpminer investigate`, and its accuracy measured on the corpus | Done; experimental |
| P4 | Desktop app (built alongside P3 on the result format) | Done |
| P5 | Native frames and disassembly for Arm64, `.gcdump` support, WinDbg and LLDB extensions | Planned |

Part of P5's first scope, native code analysis, came in 2.0: crashes in native
code, native frames on x64 Windows and Linux, native libraries and native memory.

The reasons behind these choices are recorded in the
[architecture decision records](adr/README.md).
