# Roadmap

DumpMiner 2.0 was built in phases. Each phase ended with something usable and
tested.

| Phase | Scope | Status |
|---|---|---|
| P0 | Repository foundations, CI on Linux, Windows and macOS, labelled dump corpus generator | Done |
| P1 | Analysis engine, command-line tool, first rules, AI integration interface | Done |
| P2 | MCP server, retained-size (dominator) analysis, dump comparison; versioning rules for the result format, at 1.0 from 2.0 | Done |
| P3 | Investigation agent: `dumpminer investigate` and Ask AI in the app, with its accuracy measured on the corpus | In 2.0, marked experimental: without DumpMiner's rules to point the way, the small local model it is measured with finds about a third of the problems ([Measuring investigations](investigate.md#measuring-investigations)) |
| P4 | Desktop app for Windows, macOS and Linux, with installers and updates | Done in 2.0 |
| Explore | The depth of DumpMiner 1.x in 2.0: objects, stacks, locks, handles, the finalizer queue, method code, disassembly, decompiled C#, metadata and graphs, in the app, the command-line tool and the MCP server | Done in 2.0 |
| P5 | Native code analysis beyond the native frames that stacks show on x64 Windows and Linux, `.gcdump` support, WinDbg and LLDB extensions | Planned |

The reasons behind these choices are recorded in the
[architecture decision records](adr/README.md).
