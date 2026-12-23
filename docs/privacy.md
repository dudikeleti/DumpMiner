# Privacy

DumpMiner reads dumps on the machine it runs on. It has no telemetry, no crash
reporting, no usage statistics and no account, and it never uploads a dump
([ADR 0003](adr/0003-local-first.md)). A dump holds the process's memory, so it
can hold passwords, keys and personal data; DumpMiner treats everything it reads
from one as private.

## When DumpMiner uses the network

DumpMiner, the desktop app and the MCP server connect to other machines only in
these cases:

| When | To | What is sent | How to avoid it |
|---|---|---|---|
| A dump's runtime needs a file that is not on this machine or in the symbol cache: the DAC, a runtime module whose pages the dump lacks, a runtime module's PDB, or the parts of a runtime module's debug file that name its functions | The symbol servers: Microsoft's public server, `msdl.microsoft.com`, unless **Settings > Symbol server** or `--symbol-server` names others | The file's name and build identity (timestamp and size, or build ID), only for files of a .NET runtime's own folder. The names of the application's own modules never leave the machine. | **Settings > Symbol server > Nothing from the network (offline)** or `--offline`, or copy the files into the cache as [Machines without network access](dump-access.md#machines-without-network-access) describes. |
| Microsoft's symbol server has a runtime module only as built for another system | nuget.org, `api.nuget.org`, for Microsoft's package of that runtime; only when Microsoft's symbol server is among those asked | The name and version of the package, such as `microsoft.netcore.app.runtime.linux-x64` 10.0.16, and which part of it is read | As above. |
| A DAC's Windows signature is checked | The certificate authority's revocation servers, contacted by Windows | What Windows sends for any revocation check | `--no-verify-dac-signature`, for a DAC from a trusted source. |
| You ask a model to explain a report or answer a question (`explain`, `investigate`, Ask AI in the app) | The model you chose: Ollama on this machine by default; OpenAI or another server only if you set it up | A summary of the report and the evidence it cites, and for questions the results of the tools the model calls, as [What is sent](ai.md#what-is-sent) lists. The app shows it before it sends anything to OpenAI. Exception messages, file paths and object contents are left out unless you include them. | Leave AI help off; it is off until you turn it on. |
| You download the default model in the app's AI settings | Ollama, which downloads `qwen3.5:9b` from its own registry | What Ollama sends | Download models with Ollama yourself, or not at all. |
| You press "Check for updates" or "Install and restart" in the app | GitHub: the latest release's `latest.json`, then the installer | An ordinary download request | Do not press them; the app never checks by itself. |
| An investigation asks your trace sources about a trace (`--trace-sources`) | Only the observability servers your settings file names | Your call templates, filled in with the trace's IDs and times, and nothing else from the dump | Do not pass `--trace-sources`. |

Code from a dump that `reproduce` runs again runs in a sandbox with no network;
where no sandbox can be made, nothing runs ([`reproduce`](cli.md#reproduce-dump)).

## What DumpMiner keeps on this machine

| What | Where | Remove it with |
|---|---|---|
| Downloaded DACs, runtime modules and PDBs | The symbol cache: `DumpMiner/symbols` in the local application data folder (`%LOCALAPPDATA%` on Windows, `~/.local/share` on Linux, `~/Library/Application Support` on macOS), or the folder `--symbol-cache` names | Deleting the folder; DumpMiner downloads again what it needs. |
| The app's log: what its host and engines wrote, which names the dumps you opened and can hold paths and error messages | The app's log folder ([The app's log](troubleshooting.md#the-apps-log)) | Deleting the files; the app keeps the ten newest. |
| The OpenAI key you saved in the app | The system's credential store: Windows Credential Manager, the macOS keychain, or a Secret Service keyring on Linux | Remove the key in the app's AI settings. |
| The app's window look, theme, Plain or Expert view, and AI settings (whether AI help is on, where the model runs and which model; never the key) | The app's data folders, named `io.github.dudikeleti.dumpminer`, and its web view's storage | Deleting those folders. |
| Modules, objects, reports and files you save | Where you choose | Deleting them. |

The uninstallers remove the app. The files above are not part of it: delete them
as the table says when you want them gone.

## Sharing reports and logs

A report is made from the dump. Its findings and evidence name types, methods,
threads and files of the process, and a report written with exception messages
or object contents included can hold the process's data. The app's log names the
dumps you opened and the folders they are in. Read a report or a log before you
attach it to a public issue, and never attach a dump: to share a dump with the
maintainers, ask in the issue first. Report security problems privately, as
[SECURITY.md](../SECURITY.md) describes.
