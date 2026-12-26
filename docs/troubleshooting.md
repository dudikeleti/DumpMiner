# Troubleshooting

## The app does not start

The installers are not signed with a certificate yet, so the system asks before
it runs them ([Installers and releases](desktop.md#installers-and-releases)):

- Windows: SmartScreen says "Windows protected your PC". Choose More info, then
  Run anyway.
- macOS: the first open is blocked. Open System Settings > Privacy & Security
  and choose Open Anyway next to DumpMiner.

## A dump does not open

The app and `dumpminer info <dump>` say why, with an error code that
[Opening dumps](dump-access.md#errors) explains. The usual causes:

| What you see | Why | What to do |
|---|---|---|
| `cross-platform` | The dump was taken on another operating system, and no DAC that runs on this one reads it. Microsoft publishes one for [Linux dumps on Windows](dump-access.md#linux-dumps-on-windows), and only for the .NET it builds itself. | Open the dump on the system it was taken on, for example in a container or virtual machine. |
| `cross-architecture` | The dumped process had another architecture than DumpMiner: the installers are x64 builds, and arm64 on macOS. | Open it with a DumpMiner built for that architecture. |
| `dac-fetch-failed`, `dac-unavailable-offline` | The DAC for the dump's runtime is not on this machine, and it could not be downloaded. | See the next section. |
| `dump-unreadable`, `engine-crashed` | The file is not a dump, or it is damaged or truncated, as a dump copied before it was fully written is. | Take or copy the dump again. |
| `dump-damaged` | The dump opened, but part of the program's heap, of the threads' stacks or of the runtime's own records is lost, as when a copy stopped and the rest of the file reads as zeros. What is listed is there; the counts are too low. | Copy the dump again from where it was written. |
| Every rule skipped with "No .NET runtime in the dump could be opened" | The process had no .NET runtime loaded, or its runtime could not be opened. | DumpMiner analyses .NET processes; for other processes use a native debugger. |

## Behind a proxy, or without network

DumpMiner downloads a dump's DAC from Microsoft's symbol server when this
machine does not have the same runtime build installed. It reaches the server
through .NET's default proxy: `HTTPS_PROXY` and `NO_PROXY` when they are set,
otherwise the system's proxy settings on Windows and macOS.

Without network, or with a symbol server of your own, choose it in the app
under **Settings > Symbol server**: *Nothing from the network (offline)*, or
your organization's server, then Microsoft's or alone. The command-line tool
takes the same choice as `--offline` or `--symbol-server`, as
[Machines without network access](dump-access.md#machines-without-network-access)
describes. The app ships the tool next to its host:

| System | Command-line tool in the app |
|---|---|
| Windows | `%LOCALAPPDATA%\DumpMiner\host\dumpminer.exe` |
| macOS | `/Applications/DumpMiner.app/Contents/Resources/host/dumpminer` |
| Linux | `/usr/lib/DumpMiner/host/dumpminer` |

The app and the command-line tool share the default symbol cache, so a DAC that
`dumpminer info <dump>` placed there is the one the app finds next time.

## The app says the host ended, or asks you to report an error

The host is the app's process that opens dumps; each open dump has an engine
process of its own. When the host ends, the app says so and names its log. An
error that is a bug in DumpMiner (`internal-error`) also names the log, and so
does an engine that ended (`engine-crashed`).

### The app's log

Each start of the app writes one log file, `host-<time>-<process>.log`, with
everything the host and its engines wrote, each line led by its time in UTC. The
app keeps the ten newest.

| System | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\io.github.dudikeleti.dumpminer\logs` |
| macOS | `~/Library/Logs/io.github.dudikeleti.dumpminer` |
| Linux | `~/.local/share/io.github.dudikeleti.dumpminer/logs`, or under `$XDG_DATA_HOME` when it is set |

The command-line tool keeps no log: it writes its errors, with their details, to
standard error.

## The verdict looks wrong

The verdict comes from rules, and each rule's page in [Analysis rules](rules/README.md)
says when it can be wrong. Before you report a wrong verdict, look at the
report's Ruled out list, which says why each problem was ruled out, and at the
checks that could not decide, whose problems are not ruled out. When the report
is partial, the rules that did not finish decide nothing.

## AI help does not answer

See [Explanations by a language model](ai.md#in-the-desktop-app): Ollama must
run on this machine and have the model you chose, and the AI settings say
whether OpenAI accepted your key.

## Reporting a problem

Open an issue at <https://github.com/dudikeleti/DumpMiner/issues> with:

- DumpMiner's version: at the top of the app's window, or `dumpminer --version`;
- the operating system, and the .NET version and operating system of the dumped
  process, as the report or `dumpminer info <dump>` gives them;
- what you did, what you expected and what happened, with the error's code and
  message;
- the app's log, or the command-line tool's standard error.

Read the log before you attach it: it names the dumps you opened and the folders
they are in ([Privacy](privacy.md#sharing-reports-and-logs)). Never attach a dump
to a public issue. Report security problems privately, as
[SECURITY.md](../SECURITY.md) describes.
