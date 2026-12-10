# The desktop app

The desktop app shows DumpMiner's analysis to people: open a dump, watch the
rules run, read the verdict and the evidence behind each claim. It runs three
kinds of process, as [ADR 0017](adr/0017-desktop-shell-tauri-with-dotnet-host.md)
decided:

| Process | What it does |
|---|---|
| Shell | A small [Tauri](https://tauri.app) program in Rust. It opens the window with the operating system's web view, shows the page, offers the native file dialog and drag and drop, starts the host, and passes lines between the page and the host without changing them. It only checks that what the page sends is one line under a size limit. |
| Host | `dumpminer host`, a hidden command of the command-line tool. It serves the page over the protocol below and holds all of the app's logic outside the page: opening dumps, analyses with partial reports when an engine fails, and later comparisons and AI explanations. |
| Engine | `dumpminer engine`, one per open dump, as in the [engine protocol](engine.md). A dump that crashes or hangs the runtime's DAC ends only its own engine. |

The app ships one self-contained `dumpminer`, which is the host, the engine and
the command-line tool, so one .NET runtime is on disk.

The host is in place; the shell and the page are being built. Where this page
says what the shell or the page does, it states what they must do.

## The host protocol

The page and the host speak [JSON-RPC 2.0](https://www.jsonrpc.org/specification),
one UTF-8 JSON object per line, on the host's standard input and output; the host
writes logs, and its engines' standard error, to its own standard error. The rules
are the engine protocol's: a reader ignores notifications and properties it does
not know, the host rejects a parameter it does not know with -32602, a request is
cancelled with `$/cancelRequest`, and a response is matched to its request by `id`,
not by order. An `id` may be used again once its response has arrived. Requests
on different dumps run at the same time; requests on one dump run one after
another.

The page and the host ship together. Send `initialize` first and refuse a host
whose `protocolVersion` is not the one the page was built for.

| Method | Parameters | Result |
|---|---|---|
| `initialize` | none | `hostVersion` (the DumpMiner build), `protocolVersion` (`1`), `schemaVersion` of the documents it returns, and the `methods` it serves. |
| `rules` | none | The [rule catalog](../schemas/0.2/rule-catalog.schema.json) of `dumpminer rules --json`. |
| `open` | `path`: the full path of the dump on this machine | `handle`, which names the dump in later requests, and `info`, the [dump information](../schemas/0.2/dump-info.schema.json) of `dumpminer info --json`. Opening a dump that is open returns its handle. The host finds the dump's DAC as `dumpminer analyze` does, with the options it was started with; the page cannot name a DAC, because a DAC is native code that the engine loads. |
| `analyze` | `handle`, and optionally `rules` (IDs), `maxCost` (`stacks` or `heap`), `timeLimitSeconds` | The [analysis report](analysis-report.md). It is partial when the analysis was cancelled, ran out of time, or its engine crashed. Rules stopped by `$/cancelRequest` have the outcome `cancelled`; rules cut off by the time limit or a crash also say why in `reasonCode` (`time-limit` or `engine-crashed`). |
| `close` | `handle` | `{}`. Ends the dump's engine. |
| `modules`, `threads`, `types`, `objects`, `object`, `roots`, `retained`, `whatif`, `memory` | `handle`, and the engine method's parameters | The engine method's document, as the [engine protocol](engine.md) describes it. |

While `analyze` runs, the host sends `analyze/progress` notifications with the
request's `requestId` and the dump's `handle`, and either a rule that completed,
with its `run` and the `findings` it reported, or, at the end of the rules of one
cost, the `stageCost` and the `verdict` so far, so the page can show a first
verdict while the heap rules still run. These properties are parts of the
analysis report; the notification itself has no published schema, because the
page and the host ship together.

### Errors

A request that cannot be served gets a JSON-RPC error whose `data`, for -32602 and
-32000, is an [error detail](cli.md#errors) with `code`, `message` and `hint`:

| JSON-RPC code | Meaning |
|---|---|
| -32700, -32600 | The line is not JSON, or not a request, or a request with the same `id` is still running. No `data`. |
| -32601 | The host does not serve the method. No `data`. |
| -32602 | The parameters are not valid (`invalid-arguments`): unknown properties, a path that is not a full path on this machine, or an engine method's own parameter checks. |
| -32000 | The request failed: `dump-not-found`, `dac-not-found`, `dump-unreadable`, `unknown-handle`, `unknown-rule`, `unknown-object`, `resource-limit`, `time-limit`, `engine-crashed`, `cancelled` or `internal-error`. |

A request on a dump may work for at most the host's `--call-time-limit`, because
the DAC can loop on a damaged dump. An analysis cut
this way returns the rules that finished. When the input ends, the host cancels
the requests that still run and ends every engine.

### What the page may not do

The page shows names and messages written by the dumped program, so it must be
safe even if that text got a script into it. It therefore gets no access to files
or processes of its own: it can only ask the host to open a dump by its full path
on this machine. The host refuses network and device paths, which on Windows would
make the machine sign in to another host with the user's credentials, and takes
no DAC or other file from the page. The shell's content security policy must
allow no inline scripts and no connections other than to the shell.

## Trying the host

```console
$ dumpminer host
{"jsonrpc":"2.0","id":1,"method":"initialize"}
{"jsonrpc":"2.0","id":1,"result":{"hostVersion":"2.0.0-dev+...","protocolVersion":"1","schemaVersion":"0.2","methods":["initialize","rules","open","analyze","close","modules","threads","types","objects","object","roots","retained","whatif","memory"]}}
{"jsonrpc":"2.0","id":2,"method":"open","params":{"path":"/dumps/app.dmp"}}
{"jsonrpc":"2.0","id":2,"result":{"handle":"k2xq-1","info":{"schemaVersion":"0.2","dump":{...}}}}
```

`dumpminer host` takes the command-line tool's `--offline`, `--symbol-server`,
`--symbol-cache` and `--no-verify-dac-signature`, which apply to every dump it
opens, and:

| Option | Meaning |
|---|---|
| `--max-open-dumps <n>` | How many dumps may be open at once, from 1 to 64; 8 by default. Opening one more closes the dump used least recently that is not busy, and a later request on it fails with `unknown-handle`. |
| `--call-time-limit <seconds>` | How long a request on a dump may work, from 1 to 86400 seconds; 1800 (30 minutes) by default. |
