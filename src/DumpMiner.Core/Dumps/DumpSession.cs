// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Memory;
using DumpMiner.Native;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.Utilities;

namespace DumpMiner.Dumps;

/// <summary>An open dump and the first .NET runtime in it that could be opened, kept open for analysis.</summary>
public sealed partial class DumpSession : IDisposable
{
    private readonly List<IDisposable> _owned;
    private readonly Lock _ownedLock = new();
    private readonly string? _dacPath;
    private readonly bool _verifyDac;
    private bool _dacMade;
    private DacProcess? _dac;
    private NativeModuleSet? _nativeModules;

    private DumpSession(
        DumpSummary summary, DataTarget target, ClrRuntime? runtime, string? dacPath, bool verifyDac, SymbolStoreFileLocator files, DumpMemoryMap? memoryMap, List<IDisposable> owned)
    {
        Summary = summary;
        Target = target;
        Runtime = runtime;
        Files = files;
        MemoryMap = memoryMap;
        _dacPath = dacPath;
        _verifyDac = verifyDac;
        _owned = owned;
        _owned.Add(LargeArrays.KeepRoomFor(File.Exists(summary.Path) ? new FileInfo(summary.Path).Length : 0));
    }

    /// <summary>What the dump contains, including why runtimes could not be opened.</summary>
    public DumpSummary Summary { get; private set; }

    /// <summary>The first runtime that could be opened; <see langword="null"/> when none could.</summary>
    public ClrRuntime? Runtime { get; }

    /// <summary>
    /// What was fetched or refused for module images the dump lacks so far, including lookups made while the runtime
    /// is read after opening; <see cref="DumpSummary.SymbolNotes"/> has those made while opening.
    /// </summary>
    public IReadOnlyList<string> SymbolNotes => Files.Notes;

    /// <summary>Gets the open dump.</summary>
    internal DataTarget Target { get; }

    /// <summary>Gets the lookup the runtime reader uses for module files the dump lacks.</summary>
    internal SymbolStoreFileLocator Files { get; }

    /// <summary>Gets the address space as the dump file describes it; null when the file's index cannot be read.</summary>
    internal DumpMemoryMap? MemoryMap { get; }

    /// <summary>
    /// Gets whether the types of the files that <see cref="ProgramFiles.NotFound"/> lists have no fields here, since the
    /// runtime's own records of them cannot be read either.
    /// </summary>
    internal bool LacksFields { get; set; }

    /// <summary>Gets why <see cref="Dac"/> is null; null before it is first read, or when it is not null.</summary>
    internal string? DacFailure { get; private set; }

    /// <summary>
    /// Gets a second instance of the runtime's data access library, which reads IL offsets of native code, stack frames'
    /// arguments and the tier of code as debuggers read them, made on first use; null when no runtime was opened, the
    /// runtime is older than .NET 5, or the instance could not be made.
    /// </summary>
    internal DacProcess? Dac
    {
        get
        {
            lock (_ownedLock)
            {
                if (!_dacMade)
                {
                    _dacMade = true;
                    if (Runtime is not { } runtime || _dacPath is not { } dacPath)
                    {
                        DacFailure = "No runtime was opened.";
                    }
                    else if (MapsToStatementBefore(Summary.Runtimes.FirstOrDefault(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName)))
                    {
                        DacFailure = "The runtime is older than .NET 5, and DumpMiner does not use the library of such a runtime, which can map an instruction to the statement before it.";
                    }
                    else
                    {
                        _dac = DacProcess.TryCreate(Target.DataReader, DumpModules.Images(Target.DataReader, runtime), DumpModules.FlatImages(Target.DataReader, runtime, MemoryMap), Files, dacPath, runtime.ClrInfo.ModuleInfo.ImageBase, _verifyDac, out string? failure);
                        _dac?.BasicTypes = () => DacProcess.BasicTypesOf(runtime);
                        DacFailure = failure;
                    }

                    if (_dac is not null)
                    {
                        // Disposed first, before the runtime and the dump it reads.
                        _owned.Add(_dac);
                    }
                }

                return _dac;
            }
        }
    }

    /// <summary>
    /// Gets the dump's modules as native unwinding reads them, made on first use; their files are looked up as the
    /// runtime reader's are.
    /// </summary>
    internal NativeModuleSet NativeModules
    {
        get
        {
            lock (_ownedLock)
            {
                if (_nativeModules is null)
                {
                    _nativeModules = new NativeModuleSet(Target, MemoryMap, Files);
                    // Disposed first, before the dump it reads.
                    _owned.Add(_nativeModules);
                }

                return _nativeModules;
            }
        }
    }

