# Memory composition

`dumpminer memory <dump>` shows where the dumped process's memory goes: the
managed heap, the runtime's own heaps, thread stacks, loaded images, mapped
files, and native memory that none of these accounts for. Each byte is counted
in one category only, so the categories add up to the total.

```shell
dumpminer memory app.dmp                    # Markdown table on standard output
dumpminer memory app.dmp --json             # the memory report as JSON
dumpminer memory app.dmp --no-free-space    # skip the heap walk on a large heap
```

It takes the same DAC and symbol options as `analyze`. The exit code is 0 when
every category was measured, and 1 when some could not be: the dump lacks what
they need, or no runtime in it could be opened (`status` is then `partial` and
`reasonCode` says why).

## What is counted

The total is the memory the dump describes as committed: memory the process can
use, backed by physical memory, the page file or a file. Reserved address space
that nothing backs is not counted, but `totals.reservedBytes` gives it where the
dump records it (Windows). `totals.privateBytes` is the committed memory that is
not an image or a mapped file.

Categories claim memory in a fixed order, from the one that knows its memory
most precisely to the least. A category takes only addresses that are committed
and that no earlier category took:

| Category | What it holds | Where its addresses come from |
|---|---|---|
| `managed-heap` | The GC's memory: `gen0`, `gen1`, `gen2`, `large-object-heap`, `pinned-object-heap`, `frozen-objects` (the object space of each), `committed-unused` (committed past the last object of a segment or region), `free-regions` (regions the GC keeps for reuse), `bookkeeping` (card tables, mark arrays) and `handles` (the handle table) | The runtime's segments and native heaps, read through the DAC |
| `runtime` | `loader-heaps` (type and method data), `code` (JIT-compiled code), `stubs` (precode, dispatch and other stubs) and `other-runtime-heaps` | The runtime's native heaps |
| `stacks` | The stack of every thread in the dump, managed or not; `count` is the number of threads | Each thread's stack pointer, and the region that holds it |
| `images` | `managed-images` and `native-images`: executable files mapped into the process; `count` is the number of modules | Windows: image regions. Linux: the files of native modules and of the runtime's assemblies. macOS: the segments each loaded image's load commands list, the span of the dyld shared cache, and the runtime's assemblies |
| `mapped-files` | Other mapped files and shared memory | Windows: mapped regions. Linux: the core's list of mapped files, memory that the process may only read, and the views of the program's `MemoryMappedFile`s. macOS: those views |
| `native-unclaimed` | Everything else: memory native code allocated, such as with `malloc`, `HeapAlloc`, `NativeMemory.Alloc` or `Marshal.AllocHGlobal`, and the runtime's own allocations from the C runtime; `writtenBytes` is the part in pages that hold data, `missingBytes` the part in pages the dump lacks | What is left |

The managed heap's object spaces also give `freeBytes`, the free space between
objects, which needs a walk of the heap; `--no-free-space` skips it and leaves
`freeBytes` null.

A dump that .NET writes on Linux or macOS names only the files of the modules, and
holds the memory of any other file as if the process had allocated it. Two things
tell it apart. The handle of a view that a `MemoryMappedFile` gave the program
says where the view is, until the view is disposed or finalized. And on Linux,
memory that the process may only read, and that nothing above claims, is a
file's: a program writes to what it allocates, while a library that reads a
database, a model or a table of locales through a map asks for no more than to
read it. So a file that native code maps to write, or on macOS to read, still
counts as `native-unclaimed`. `dotnet-dump collect --type Heap` leaves memory
that the process may only read out of a Linux dump, and the totals are smaller
by it.

`native-unclaimed` also gives `writtenBytes`: its bytes in pages that hold a
non-zero byte, read from the dump. Linux and macOS back a page with memory only
once the process writes it, so there this is the part that costs memory; a
region a native library mapped writable and barely used counts in `bytes` but
not in `writtenBytes`. A page the process wrote only zeros to counts as
unwritten. Pages are the system's own: 4 KiB on Windows and on x64 macOS,
16 KiB on Apple silicon, and on Linux the size the core records. Pages the dump
lacks, such as committed pages the process cannot read, count in `missingBytes`
instead; whether they hold data is unknown, so when `missingBytes` is above zero
`writtenBytes` is a lower bound.

[DM0200](rules/DM0200.md) reports `native-unclaimed` when it is large: a native
memory leak, or a native cache, shows up there while the managed heap stays
small. `nativeShare` gives the share of the process's private memory that the
rule measures, and its finding quotes: `nativeBytes` is `bytes` on Windows and
`writtenBytes` on Linux and macOS, and `privateBytes` is `totals.privateBytes`,
less on Linux and macOS the pages of `native-unclaimed` that hold no data or
that the dump lacks. It is not the share `native-unclaimed` takes of the
committed total; `nativeShare` is null when the report is partial.

## Where the map of memory comes from

| Dump | Committed memory | Notes |
|---|---|---|
| Windows minidump with the memory information list (`dotnet-dump collect --type Heap` or `Full`, or any dump written with `MiniDumpWithFullMemoryInfo`) | Every `MEM_COMMIT` region, with its type (`MEM_PRIVATE`, `MEM_IMAGE`, `MEM_MAPPED`) | `processCounters` gives the process's own counters when the dump records them |
| Linux core written with the heap (`createdump`, `dotnet-dump collect --type Heap` or `Full`, the kernel) | Every loaded segment with any access, and every mapped file | On x64, each stack ends at the thread's control block, which the C library puts at the top of the stack's mapping |
| macOS core written with the heap | Every segment the core holds, and every segment of the loaded images | A macOS core holds each region the process wrote at least one page of, in full, and of the images only the pages the dump writer needed; the dyld shared cache, which every process maps, counts only where the core holds a page of it |

