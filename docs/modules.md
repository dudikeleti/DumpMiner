# Extracting modules

`dumpminer modules` lists the modules of a dump: the PE modules, which are the
assemblies the .NET runtime loaded and on Windows the native DLLs too, and on
Linux and macOS the native libraries, which are not PE files. With `--extract`
it writes the PE modules back as files, for a decompiler, a symbol lookup or a
comparison with what was deployed (see the limits below).

```shell
dumpminer modules crash.dmp                          # list the modules
dumpminer modules crash.dmp --extract out            # write every module into out/
dumpminer modules crash.dmp --extract out --name MyApp --json
```

## Which modules are listed

- On Windows, the operating system's loader list, plus the runtime's list, which
  also has assemblies loaded from a byte array.
- On Linux and macOS, the runtime's list. There is no PE loader there, so ClrMD
  reports every mapped file that is not a native library as a PE module: the
  runtime's second mapping of each assembly, symbol files, and memory-mapped data
  files. A mapping is kept only when its PE header is in the dump and the runtime
  does not list the same file.

Each module has the address it is loaded at (`imageBase`) and `sizeBytes`, the
size the dump's module list gives it, as `lm` prints it, or the runtime's size
for a module only the runtime lists. A module the runtime lists also has
`runtime`, what the runtime keeps of it, as SOS `clrmodules -v` prints it: its
`address` (`ModuleAddress`), `assemblyAddress`, `layout` (`Flat`, `Mapped` or
`Loaded`) and `sizeBytes` (`Size`: the file's size for a flat layout, the PE
header's `SizeOfImage` for the others). A file that several `AssemblyLoadContext`s
load is in memory once, but each of them has an assembly of its own: such a module
is listed once, with the first assembly's `runtime`, and `timesLoaded` says how
many there are. `clrmodules` prints each.

Modules the runtime lists without a PE image in memory, such as those generated
with `System.Reflection.Emit`, cannot be extracted; they are listed by name only,
under `modulesWithoutImage`.

When a runtime in the dump cannot be opened, the modules only it lists are
missing. The result is then incomplete and the exit code is 1.

## Native libraries

On Linux and macOS, the native code of the process is in files that are not PE
files: ELF files on Linux, Mach-O images on macOS. They are listed apart, under
`nativeLibraries`, by address, and `--extract` and `--image` do not read them. A
Windows dump has none there: its native DLLs are PE modules.

- On Linux, every ELF file the core's file table maps that starts with an ELF
  header in the dump: the executable that started the process (`dotnet` or the
  application's own host), the shared objects, and the dynamic loader
  (`ld-linux-x86-64.so.2`), which ClrMD does not list. Native stacks name its
  frames too, so a thread inside `dlopen` shows the whole call.
- On macOS, the Mach-O images ClrMD lists for the core.

Each library has its `name`, `path`, `imageBase`, `sizeBytes` (for an ELF file,
the span of its loadable segments in memory, the zero-filled `.bss` at the end
included, where `lm` prints the size of the file's mappings; for a Mach-O image,
that of its `__TEXT` segment), `format` (`elf` or `mach-o`) and:

- `buildId`: the ELF file's GNU build ID or the Mach-O image's UUID, in
  lowercase hexadecimal, null when the dump lacks it. It names the exact build:
  debuggers and symbol servers look files up by it.
- `version`: the file version the library stamps into itself as
  `@(#)Version`, as .NET's own native files do (`libcoreclr.so`, `libclrjit.so`,
  `libSystem.Native.so`, `libhostfxr.so`, the `dotnet` host and others), such
  as `11.0.26.53018`. A heap dump often lacks the read-only page that holds it;
  for .NET's own files the version is then read from the file at `path` on this
  machine, or in the program's folder, when its build ID is the same. DumpMiner reads no version of other
  libraries, which record it in forms of their own, if at all: theirs is null.

## Where the bytes come from

Each module is rebuilt from the dump's memory: the headers and every section are
copied to their place in the file. A module loaded from a byte array is copied as
it is. The file written is what the process ran, even when the file on disk has
changed since.

A rebuilt module can still differ from the file on disk, where the loader or the
module's own code wrote to its memory:

- **Relocated addresses.** A loader that maps a module away from its preferred
  address rewrites the addresses in it (base relocations). DumpMiner undoes that
  when the header still holds the preferred address. The Windows loader writes
  the new address into the header, so the preferred one is lost: a module that
  Windows relocated keeps its relocated addresses and header.
- **Converted headers.** A 64-bit .NET Framework process converts the headers of
  a 32-bit IL-only assembly (built for AnyCPU) to the 64-bit format (PE32+) when
  it loads it. The rebuilt file has the converted headers; its sections are the
  original ones.
- **Native code.** A native DLL, a mixed-mode assembly, or an assembly compiled
  ahead of time (NGen, or ReadyToRun, as most assemblies of .NET itself are)
  writes its data sections and import cells while it runs, so those parts of the
  rebuilt file hold the process's values. In a ReadyToRun image only the data
  section differs: its IL and metadata are the original ones. A composite
  ReadyToRun build keeps the native code of several assemblies in one image, and
  only that image is written to; the assemblies themselves stay the original
  files. When you need the original bytes of a module with native code, take the
  file of the same build from the machine that ran the process.

An assembly with no native code differs at most in the first two ways.

A dump often lacks some of a module's pages: heap dumps and minidumps leave out
pages that the process never changed, because they can be read from the file.
DumpMiner then looks for the same build (PE timestamp and image size), in order:

1. The file at the path recorded in the dump, on this machine.
2. The folder with the program's files, when `--program` names one
   ([A dump from another computer](dump-access.md#a-dump-from-another-computer)).
3. The symbol cache.
4. The symbol servers, only for files directly in a runtime version folder of a
   .NET installation recorded in the dump. The names of the application's own
   modules never leave the machine. When a server has the build for another system
   under the same key, the right one comes from Microsoft's package of the runtime
   on nuget.org ([Opening dumps](dump-access.md#options)).

One build can have several copies that differ only in their Authenticode
signature: the one Microsoft's symbol server holds is often signed apart from the
one in an installer or a package. The code, the metadata and the data are the
same; the header's checksum and the signature are the copy's own. `notes` says so
when the file's checksum is not the one in the dump.

If none has it, the missing pages are written as zeros and counted in
`pagesMissing`, so later data never shifts. Such a file is incomplete.

Heap dumps that the .NET runtime writes on Windows (`DOTNET_DbgMiniDumpType=2` on
a crash, or a heap dump requested through its diagnostics port) do not hold the
modules' headers, so no module can be rebuilt from them and every file comes from
the list above. Extract the application's own modules from such a dump on the
machine that wrote it, or name the folder with the program's files, or take a full
dump.

`--offline`, `--symbol-server` and `--symbol-cache` work as for
[opening dumps](dump-access.md).

## What a module's file says about itself

`modules --image` (the `image` argument of the MCP tool `list_modules`, the
`image` parameter of the engine's `modules` method, and **About its file** in
the desktop app's Modules view) reads what each listed module's file says about
itself, as `dumpbin /headers /imports /exports`, `corflags` and WinDbg's
`lmv m` read a file:

- **PE headers**: format (PE32 or PE32+), machine, time stamp, characteristics,
  subsystem, DLL characteristics (ASLR, DEP, Control Flow Guard), linker
  version, the header's ImageBase, size of the image, checksum, entry point and
  the sections. A ReadyToRun image built for another operating system has its
  machine value XORed with that system's value (0x7B79 for Linux), as the
  runtime's `pedecoder.h` defines; `machineTargetOS` names it.
- **CLI header** of a .NET assembly: its version and flags (`ILONLY`,
  `32BITREQUIRED`, `32BITPREFERRED`, `STRONGNAMESIGNED`, `NATIVE_ENTRYPOINT`,
  …), the metadata version string, the entry point token and the size of the
  strong-name signature.
- **ReadyToRun header**: version, flags, whether the image is composite or
  points to the composite image that holds its code, and the compiler that
  wrote it.
- **Assembly identity** from the metadata: name, version, culture, public key
  token, and the assembly attributes the .NET SDK writes: file version,
  informational version (and the commit after its `+`), repository, target
  framework, configuration, company and product.
- **Debug directory**: each entry with its type and version; the PDB's path, ID
  and age, and whether it is a portable PDB; a PDB checksum; a deterministic
  build; an embedded PDB; the ReadyToRun perf map.
- **Signature, imports and exports**: whether the header points to an
  Authenticode certificate table, the DLLs and number of functions imported,
  and the number of functions exported, and of those by name.
- **Version resource**: the fixed file and product versions, the file flags and
  the strings of the first string table.

Each part is read from the module's image in the dump first. A part whose pages
the dump lacks is looked for in a file of the same build, as
[above](#where-the-bytes-come-from); `source` and `sourcePath` say which file
was read, and `notes` what the dump lacked. Linux and macOS dumps often lack
pages that the process never touched, such as an assembly's version resource or
the string a ReadyToRun header points to, so their modules are often read from a
file. When that file is another copy of the build, with another checksum, the
headers and the signature shown are still the dump's, and `notes` says so. A part
that neither has is listed in `missing` and not shown.

A loaded image never holds the Authenticode signature: the loader does not map
the certificate table into memory. For a module read from the dump,
`signature.held` is `false` and only the header's pointer to the table is
known. DumpMiner never checks a signature, read from a file or not. The header's
ImageBase of a module that Windows relocated is the address it is loaded at
([above](#where-the-bytes-come-from)).

dotnet-dump's `modules -v` prints each module's file version and PDB from the
same bytes; the tests compare them with DumpMiner's on the corpus
dumps. Only PE files are read: ELF and Mach-O modules are not listed.

## Signatures

The loader never maps an Authenticode signature into memory, so a module rebuilt
from a loaded image has none, even when the original file is signed. Its header
still points to the signature. `signatureOmitted` is `true` for such a file. A
module loaded from a byte array keeps its signature when the dump holds it.

## Output folder

`--extract` writes only into a new or empty folder: module names come from the
dump, so files are created, never replaced. The MCP server's `extract_modules`
tool, offered only when the server runs with `--write-files-to <folder>`, and the
engine's `extract` method write the same files; the tool writes each call into a
new folder inside that folder ([Serving AI agents over MCP](mcp.md#tools)). A name that is not valid on every
operating system is made valid. Two modules with the same file name get the
second one's address in its name. When a runtime maps the same file twice, it is
written once.

## JSON

`--json` writes the modules, the result of each extraction and the dump summary
([`module-report.schema.json`](../schemas/1.3/module-report.schema.json)). An
extraction is complete (`isComplete`) when a file was written and none of it is
zeros in place of missing pages. `dataWrittenByProcess` is `true` when the file
was rebuilt from a mapped module with native code, so that parts of it hold the
process's values (see [where the bytes come from](#where-the-bytes-come-from)),
and `null` when the module's CLI header is not in the dump or is not valid. Its
`notes` say where the file came from and what was looked for; the dump
summary's `symbolNotes` include the lookups made while extracting. A module that
could not be rebuilt from the dump or found elsewhere has an `error`, and the
other modules are still extracted. A file that cannot be written stops the
command with the error `output-not-writable`. With `--image`, `images` holds what
each module's file says about itself
([above](#what-a-modules-file-says-about-itself)).