    // Before .NET 5 the library's GetILOffsetsByAddress answers with the IL of the statement before the instruction, so
    // SOS reads those runtimes' maps itself. A runtime of unknown version is taken to be newer.
    private static bool MapsToStatementBefore(RuntimeSummary? runtime) =>
        runtime is { Kind: RuntimeKind.Framework }
        || (Version.TryParse((runtime?.Version ?? runtime?.FileVersion)?.Split('-', 2)[0], out Version? version) && version.Major < 5);

    /// <summary>Opens the dump at <paramref name="dumpPath"/> and its runtimes.</summary>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="DumpFileException">
    /// The file is empty or is not a dump, or it is shorter than its headers describe and what it holds cannot be read
    /// or holds no .NET runtime.
    /// </exception>
    /// <exception cref="InvalidDataException">The file is not a dump ClrMD can read, or it is damaged.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="DumpOpenOptions.Symbols"/> names a symbol server that cannot be used, or
    /// <see cref="DumpOpenOptions.ProgramFolder"/> is not a folder.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>
    /// A dump file shorter than its headers describe is opened without its runtimes, which report
    /// <see cref="RuntimeOpenError.DumpTruncated"/>: any read of the runtime could land in the missing part, and a dump
    /// cut by 1% was seen to name the wrong type in a diagnosis that read as complete.
    /// </remarks>
    /// <param name="dumpPath">Path of the dump.</param>
    /// <param name="options">How to find the DAC; defaults to <see cref="DumpOpenOptions"/>.</param>
    /// <param name="cancellationToken">
    /// Cancels downloads, both while the dump is opened and later, when the runtime reader fetches module images.
    /// </param>
    public static DumpSession Open(string dumpPath, DumpOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(dumpPath);
        options ??= new DumpOpenOptions();
        string fullPath = Path.GetFullPath(dumpPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The dump file does not exist.", fullPath);
        }

        ProgramFolder? program = null;
        if (options.ProgramFolder is { } programFolder)
        {
            program = ProgramFiles.Unusable(programFolder) is { } unusable
                ? throw new ArgumentException(unusable, nameof(options))
                : new ProgramFolder(Path.TrimEndingDirectorySeparator(Path.GetFullPath(programFolder)));
        }

        DumpTruncation? truncation = DumpFileCheck.Check(fullPath);

        // Disposed in reverse order: the runtime, then the data target it reads from, then the store the target fetches files from.
        List<IDisposable> owned = [];
        try
        {
            var symbols = new SymbolStore(options.Symbols);
            owned.Add(symbols);
            var files = new SymbolStoreFileLocator(symbols, cancellationToken, program);
            DataTargetOptions targetOptions = CreateTargetOptions(options, files);
            DataTarget target;
            DumpMemoryMap? map;
            ImmutableArray<ClrInfo> clrs;
            try
            {
                target = MachOThreadStates.LoadDump(fullPath, targetOptions);
                owned.Add(target);
                CoreNotes.LeaveOutOfMemory(target.DataReader);
                map = DumpMemoryMap.Read(fullPath);
                DumpModules.LeaveOutParts(target.DataReader, map);
                clrs = target.ClrVersions;
            }
            catch (Exception ex) when (truncation is not null && ex is not OperationCanceledException)
            {
                // Whatever ClrMD fails on in a file that is cut short, the missing part is the first thing to fix.
                throw Truncated(truncation, ex);
            }

            if (truncation is not null && clrs.IsEmpty)
            {
                throw Truncated(truncation, null);
            }

            string[] installations = [.. clrs.Select(clr => DacLocator.RuntimeInstallationRoot(clr.ModuleInfo.FileName)).OfType<string>()];
            files.SetDump(installations, target.EnumerateModules(), target.DataReader.Read);
            DumpOS os = DumpOS.From(target.DataReader.TargetPlatform);
            var locator = options.DacLocator ?? DacLocator.CreateDefault(symbols);

            var runtimes = new List<RuntimeSummary>();
            ClrRuntime? kept = null;
            string? keptDac = null;
            foreach (ClrInfo clr in clrs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (RuntimeSummary summary, ClrRuntime? runtime) = truncation is null
                    ? OpenRuntime(target, targetOptions, clr, os, options, locator, files, map, owned, cancellationToken)
                    : (Unopened(clr, truncation), null);
                runtimes.Add(summary);
                if (kept is null && runtime is not null)
                {
                    kept = runtime;
                    keptDac = summary.Dac?.Path;
                    owned.Add(runtime);
                }
                else
                {
                    runtime?.Dispose();
                }
            }

            FieldRecords? fields = null;
            if (kept is not null)
            {
                // Now also the assemblies that the dump does not list, as one of macOS does not.
                files.SetDump(installations, DumpModules.Images(target.DataReader, kept), target.DataReader.Read);
                StaticFlags.Assume(kept);

                // Before ClrMD asks for the types of a module or for the fields of a type, which it does once.
                fields = FieldRecords.Read(kept);
                if (fields is not null)
                {
                    owned.Add(fields);
                }
            }

            var dump = new DumpSummary(fullPath, os, target.DataReader.Architecture.ToString(), runtimes)
            {
                CapturedAt = DumpOrigin.CapturedAt(fullPath),
                EntryAssembly = DumpOrigin.EntryAssembly(target, kept),
            };
            var session = new DumpSession(dump, kept?.DataTarget ?? target, kept, keptDac, options.VerifyDacSignature, files, map, owned);
            if (kept is not null)
            {
                MetadataNames.Add(session, kept);
            }

            if (kept is not null && BasicTypeTable.IsMissing(kept) && session.Dac is { } dac)
            {
                BasicTypeTable.Supply(kept, dac);
            }

            ProgramFiles? programFiles = ProgramFiles.Read(session, cancellationToken);
            session.LacksFields = kept is not null && programFiles is { NotFound.Count: > 0 } && fields is not { AreReadable: true };
            session.Summary = dump with { ProgramFiles = programFiles, SymbolNotes = files.Notes };
            return session;
        }
        catch (Exception ex) when (ex is BadImageFormatException or EndOfStreamException)
        {
            DisposeAll(owned);
            throw new InvalidDataException($"The dump is damaged: {ex.Message}", ex);
        }
        catch (OutOfMemoryException ex) when (ex.InnerException is IOException)
        {
            // ClrMD's memory-mapped reader reports a read past the end of a cut-short file as running out of memory.
            DisposeAll(owned);
            throw new InvalidDataException($"The dump is damaged or cut short: a read inside it failed ({ex.InnerException.Message}).", ex);
        }
        catch
        {
            DisposeAll(owned);
            throw;
        }
    }

