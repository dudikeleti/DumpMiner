# Module extraction prototype (`modx`)

Prototype for D-012 / Q-001: rebuild managed PE files from a dump and benchmark against the legacy
`libs/DumpMiner.Reader.dll` and SOS `!SaveModule`.

## Algorithm (ModuleExtractor.cs)
1. Candidates = OS module list (ClrMD `DataTarget.EnumerateModules`) ∪ every CLR's module list (`ClrRuntime.EnumerateModules`), keyed by image base.
   The CLR list catches assemblies the OS never "loaded" (flat-mapped, `Assembly.Load(byte[])`).
2. Headers are parsed through a zero-filled stream over dump memory (`DumpMemoryStream`).
3. Layout: `ClrModule.Layout` when the DAC knows it; otherwise probe where the `BSJB` metadata signature sits (RVA = image layout, file offset = flat).
4. Flat: copy bytes as-is. Image: copy headers, then each section from `VirtualAddress` to `PointerToRawData`.
5. Read page by page; missing pages are zero-filled and counted (never shift later data).
6. Undo base relocations when the header still holds the preferred base.

## Validation (Validator.cs)
PE parses, metadata parses, every method body readable; against the original file (same TimeDateStamp + SizeOfImage):
metadata identical, IL identical, read-only sections identical, whole file identical. Optional per-type decompilation and
`.csproj` export with ICSharpCode.Decompiler.

## Run
```
dotnet build -c Release
modx bench <dump> --out <dir> [--engines new,legacy,sos] [--truth-dir <dir>]... [--decompile none|app|all]
     [--export <name-substring>] [--cdb <cdb.exe> --sos <sos.dll>|clr] [--dac <dac path>] [--show-names]
```
`legacy` and `sos` run on Windows only. Legacy runs in a child process (it can crash with an access violation).
`summary.md` hashes non-framework module names unless `--show-names`.
