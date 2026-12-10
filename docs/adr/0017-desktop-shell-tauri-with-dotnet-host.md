# 0017. The desktop app is a Tauri shell over a .NET host

- Status: Accepted
- Date: 2026-12-08
- Builds on: [0009](0009-desktop-app-and-ux-principles.md), which chose a web
  interface in a native shell and left the shell open, and
  [0016](0016-one-engine-process-per-dump.md), which gives each dump its own
  engine process

## Context

The desktop app shows its page in the operating system's web view (WebView2 on
Windows, WKWebView on macOS, WebKitGTK on Linux), so no browser engine ships with
it. The shell around the page opens the window, passes messages between the page
and the rest of the app, and starts processes. Since 0016, the rest of the app is
.NET: starting engines and ending those that hang, completing a report when an
engine crashes (`EngineAnalysis`), comparing dumps, AI explanations, and the
privacy rules applied before anything is sent off the machine.

Three shells were built as prototypes. Each loads the same page and runs the
same engine, as a child process, on the same dump:

- Photino.NET: a .NET process that hosts the web view.
- Avalonia 12 with Avalonia.Controls.WebView: also a .NET process, on a UI
  framework maintained by a company.
- Tauri 2: a Rust process that hosts the web view.

Electron, which ships its own browser engine, and .NET MAUI, which has no Linux
target, were not built.

Each was measured 8 times, alternating with the others, on GitHub-hosted runners
(3-4 CPUs). Medians:

| | Photino | Avalonia | Tauri |
|---|---:|---:|---:|
| Page painted, Windows | 444 ms | 934 ms | 403 ms |
| Page painted, Linux | 424 ms | 1,409 ms | 844 ms |
| Idle memory, Windows (USS) | 140.6 MiB | 178.3 MiB | 122.9 MiB |
| Idle memory, Linux (USS) | 257.0 MiB | 285.7 MiB | 212.9 MiB |
| Idle memory, macOS (footprint) | 73.9 MiB | 103.8 MiB | 48.5 MiB |

Memory counts the shell and its web view processes once the engine's result is
on the page. Linux ran under Xvfb with a D-Bus session bus. Repeated runs on
Linux and macOS gave the same order for memory and put Avalonia last for start-up
again. macOS start-up (2.0-3.6 s on these runners) was too noisy to rank Photino
against Tauri.

- The engine, published self-contained, is 93-99 MiB on disk (37-41 MiB
  compressed) and makes up most of every installer. On Windows, the same Tauri
  app was 31 MiB as an NSIS installer and 42 MiB as an MSI; the Velopack
  installers of the .NET shells were 52 MiB (Photino) and 63 MiB (Avalonia).
- Photino.NET had no release between January 2025 and this record.
- Avalonia's web view on Windows fails to start unless the application manifest
  lists the supported Windows versions.
- On Linux without a D-Bus session bus, the Tauri window appeared about 30 s late.

## Decision

- The desktop app's shell is Tauri 2. Its Rust code stays thin: the window, the
  page's capabilities, and passing messages between the page and the host.
- A .NET desktop host runs as a sidecar, a child process of the shell. It uses
  `EngineClient`, `EngineAnalysis` and the rest of DumpMiner's .NET libraries,
  starts one engine per open dump as 0016 describes, and holds all of the app's
  logic outside the page. No logic is written twice, in Rust and in .NET.
- The page talks only to the shell, which relays to the host. The page gets only
  the capabilities it needs and cannot start processes or read files itself.

## Consequences

- The app runs three kinds of process: the shell, the host, and one engine per
  open dump. A .NET process with DumpMiner's libraries loaded used 11.3 MiB (USS,
  Linux), so with the host the app is still expected to be the lightest of the
  three on Windows (about 134 MiB, against 141 and 178). The window can paint
  before the host has started.
- Rust and the Tauri CLI join the build of the desktop app only. The engine, the
  command-line tool and the MCP server do not change.
- The page shows strings read from dumps. Capabilities limit what a script
  injected through one of them could reach; the page still escapes everything it
  shows.
- Tauri's updater downloads full packages, without deltas. Velopack, which the
  .NET prototypes used, has a Rust SDK; whether it fits a Tauri app is open.
- On Linux, Tauri painted later than Photino (844 against 424 ms). Desktop
  sessions have a D-Bus session bus; CI jobs that start the app need one
  (`dbus-run-session`).
- Photino was set aside for its maintenance, Avalonia for its start-up time and
  memory. If either changes, an app without Rust can be proposed in a new record.
