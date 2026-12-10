# 0018. The desktop page talks to a .NET host through the shell

- Status: Proposed
- Date: 2026-12-10
- Builds on: [0016](0016-one-engine-process-per-dump.md), one engine process
  per dump, and [0017](0017-desktop-shell-tauri-with-dotnet-host.md), a Tauri
  shell over a .NET host

## Context

0017 put the desktop app's logic in a .NET host, a child process of the Rust
shell, and left open what the host is, how the page reaches it, and what it
returns. The host needs what the MCP server already has: open dumps by handle,
one engine per dump, a new engine after a crash, a limit on open dumps and on the
time a request may take. The page renders the same documents the command-line
tool writes, including text read from the dump.

## Decision

- The host is `dumpminer host`, a hidden command of the command-line tool, like
  `engine` and `mcp`; its logic is in the `DumpMiner.Desktop` library. The app
  ships one self-contained `dumpminer` that is host, engine and command-line tool.
- The MCP server's registry of open dumps moves to Core (`DumpRegistry`), and the
  MCP server and the host share it.
- The page and the host speak JSON-RPC 2.0, one JSON object per line, with the
  framing and rules of the engine protocol. The shell passes the lines both ways
  without changing them; it only checks that what the page sends is one line
  under a size limit.
- The host returns DumpMiner's published documents, with paths and exception
  messages: the page runs on the user's machine and shows the user's own dump.
  Analyses stream their progress, and a failing engine still yields a partial
  report, as in the MCP server.
- The host opens only full paths on this machine, and takes no DAC or other file
  from the page: text from the dump is shown in the page, so the page is not
  trusted to choose native code for the engine to load.

Not chosen:

- The page as a client of `dumpminer mcp`. The MCP server withholds string
  contents and shapes its results for a model's context: pages of a few items and
  hints for the next call.
- The host on a local HTTP or WebSocket port. Any process on the machine could
  connect to it, so it would need a token, and 0017 has the page talk only to
  the shell.
- A second self-contained .NET app for the host. It would add a second copy of
  the runtime, about 95 MiB on disk, to every installer.

## Consequences

- The protocol is documented in [The desktop app](../desktop.md). The page and
  the host ship together, so the page refuses a host of another protocol version
  instead of negotiating.
- Every capability the page shows still lives in Core and is also exposed by the
  command-line tool and the MCP server.
- For tests and development, the page can reach the same host through a relay
  other than the shell, such as a development server, without changing either.