    private static DumpFileException Truncated(DumpTruncation truncation, Exception? inner) =>
        new(ErrorCode.DumpTruncated, truncation.Message, DumpFileException.TruncatedHint, inner);

    /// <summary>A runtime of a dump file that was cut short, which is not opened: its memory may be in the missing part.</summary>
    private static RuntimeSummary Unopened(ClrInfo clr, DumpTruncation truncation)
    {
        RuntimeKind kind = clr.Flavor == ClrFlavor.Desktop ? RuntimeKind.Framework : RuntimeKind.Core;
        string modulePath = clr.ModuleInfo.FileName;
        return new RuntimeSummary(
            kind,
            kind == RuntimeKind.Core ? ProductVersion(modulePath) : null,
            clr.Version is { Major: > 0 } version ? version.ToString() : null,
            modulePath,
            Dac: null,
            DacNotes: [],
            Threads: null,
            ManagedHeapBytes: null,
            ManagedHeapCoverage: null,
            ManagedHeapWalkable: null,
            IsServerGC: null,
            truncation.Message,
            RuntimeOpenError.DumpTruncated);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_ownedLock)
        {
            _dacMade = true;
            DisposeAll(_owned);
        }
    }

    /// <summary>
    /// Whether <paramref name="exception"/>, thrown while a dump was opened or read, means that the file cannot be
    /// used as a dump (it is not one, it is damaged, or it cannot be accessed), rather than a bug.
    /// </summary>
    public static bool IsUnreadable(Exception exception) =>
        exception is DumpFileException or InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException or BadImageFormatException
            or OutOfMemoryException { InnerException: IOException };

    /// <summary>The hint that goes with an error that <see cref="ClrMDFailure"/> names.</summary>
    public const string ClrMDFailureHint = "The dump is probably damaged; other reads of it may still work. If it is intact, please report this at https://github.com/dudikeleti/DumpMiner/issues.";

    /// <summary>
    /// Describes an exception that ClrMD threw while it read the dump, such as <c>ClrMD failed with
    /// NullReferenceException in ClrType.CacheFields</c>, or returns <see langword="null"/> for any other. ClrMD reads
    /// whatever the dump holds, so damaged metadata or memory makes it fail in ways it does not document: the dump cannot
    /// be read, which is not a DumpMiner bug. An ArgumentException or InvalidOperationException that a public ClrMD type
    /// throws itself, such as for a field name the type lacks or an object that is not valid, is DumpMiner's bug, and
    /// does not count; running out of memory or a disposed object is no sign of damage either.
    /// </summary>
    /// <remarks>
    /// The innermost frame outside the framework decides, so an exception that a collection throws on ClrMD's
    /// behalf counts as ClrMD's.
    /// </remarks>
    public static string? ClrMDFailure(Exception exception)
    {
        // ClrMD's memory-mapped reader reports a read past the end of a cut-short file as running out of memory.
        if (exception is OutOfMemoryException { InnerException: IOException })
        {
            return "ClrMD could not read a part of the dump file, which is cut short or damaged";
        }

        if (exception is OperationCanceledException or ObjectDisposedException || OutOfResources.What(exception) is not null)
        {
            return null;
        }

        bool thrownByClrMD = true;
        foreach (StackFrame frame in new StackTrace(exception, fNeedFileInfo: false).GetFrames())
        {
            if (frame.GetMethod() is not { DeclaringType: { } type } method)
            {
                continue;
            }

            if (type.Assembly == typeof(ClrRuntime).Assembly)
            {
                (Type source, string name) = Source(type, method);
                return thrownByClrMD && source.IsVisible && exception is ArgumentException or InvalidOperationException
                    ? null
                    : $"ClrMD failed with {exception.GetType().Name} in {source.Name.Split('`')[0]}.{name}";
            }

            if (!IsFramework(type.Assembly))
            {
                return null;
            }

            // ArgumentNullException.ThrowIfNull and its like throw for the method that calls them. Other framework
            // methods, also the throw helpers that inlining leaves right under a ClrMD frame, throw on ClrMD's behalf.
            thrownByClrMD &= type.IsSubclassOf(typeof(Exception));
        }

        return null;

        static bool IsFramework(Assembly assembly) =>
            assembly.GetName().Name is { } name && (name is "mscorlib" or "netstandard" or "System" || name.StartsWith("System.", StringComparison.Ordinal));

        // An iterator's, an async method's or a lambda's code runs in a type or method that the compiler generated and
        // named <Method>... after the method it came from.
        static (Type Type, string Method) Source(Type type, MethodBase method)
        {
            string name = Inside(method.Name) ?? method.Name;
            while (type.Name.StartsWith('<') && type.DeclaringType is { } outer)
            {
                name = Inside(type.Name) ?? name;
                type = outer;
            }

            return (type, name);
        }

        static string? Inside(string name) =>
            name.StartsWith('<') && name.TrimStart('<') is var inner && inner.IndexOf('>') is > 0 and var end ? inner[..end] : null;
    }

    /// <summary>
    /// The product version of a .NET runtime loaded from a shared framework folder,
    /// <c>.../shared/Microsoft.NETCore.App/&lt;version&gt;/</c>, or <see langword="null"/>.
    /// </summary>
    internal static string? ProductVersion(string runtimeModulePath) =>
        runtimeModulePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries) is [.., var framework, var version, _]
        && framework.Equals("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase)
        && ProductVersionPattern().IsMatch(version)
            ? version
            : null;

    [GeneratedRegex(@"^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$")]
    private static partial Regex ProductVersionPattern();

    /// <summary>
    /// Searches the runtime module's pages that the dump holds for its <see cref="RuntimeBuildStamp"/>. Heap dumps
    /// keep writable data, so the stamp is found when the runtime stores it there (.NET 11 on Linux does).
    /// </summary>
    internal static string? ReadRuntimeStamp(IDataReader reader, ModuleInfo module) => ReadRuntimeStamp(reader, module.ImageBase, module.ImageSize);

    internal static string? ReadRuntimeStamp(IDataReader reader, ulong imageBase, long imageSize)
    {
        const int PageSize = 4096;
        const long MaxScannedBytes = 64L * 1024 * 1024;
        Span<byte> buffer = stackalloc byte[PageSize + 256];
        ulong end = imageBase + (ulong)Math.Clamp(imageSize, 0, MaxScannedBytes);
        for (ulong page = imageBase; page < end; page += PageSize)
        {
            int read = reader.Read(page, buffer);
            if (read > 0 && RuntimeBuildStamp.TryFind(buffer[..read]) is { } stamp)
            {
                return stamp;
            }
        }

        return null;
    }

    // The memory-mapped reader maps the whole dump, which only a 64-bit address space can hold. It reads an 8 GB heap
    // about ten times faster than the default cached reader.
    private static DataTargetOptions CreateTargetOptions(DumpOpenOptions options, IFileLocator files) =>
        new() { VerifyDacOnWindows = options.VerifyDacSignature, FileLocator = files, UseLockFreeMemoryMapReader = Environment.Is64BitProcess };

    private static (RuntimeSummary Summary, ClrRuntime? Runtime) OpenRuntime(
        DataTarget target,
        DataTargetOptions targetOptions,
        ClrInfo clr,
        DumpOS os,
        DumpOpenOptions options,
        DacLocator locator,
        SymbolStoreFileLocator files,
        DumpMemoryMap? map,
        List<IDisposable> owned,
        CancellationToken cancellationToken)
    {
        RuntimeKind kind = clr.Flavor == ClrFlavor.Desktop ? RuntimeKind.Framework : RuntimeKind.Core;
        string modulePath = clr.ModuleInfo.FileName;
        string? version = kind == RuntimeKind.Core ? ProductVersion(modulePath) : null;
        var stamp = new Lazy<string?>(() => ReadRuntimeStamp(target.DataReader, clr.ModuleInfo));

        // ClrMD 4.2 reads the file version of a Linux runtime as 0.0; .NET 11 Linux dumps hold the runtime's stamp.
        string? fileVersion = clr.Version is { Major: > 0 } v ? v.ToString() : RuntimeBuildStamp.FileVersion(stamp.Value);

        var clrIdentity = new ModuleIdentity(
            clr.BuildId.IsDefaultOrEmpty ? null : Convert.ToHexString(clr.BuildId.AsSpan()),
            clr.IndexTimeStamp,
            clr.IndexFileSize);
        DacLookup lookup;
        if (options.DacPath is not null)
        {
            var dac = new DacCandidate(Path.GetFullPath(options.DacPath), DacSource.UserSpecified, DacVerification.None);
            lookup = DacLookup.Found(dac, ["Using the DAC given by the user."]);
        }
        else
        {
            lookup = locator.Locate(
                new DacRequest(os, kind, modulePath, clrIdentity)
                {
                    Architecture = target.DataReader.Architecture,
                    SymbolIndexes = DacIndexes.From(clr.DebuggingLibraries, os, locator.HostOS, locator.HostArchitecture),
                    ReadRuntimeStamp = () => stamp.Value,
                },
                cancellationToken);
        }

        (RuntimeSummary, ClrRuntime?) Failed(RuntimeOpenError error, string message) =>
            (new RuntimeSummary(kind, version, fileVersion, modulePath, lookup.Dac, lookup.Notes, null, null, null, null, null, message, error), null);

        if (lookup.Dac is not { } found)
        {
            var error = lookup.Error ?? throw new UnreachableException("A lookup without a DAC always has an error.");
            return Failed(error, error switch
            {
                RuntimeOpenError.CrossPlatform => $"The dump was taken on {os}, and no DAC that reads its runtime build runs on {locator.HostOS}; analyse it on {os}.",
                RuntimeOpenError.CrossArchitecture => $"The dumped process is {target.DataReader.Architecture}; analyse it with DumpMiner running as {target.DataReader.Architecture}.",
                RuntimeOpenError.DacUnavailableOffline => "The DAC for this runtime build is not on this machine or in the symbol cache.",
                RuntimeOpenError.DacFetchFailed => "The DAC for this runtime build could not be downloaded, or its cached copy could not be used.",
                RuntimeOpenError.RuntimeNotIdentified when !clrIdentity.IsKnown =>
                    "The dump does not record the runtime's build identity, so no DAC on this machine could be matched to it, and the symbol servers could not be asked for one.",
                RuntimeOpenError.RuntimeNotIdentified => "No runtime build on this machine matches the dump, and the dump records no key to ask the symbol servers for its DAC.",
                _ => "No DAC for this runtime build was found on this machine or on the symbol servers.",
            });
        }

        ClrRuntime? runtime = null;
        try
        {
            if (options.VerifyDacSignature && OperatingSystem.IsWindows() && !HasValidDacSignature(found.Path))
            {
                return Failed(RuntimeOpenError.DacSignatureRejected, $"The DAC {found.Path} failed the signature check that ClrMD requires.");
            }

            // ClrMD's version check is skipped: it compares against the runtime version, which ClrMD 4.2 reads as 0.0
            // from Linux dumps. Dac.Verification says how the DAC was matched instead, or that it was not (--dac).
            runtime = clr.CreateRuntime(found.Path, ignoreMismatch: true);
            ClrHeap? gcHeap = HeapOf(runtime);
            if (gcHeap is not null && WithWalkContexts(runtime, target, targetOptions, () => new NativeModuleSet(target, map, files), cancellationToken) is { } walked)
            {
                owned.Add(walked);
                runtime.Dispose();
                runtime = null;
                runtime = walked.ClrVersions.Single(c => c.ModuleInfo.ImageBase == clr.ModuleInfo.ImageBase).CreateRuntime(found.Path, ignoreMismatch: true);
                gcHeap = HeapOf(runtime);
            }

            if (gcHeap is null)
            {
                return Failed(
                    RuntimeOpenError.NoManagedHeap,
                    "The DAC opened the runtime but found no managed heap in it: either the runtime had not started, or not finished starting, when the dump was written, or the dump lacks or damages the runtime's memory.");
            }

            ulong heapBytes = 0;
            foreach (var segment in gcHeap.Segments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                heapBytes += segment.Length;
            }

            HeapCoverageResult heap = HeapCoverage.Measure(target.DataReader, gcHeap, map?.SavedRanges, cancellationToken);
            var summary = new RuntimeSummary(kind, version, fileVersion, modulePath, found, lookup.Notes, runtime.Threads.Count(static t => t.IsAlive), heapBytes, heap.Coverage, heap.Walkable, gcHeap.IsServer, Error: null, ErrorCode: null);
            ClrRuntime opened = runtime;
            runtime = null;
            return (summary, opened);
        }
        catch (Exception ex) when (ex is ClrDiagnosticsException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            return Failed(RuntimeOpenError.DacLoadFailed, ex.Message);
        }
        finally
        {
            // Still set only when the runtime is not handed to the caller.
            runtime?.Dispose();
        }
    }

    // Null when the DAC has no GC heap data or no System.Object type for the runtime, for which ClrMD throws: the DAC was loaded
    // and works, so the runtime, not the DAC, is what has no heap.
    private static ClrHeap? HeapOf(ClrRuntime runtime)
    {
        try
        {
            return runtime.Heap;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// The dump opened once more, where the runtime's library would walk the stack of a thread of <paramref name="runtime"/>
    /// with the wrong registers, or would walk one that the dump lost, or would not come back from a chain of one of its hash
    /// tables (see <see cref="WalkContextReader"/>); null when it does as it should.
    /// </summary>
    internal static DataTarget? WithWalkContexts(
        ClrRuntime runtime, DataTarget target, DataTargetOptions options, Func<NativeModuleSet> openModules, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<ulong, ulong> chainEnds = HashChains.Ends(runtime, cancellationToken);
        IReadOnlySet<uint> lostStacks = LostStacks.Find(runtime);
        IReadOnlyDictionary<uint, X64Registers> managedCallers = ManagedCallers.Find(runtime, lostStacks, openModules, cancellationToken);
        ThrowRegisters? throws = ThrowRegisters.Find(runtime, lostStacks, cancellationToken);
        return managedCallers.Count > 0 || throws is not null || lostStacks.Count > 0 || chainEnds.Count > 0 || LacksRegisters(runtime)
            ? MachOThreadStates.WithWalkContexts(target, managedCallers, throws, lostStacks, chainEnds, options)
            : null;
    }

    /// <summary>
    /// Whether the dump has no registers for a managed thread: one that a Windows dump does not list, since it started
    /// while the dump was written, that had exited on Linux or macOS, or whose registers a macOS core holds none of.
    /// </summary>
    private static bool LacksRegisters(ClrRuntime runtime)
    {
        byte[] context = new byte[ThreadRegisters.ContextSize];
        return runtime.Threads.Any(t => t is { IsAlive: true, OSThreadId: not 0 } && ThreadRegisters.Pointers(runtime.DataTarget.DataReader, t.OSThreadId, context) is null);
    }

    private static bool HasValidDacSignature(string dacPath)
    {
        bool valid = AuthenticodeUtil.VerifyDacDll(dacPath, out IDisposable? fileLock);
        fileLock?.Dispose();
        return valid;
    }

    private static void DisposeAll(List<IDisposable> owned)
    {
        for (int i = owned.Count - 1; i >= 0; i--)
        {
            owned[i].Dispose();
        }

        owned.Clear();
    }
}
