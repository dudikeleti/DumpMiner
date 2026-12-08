# 0009. A desktop app as the primary interface, and its UX principles

- Status: Accepted; [0017](0017-desktop-shell-tauri-with-dotnet-host.md) chooses
  the shell
- Date: 2026-12-05

## Context

Most developers who need to read a dump do not do it often. A tool that only
exposes debugger concepts serves the experts who need it least. The user
interface matters as much as the command line and the MCP server.

## Decision

- The primary distribution is a desktop app: a web-based interface in a native
  shell, with the engine running as a child process. The app can also attach to
  a remote engine. A browser mode is secondary. The choice of shell is open.
- UX principles:
  1. The home screen is a one-sentence verdict written by the rule engine; no
     model is needed.
  2. Every noun in the verdict opens its evidence, step by step: finding, thread
     group, stack, decompiled source, fix.
  3. Negative results (what was ruled out, what would change the conclusion,
     gaps in the evidence) are shown as prominently as findings.
  4. AI answers questions about the current selection and lands as notes next
     to the evidence, with citations highlighted on the same screen. There is no
     separate chat window. Verifier rejections and "what was sent" are visible.
  5. One screen with Plain and Expert layers; Expert adds rule IDs, addresses
     and the equivalent SOS commands. A command palette gives keyboard access.
  6. Comparing dumps is a primary view, keyed by root-path signature.

## Consequences

- The engine's result format must carry what these principles need (see 0007).
- The principles are validated with developers who have not analysed a dump
  before.
