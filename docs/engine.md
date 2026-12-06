# The engine protocol

A program that shows DumpMiner's analysis to people or agents, such as the
[MCP server](mcp.md), does not read dumps in its own process. It starts one engine
process per open dump and talks to it with this protocol. The .NET runtime's data
access component (DAC), which the engine loads to read a dump, can crash or hang on a
damaged dump; that then ends or blocks only that dump's engine. The decision is
[ADR 0016](adr/0016-one-engine-process-per-dump.md).

The engine is `dumpminer engine`, a hidden command of the command-line tool. In
.NET, `DumpMiner.Engine.EngineClient` is a complete host:

```csharp
await using EngineClient engine = await EngineClient.StartAsync(new EngineLaunch("dumpminer", ["engine"]), Console.Error.WriteLine);
DumpInfo info = await engine.RequestAsync(EngineProtocol.Open, new OpenRequest { Path = dumpPath },
    EngineJsonContext.Default.OpenRequest, AnalysisJsonContext.Default.DumpInfo, notification: null, CancellationToken.None);
```

## Messages

Messages are [JSON-RPC 2.0](https://www.jsonrpc.org/specification), one UTF-8 JSON
object per line, on the engine's standard input (from the host) and standard
output (from the engine). The engine writes logs to standard error, which the host
must read so that the engine never blocks on a full pipe. `EngineClient` keeps the
last lines for its crash report and passes each line to the log callback it was
started with.

```json
{"jsonrpc":"2.0","id":1,"method":"initialize"}
{"jsonrpc":"2.0","id":1,"result":{"engineVersion":"2.0.0-dev+b0087c7","protocolVersion":"1","schemaVersion":"0.2","methods":["initialize","open","analyze","modules"]}}
```

| Method | Parameters | Result |
|---|---|---|
| `initialize` | none | `engineVersion`, `protocolVersion`, `schemaVersion` of the documents it returns, and the `methods` it serves. Send it first, and refuse an engine with another `protocolVersion`, as `EngineClient.StartAsync` does. |
| `open` | `path`, and optionally `verifyDacSignature`, `symbolServers`, `symbolCache`, `offline`, as the [command-line options](dump-access.md) | The [dump information](../schemas/0.2/dump-info.schema.json) of `dumpminer info --json`. An engine opens one dump. |
| `analyze` | `rules` (IDs; all when left out), `maxCost` (`stacks` or `heap`, default `heap`) | The [analysis report](analysis-report.md) of `dumpminer analyze --json`. |
| `modules` | `names` (file name parts; all when empty) | The [module report](../schemas/0.2/module-report.schema.json) of `dumpminer modules --json`, without extraction. |

Results are DumpMiner's JSON documents as the command-line tool writes them, with
paths and exception messages. A host that passes them on applies its own privacy
rules, as the MCP server does.

While `analyze` runs, the engine sends `analyze/progress` notifications with the
request's `requestId` (its `id` when that is a number, otherwise 0) and either the
`run` of a rule that completed or, at the end
of the rules of one cost, the `stageCost` and the `verdict` so far. A host can show
a first verdict from the fast rules while the heap rules still run.

A host matches each response to its request by `id`, and must not rely on their
order. The engine serves one request at a time, in the order they arrive.

## Versions

A host ignores notifications, and properties of results and notifications, that it
does not know, as [the analysis report](analysis-report.md#versioning) asks of
every reader of DumpMiner's documents. The engine is strict the other way: it
rejects a parameter it does not know with -32602. A new parameter, method or notification that a host
depends on therefore comes with a new `protocolVersion`, and a host sends only what
the `protocolVersion` it checked defines. The notification name `open/progress` is
reserved for reporting downloads while a dump opens.

## Cancelling and stopping

The notification `$/cancelRequest` with `{"id": <id>}` cancels a request. A
cancelled `analyze` still returns its report, with the rules that did not finish
marked `cancelled`; any other cancelled request fails with the error code
`cancelled`. A request that is cancelled while it waits for the one before it fails
with `cancelled` without being served. Cancelling `open` stops the engine's dump for
good: start another engine for that dump.

The engine cancels between steps of its work, so a step inside the DAC can keep
running, or never end. Every host must therefore end the engine process when a
request it cancelled has no answer within 10 seconds, and treat the request as
failed with `engine-crashed`; a host must also bound how long it lets a request run,
because a damaged dump can make the DAC loop. `EngineClient` does the first, with
`EngineLaunch.CancelGracePeriod`, and the MCP server the second, with
`--call-time-limit`.

When its standard input ends, the engine answers the requests it has already read
and exits.

## Errors

A request that cannot be served gets a JSON-RPC error. For the codes -32602 and
-32000, its `data` is an [error detail](cli.md#errors), with the same `code`,
`message` and `hint` as the command-line tool's error report:

| JSON-RPC code | Meaning |
|---|---|
| -32700, -32600 | The line is not JSON, or not a JSON-RPC request. No `data`. |
| -32601 | The engine does not serve the method. No `data`. |
| -32602 | The parameters are not valid, including unknown properties and an empty `rules` list (`invalid-arguments`). |
| -32000 | The request failed: `dump-not-found`, `dump-unreadable`, `unknown-rule`, `cancelled`, `internal-error`, or `invalid-arguments` for a second `open` or for `analyze` and `modules` before `open`. |

When the engine process ends while requests wait for an answer, `EngineClient`
fails them with `EngineCrashedException`: the error code `engine-crashed`, the exit
code, and the last lines the engine wrote to standard error. Those lines can quote
the dump, so the MCP server does not pass them on.

To test how a host handles a failing engine, set one of these variables to a
method name in the engine's environment. The engine then acts when it starts to
serve a request for that method:

| Variable | The engine |
|---|---|
| `DUMPMINER_ENGINE_CRASH_ON` | crashes. |
| `DUMPMINER_ENGINE_HANG_ON` | writes a line that starts with the variable's name to standard error, then stops responding and ignores cancellation. A test can wait for that line to know the request has started. |
