# 0019. The desktop page is React with React Aria Components, typed from the schemas

- Status: Proposed
- Date: 2026-12-10
- Builds on: [0017](0017-desktop-shell-tauri-with-dotnet-host.md), a Tauri
  shell over a .NET host, and [0018](0018-desktop-host-protocol.md), the host
  protocol

## Context

The desktop app's page shows DumpMiner's reports: a verdict, findings that link
to their evidence, the rules that ran, and later comparisons and explanations.
People use it with a keyboard and screen readers as well as a mouse, and agents
drive it in tests through the accessibility tree, so accessibility is a
requirement, not a polish step. The page runs in three web views (WebView2,
WKWebView, WebKitGTK) and in browsers for development and tests. It reads JSON
documents whose shapes are versioned contracts.

## Decision

- React 19 with TypeScript, built with Vite. Strict TypeScript settings,
  ESLint with type information and Prettier.
- React Aria Components for every interactive control: buttons, fields,
  dialogs, menus, tables. They implement the WAI-ARIA patterns, keyboard and
  focus behaviour across the three web views and leave the visual design to
  DumpMiner. No other component library.
- The types of DumpMiner's documents are generated from the published JSON
  Schemas on every build and are not committed. The host protocol's own
  messages are typed by hand, as they have no schema.
- The page reaches the host through one small interface: the shell's commands
  in the app, or a development relay over HTTP in a browser. Unit tests use a
  host played by the test, and end-to-end tests run the built page in Chromium
  against a real host, with an axe check on each screen.
- The page uses no inline scripts or styles, so the app's content security
  policy allows scripts, styles and fonts only from the app itself.

Not chosen:

- Plain DOM code, as in the design prototype: it has no component model for the
  screens still to come, and each accessible widget would be written by hand.
- A full component library with its own look, such as MUI or Fluent UI: they
  bring a visual language DumpMiner does not use and larger bundles.
- Svelte or Solid: smaller bundles, but React has the most mature accessible
  primitives and the most contributors who know it; the bundle is local, so its
  size matters less than in a web app.

## Consequences

- A schema change shows up as a TypeScript error in the page at build time.
- The page needs Node.js to build, and the app needs Rust. CI checks the page
  (lint, unit tests, and end-to-end tests against a real host) on Linux, and
  builds, tests and launches the app on Linux, Windows and macOS.
- React Aria Components pins its own React Aria packages; upgrades come as one
  group.