A dump that does not describe the address space cannot be measured whole:

- A Windows minidump written without the memory information list, such as
  `dotnet-dump collect --type Mini` or `Triage`, holds only the memory it saved:
  `reasonCode` is `memory-map-not-in-dump`.
- A Linux or macOS dump written without the heap, such as
  `dotnet-dump collect --type Mini` or `Triage`, leaves out the process's
  private memory: `reasonCode` is `memory-not-in-dump`.

In both cases the totals and most categories are null, because the dump cannot
tell them. The generations of the managed heap and its committed-unused space
still have sizes, from the GC's own records. A dump whose runtime has no record of
the GC's heap is `memory-not-in-dump` too, because the heap would pass for
native memory. When no runtime can be opened, `reasonCode` is `no-runtime`, and the managed heap, the runtime and
`native-unclaimed` are null. A Windows dump still gives the totals, stacks,
images and mapped files; a Linux or macOS core does not, because without the
runtime DumpMiner cannot tell whether the core holds the private memory.

## How exact it is

CI compares every dump the corpus generator takes of a live process, with the
heap, with what the operating system reported for the process right before and
after the dump, and fails when a total lies more than 5% outside the two
readings. Dumps a process writes as it crashes are not compared, because nothing
reads its counters then.

- Linux: the committed total against the accessible mappings
  `/proc/<pid>/maps` lists. In the corpus they differ by less than 0.05%: the
  kernel's `[vvar]` and `[vsyscall]` pages, which no core holds.
- Windows: the committed and private totals against the committed regions and
  the `MEM_PRIVATE` committed regions `VirtualQueryEx` walks; in the corpus they
  match. Task Manager's "Commit size" (the process's `PrivateUsage`, which
  `processCounters` gives) is larger: it also charges the copy-on-write pages of
  images, which were about 2 MiB in a small .NET process in the corpus and
  14 MiB in a .NET Framework one.
- macOS: the private total against the writable regions private to the process
  (`SM_PRIVATE`), up to those plus the regions it maps twice itself
  (`SM_PRIVATE_ALIASED`), which together are vmmap's "Writable regions". The
  runtime maps its executable memory twice, and the core holds only the code the
  runtime reports of it.

Known limits:

- On Linux, the runtime maps its executable memory a second time, writable,
  for the JIT to write to (W^X). A core does not name those views, so they
  count as `native-unclaimed`, about 3 MiB in a small process.
- The runtime's own allocations from the C runtime count as
  `native-unclaimed`.
- Committed is not resident. Linux cores hold each thread's whole stack
  mapping, 8 MiB by default, though a thread touches a few pages of it; Windows
  commits a stack only as it grows. No dump records which pages are in physical
  memory, except the working set a Windows dump records for the whole process
  (`totals.residentBytes`).
- A macOS core holds a region in full once the process wrote one page of it,
  so `bytes` counts address space there too; an idle .NET process on macOS has
  a 64 MiB writable region it wrote one page of. `writtenBytes` shows how much
  of `native-unclaimed` holds data.
- On Linux and macOS, a core can merge a stack's mapping with writable memory
  right above it. On x64 Linux the stack ends at the thread's control block, and
  elsewhere where the runtime recorded the end of the stack. For a thread that
  never ran .NET code the runtime has no record, so outside x64 Linux the merged
  memory counts as that thread's stack.
- The dyld shared cache holds every system library, loaded or not. The pages of
  it a macOS core holds count as native images, whichever library they belong
  to.

## The JSON document

`--json` writes a memory report
([`memory-report.schema.json`](../schemas/1.3/memory-report.schema.json)). It
shares the analysis report's `schemaVersion`, `tool` and `dump` properties
(left out below) and its [versioning rules](analysis-report.md#versioning). This
one is from the corpus's `native-memory-leak` dump on Linux.

```json
{
  "schemaVersion": "1.3",
  "status": "complete",
  "reasonCode": null,
  "note": null,
  "source": "elf-core",
  "totals": { "committedBytes": 389566464, "privateBytes": 327516160, "reservedBytes": null, "residentBytes": null },
  "processCounters": null,
  "categories": [
    { "category": "native-unclaimed", "bytes": 272990208, "count": null, "freeBytes": null, "writtenBytes": 270319616, "missingBytes": 0, "children": [] },
    { "category": "images", "bytes": 61812736, "count": null, "freeBytes": null, "writtenBytes": null, "missingBytes": null, "children": [ "..." ] },
    { "category": "stacks", "bytes": 50475008, "count": 7, "freeBytes": null, "writtenBytes": null, "missingBytes": null, "children": [] },
    "..."
  ],
  "nativeShare": { "nativeBytes": 270319616, "privateBytes": 324845568, "percent": 83 },
  "timing": { "totalMs": 104, "heapWalkMs": 10 }
}
```

`categories` lists the top-level categories, largest first; each has its
subcategories in `children`. `bytes` is null when the dump cannot tell it.
