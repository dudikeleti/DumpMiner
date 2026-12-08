# Desktop shell spike: Photino, Avalonia or Tauri

The desktop app (ADR 0009) is a web interface in a native shell, with the engine
in a child process. This spike builds the same minimal app in three shells and
measures them on Linux, Windows and macOS, so the choice rests on numbers:

- [Photino.NET](https://github.com/tryphotino/photino.NET) 4.0.16: a .NET host
  over the system web view.
- [Avalonia](https://avaloniaui.net) 12.2 with `Avalonia.Controls.WebView` 12.1: a
  .NET host whose window hosts the system web view as a control.
- [Tauri](https://tauri.app) 2.13: a Rust host over the system web view.

All three use the system web view: WebView2 on Windows and WKWebView on macOS. On
Linux, Photino and Tauri use WebKitGTK 4.1; Avalonia uses WPE WebKit when it is
installed and WebKitGTK otherwise, and renders the page offscreen into its own
window. The page renders the same in each; what differs is the host process, the
bridge between page and host, packaging, signing and updates.

This is a measurement, not product code. It is not part of the solution and is
not shipped.

## What each shell does

1. Shows `web/index.html`, which reports its first paint to the shell.
2. Runs the engine, `dumpminer analyze <dump> --json --offline`, as a child
   process when the page asks, and passes its output to the page.
3. Writes a first set of timings once the page has rendered the result, then
   stays idle so that its idle memory can be sampled.
4. Sends the page 1 MiB and 10 MiB strings and records how long each takes.

`web/bridge.js` gives the page one request/response interface over each shell's
native channel: Tauri's `invoke`, and the string messages of Photino and of
Avalonia (`invokeCSharpAction` out, a script call back in) with an id per request.
The two .NET shells share `host/SpikeHost.cs`, which serves the page's commands.

## Packaging

The engine is `src/DumpMiner.Cli` published self-contained for the platform.

- Photino and Avalonia: the shell is published self-contained too, and the
  engine's files go in the same folder, so one .NET runtime serves both. Velopack
  (`vpk`) builds the installer and the update package. The workflow sets
  `AVALONIA_TELEMETRY_OPTOUT=1`: Avalonia otherwise sends build telemetry.
- Tauri: the engine folder is a bundle resource. The Tauri bundler builds the
  installers (deb and AppImage, NSIS and MSI, app and dmg).

## Measurements

`measure/measure.py` starts each shell once to warm the system web view, then
alternates between the shells for the measured runs. Times run from process
start: to the page's first paint, and to the engine's result on screen. Idle
memory is the shell plus its web view processes, as USS (memory only those
processes use) and RSS. `measure/sizes.py` records the size of the app folder,
the shell binary and each installer, and a zipped size as a format-neutral
download size.

The workflow `.github/workflows/desktop-shell-spike.yml` runs all of it on
`ubuntu-latest` (under Xvfb, with a D-Bus session bus), `windows-latest` and
`macos-latest`, writes a table to the job summary and uploads the JSON results.

On Linux the session bus matters. A CI runner has none, and its
`DBUS_SESSION_BUS_ADDRESS` is unset. There, the Tauri shell took 30.8 s to its
first paint, on every run. It took 0.9 s with a private bus
(`dbus-run-session`), and 0.8 s when the address pointed nowhere. The accessibility
bridge (`NO_AT_BRIDGE=1`) made no difference. The Photino shell does not wait in
either case. Desktop sessions always have a session bus, so the workflow measures
both shells with one.

To run it locally, build both shells as the workflow does, then:

```sh
python measure/measure.py --dump <dump> --shell photino=<photino exe> --shell avalonia=<avalonia exe> --shell tauri=<tauri exe> --output results.json
```
