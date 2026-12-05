# Module extraction corpus

A reproducible, fully synthetic (no PII) set of processes and dumps for benchmarking `modx` module extraction:
the new ClrMD-based engine, the legacy `DumpMiner.Reader.dll` and SOS `!SaveModule` via cdb.

`generate.ps1` builds the sample apps in `src/`, runs each one, takes several kinds of dumps of the live process,
runs `modx bench <dump> --engines new,legacy,sos` on each and appends a row to `results.csv`.
`report.ps1` turns that into `results.md` (summary table + per-dump disagreement rows).
`results.md` in this folder is a snapshot of the first full run.

Nothing is written inside the repo: build output, dumps, bench output and tools go to `-WorkDir`
(default `%USERPROFILE%\modx-bench\corpus`). Dumps larger than `-KeepDumpMaxMB` (500) are deleted after their run.

## Cases

| case | runtime | process | what it loads |
|---|---|---|---|
| core10-x64 | .NET 10 x64 | console (`CoreApp`) | all load modes below |
| core10-x86 | .NET 10 x86 | console | same; also dumped with 64-bit tools on purpose (`dd64-full`, `pd64-ma`) |
| core8-x64 | .NET 8 x64 | console | same |
| core10-single | .NET 10 x64 | single-file publish | app, LibRef, LibR2R bundled inside the exe; originals in `_bundled-originals` |
| core10-2gb | .NET 10 x64 | console + 2.6 GB of live arrays | >2 GB dump (tests the legacy reader's size limits) |
| web10-x64 | .NET 10 x64 | ASP.NET Core Kestrel, 400 self-issued requests | LibRef + common load modes |
| win10-x64 | .NET 10 x64 | WinForms (invisible form, DataGridView) | LibRef + common load modes |
| fx-x64 / fx-x86 | .NET Framework 4.8 | console (`FxApp`) | normal ref, LoadFrom, Load(byte[]), AssemblyBuilder |
| fxwin-x64 | .NET Framework 4.8 | WinForms | same |
| fxmixed-x64 | .NET Framework 4.8 | console + C++/CLI mixed-mode `MixedLib.dll` (LoadFrom) | same + mixed-mode |
| aspnet-fx-x64 | .NET Framework 4.8 | System.Web hosted in-process (`ApplicationHost.CreateApplicationHost`), 300 requests | bin libs (shadow-copied), App_Code, Global.asax, .aspx (inline and CodeFile), .ashx, XmlSerializer, compiled Regex |
| iisexpress-fx-x64 **(admin)** | .NET Framework 4.8 | the same site under `iisexpress.exe`, 300 HTTP requests | same as above, real IIS Express worker |
| fx-ngen-x64 **(admin)** | .NET Framework 4.8 | `FxApp` after `ngen install` (uninstalled afterwards) | NGEN images of the app exe and LibRef |

Load modes in `CoreApp` (`src/Common/Loader.cs` + `src/CoreApp/Program.cs`):
normal reference (`LibRef`), ReadyToRun-compiled reference (`LibR2R`, replaced by a `PublishReadyToRun` build),
`Assembly.LoadFrom` from `plugins\` (`LibFrom`), `Assembly.Load(byte[])` (`LibBytes`, CLR-only: no OS module),
collectible `AssemblyLoadContext` kept alive (`LibAlcLive`) and one unloaded and collected before the dump (`LibAlcGone`),
and an `AssemblyBuilder` dynamic assembly (no PE image: reported by modx as a warning, never extracted).

## Dump kinds

| kind | tool | notes |
|---|---|---|
| dd-full / dd-heap / dd-mini | `dotnet-dump collect --type Full/Heap/Mini` | On Windows dotnet-dump writes the dump from its own process (MiniDumpWriteDump), so it also works for .NET Framework. For an x86 target it is run under x86 `dotnet` (`DOTNET_ROLL_FORWARD=Major`). |
| dd64-full, pd64-ma | x64 dotnet-dump / `procdump -64 -ma` on an x86 process | Deliberately wrong: a 64-bit (WOW64) view of a 32-bit process, what 64-bit Task Manager produces. No DAC can open it. |
| cdb-ma | `cdb .dump /ma` | cdb of the target's bitness |
| pd-ma / pd-mp / pd-mm | `procdump -ma` (full) / `-mp` (MiniPlus) / `-mm` (mini) | |

Default kinds: .NET Core cases `dd-full dd-heap dd-mini pd-ma`; .NET Framework cases `cdb-ma pd-ma pd-mp pd-mm dd-full dd-heap dd-mini`;
some cases override this in the `$cases` table.

## Prerequisites

- Windows x64, PowerShell 7, .NET 10 SDK; .NET 8 runtime (core8); x86 .NET 10 runtime (`winget install Microsoft.DotNet.Runtime.10 --architecture x86`) for x86 Core cases and the x86 modx build.
- Debugging Tools for Windows (`cdb.exe` x64 and x86). Found under Windows Kits by default, otherwise `-CdbDir <folder with x64\ and x86\>`.
- `-Phase setup` publishes modx x64 and x86 into `<WorkDir>\tools`, installs the `dotnet-dump` and `dotnet-sos` global tools,
  keeps SOS x64 and x86 side by side, and downloads ProcDump from Sysinternals (signature checked).
- fxmixed-x64: Visual Studio or Build Tools with the C++ and C++/CLI workload. Without the .NET Framework SDK there is no `mscoree.lib`;
  the build generates one from `src/MixedLib/mscoree.def`.
- Admin cases: an elevated shell. iisexpress-fx-x64 needs IIS Express 10: it is not in winget; install the official MSI
  (https://download.microsoft.com/download/C/E/8/CE8D18F5-D4C0-45B5-B531-ADECD637A1AA/iisexpress_amd64_en-US.msi, check its Authenticode signature)
  with `msiexec /i iisexpress_amd64_en-US.msi /qn /norestart`. fx-ngen-x64 runs `ngen install` before the run and `ngen uninstall` after it.

## Run

```powershell
pwsh .\generate.ps1 -Phase setup                     # once
pwsh .\generate.ps1                                  # build + run every non-admin case
pwsh .\generate.ps1 -Only fx-x64 -Kinds cdb-ma       # one case, one dump kind
pwsh .\generate.ps1 -Only iisexpress-fx-x64,fx-ngen-x64   # admin cases, from an elevated shell
pwsh .\report.ps1                                    # <WorkDir>\results.md
```

modx is run with `--no-verify-dac` (ClrMD rejects some genuine desktop DACs as "not properly signed"), `--show-names`
(everything is synthetic), `--legacy-exe <x64 modx>` (the legacy reader is x64-only, an x86 DAC needs an x86 modx)
and truth dirs: the case's build folder, `Program Files\dotnet\shared` (x64 and x86), `%WINDIR%\Microsoft.NET`, `%WINDIR%\assembly`
and, for the ASP.NET cases, the Temporary ASP.NET Files folders.

## Known skips and limits

- NGEN and IIS Express need admin; they are separate cases and are skipped in a non-elevated shell.
- `procdump -mp` (MiniPlus) wrote 0.2-1 MB dumps with no CLR data for every process tried: kept as a data point.
- The ASP.NET in-process host is not IIS (no w3wp/iisexpress, no integrated pipeline); iisexpress-fx-x64 covers that.
- Mini and heap dumps contain few or no image pages. SOS can look better there only because cdb maps the image from
  disk or the symbol server; those bytes do not come from the dump.
