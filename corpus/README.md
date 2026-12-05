# Dump corpus

A generator for memory dumps of small .NET programs whose problem is known in
advance. Each dump comes with a `labels.json` file that states the ground truth:
what is wrong, and the facts a correct analysis must find (thread IDs, types,
counts, methods).

DumpMiner uses the corpus to test its engine on real dumps and, as analysis rules
are added, to measure how often each rule is right. Dumps are generated on demand
and never committed: they are large, and even synthetic dumps should not live in
the repository (see [SECURITY.md](../SECURITY.md)).

## Scenarios

| Scenario | Problem | How the dump is taken |
|---|---|---|
| `idle` | none (control case: any finding is a false positive) | live |
| `unhandled-exception` | `NullReferenceException` thrown in `OrderService.Apply` on the `OrderProcessor` thread | crash dump written by the runtime |
| `deadlock` | two threads take the same two locks in opposite order | live |
| `sync-over-async` | thread-pool threads block on `GetAwaiter().GetResult()` of a task that never completes | live |
| `event-handler-leak` | 20,000 closed widgets stay reachable through a static event | live |
| `blocked-finalizer` | a finalizer blocks forever; 10,000 objects wait in the finalization queue | live |
| `large-object-cache` | an unbounded static cache holds 64 MiB of 1 MiB arrays on the large object heap | live |

Each scenario runs once per target framework of the generator (currently .NET 10
and .NET 11), so every problem is captured on each supported runtime.

## Generating

Requirements: the .NET SDK from [`global.json`](../global.json) and the .NET 10
runtime.

```shell
dotnet build corpus/DumpMiner.Corpus -c Release
dotnet run --project corpus/DumpMiner.Corpus -c Release -f net11.0 --no-build -- generate --out artifacts/corpus
```

Options: `--scenario <name>...` and `--framework <tfm>...` select a subset;
`list` prints the scenarios. A full run writes 14 heap dumps, about 1.5 GB.

Live dumps are requested from the scenario's runtime over its diagnostics IPC
channel, as `dotnet-dump collect --type Heap` does; the runtime then runs
`createdump` as its own child, so no debugging privileges over another process
are needed. Crash dumps are written by the runtime itself
(`DOTNET_DbgEnableMiniDump`, heap dump).

## Output

```
artifacts/corpus/
  deadlock.net10.0/
    dump.dmp
    labels.json
  deadlock.net11.0/
  ...
```

`labels.json` (schema version 1):

| Field | Meaning |
|---|---|
| `case` | `<scenario>.<target framework>` |
| `scenario` | `name`, `title`, `description`, and `problem` (`none` for control cases) |
| `dump` | `file`, `trigger` (`live` or `crash`), `type` (`heap`), `os`, `architecture` |
| `runtime` | `targetFramework` and the exact runtime `version` |
| `facts` | scenario-specific ground truth, for example the deadlocked threads and the lock type |
| `generator` | version of the generator that wrote the case |

## Checking the labels

The labels are only useful if they are true. `tests/DumpMiner.Corpus.Tests`
opens every generated dump with ClrMD and checks each fact directly, for example
that the two deadlocked threads really wait for each other's locks. CI generates
the corpus and runs these checks on Linux, Windows and macOS.

```shell
DUMPMINER_CORPUS=artifacts/corpus dotnet test --project tests/DumpMiner.Corpus.Tests
```

Without `DUMPMINER_CORPUS` the checks are reported as skipped.

## Adding a scenario

1. Add a class deriving from `Scenario` under `DumpMiner.Corpus/Scenarios/`, and
   put the types that appear in the dump in their own namespace so they are easy
   to recognise.
2. Return the facts that are only known at run time from `Arrange`.
3. Register it in `ScenarioCatalog`.
4. Add a check for its facts in `CorpusLabelTests`. A scenario without a check
   fails the tests.
