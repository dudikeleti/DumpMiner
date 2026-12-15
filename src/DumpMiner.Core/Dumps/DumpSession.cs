// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
    public DumpSummary Summary { get; }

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
                        _dac = DacProcess.TryCreate(Target.DataReader, Files, dacPath, runtime.ClrInfo.ModuleInfo.ImageBase, _verifyDac, out string? failure);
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
                    _nativeModules = new NativeModuleSet(Target, Files);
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
    /// <exception cref="InvalidDataException">The file is not a dump ClrMD can read, or it is damaged.</exception>
    /// <exception cref="ArgumentException"><see cref="DumpOpenOptions.Symbols"/> names a symbol server that cannot be used.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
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

        if (new FileInfo(fullPath).Length == 0)
        {
            throw new InvalidDataException("The dump file is empty.");
        }

        // Disposed in reverse order: the runtime, then the data target it reads from, then the store the target fetches files from.
        List<IDisposable> owned = [];
        try
        {
            var symbols = new SymbolStore(options.Symbols);
            owned.Add(symbols);
            var files = new SymbolStoreFileLocator(symbols, cancellationToken);
            var target = MachOThreadStates.LoadDump(fullPath, CreateTargetOptions(options, files));
            owned.Add(target);
            files.AllowServerLookupsUnder(target.ClrVersions.Select(clr => DacLocator.RuntimeInstallationRoot(clr.ModuleInfo.FileName)).OfType<string>());
            DumpOS os = DumpOS.From(target.DataReader.TargetPlatform);
            var locator = options.DacLocator ?? DacLocator.CreateDefault(symbols);

            DumpMemoryMap? map = DumpMemoryMap.Read(fullPath);
            var runtimes = new List<RuntimeSummary>();
            ClrRuntime? kept = null;
            string? keptDac = null;
            foreach (ClrInfo clr in target.ClrVersions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (RuntimeSummary summary, ClrRuntime? runtime) = OpenRuntime(target, clr, os, options, locator, map?.SavedRanges, cancellationToken);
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

            var dump = new DumpSummary(fullPath, os, target.DataReader.Architecture.ToString(), runtimes)
            {
                SymbolNotes = files.Notes,
                CapturedAt = DumpOrigin.CapturedAt(fullPath),
                EntryAssembly = DumpOrigin.EntryAssembly(target, kept),
            };
            return new DumpSession(dump, target, kept, keptDac, options.VerifyDacSignature, files, map, owned);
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
        exception is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException or BadImageFormatException;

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
        if (exception is OperationCanceledException or OutOfMemoryException or ObjectDisposedException)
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
    internal static string? ReadRuntimeStamp(IDataReader reader, ModuleInfo module)
    {
        const int PageSize = 4096;
        const long MaxScannedBytes = 64L * 1024 * 1024;
        Span<byte> buffer = stackalloc byte[PageSize + 256];
        ulong end = module.ImageBase + (ulong)Math.Clamp(module.ImageSize, 0, MaxScannedBytes);
        for (ulong page = module.ImageBase; page < end; page += PageSize)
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
        DataTarget target, ClrInfo clr, DumpOS os, DumpOpenOptions options, DacLocator locator, IReadOnlyList<(ulong Start, ulong End)>? fileRanges, CancellationToken cancellationToken)
    {
        RuntimeKind kind = clr.Flavor == ClrFlavor.Desktop ? RuntimeKind.Framework : RuntimeKind.Core;
        string modulePath = clr.ModuleInfo.FileName;
        string? version = kind == RuntimeKind.Core ? ProductVersion(modulePath) : null;
        var stamp = new Lazy<string?>(() => ReadRuntimeStamp(target.DataReader, clr.ModuleInfo));

        // ClrMD 4.2 reads the file version of a Linux runtime as 0.0; .NET 11 Linux dumps hold the runtime's stamp.
        string? fileVersion = clr.Version is { Major: > 0 } v ? v.ToString() : RuntimeBuildStamp.FileVersion(stamp.Value);

        DacLookup lookup;
        if (options.DacPath is not null)
        {
            var dac = new DacCandidate(Path.GetFullPath(options.DacPath), DacSource.UserSpecified, DacVerification.None);
            lookup = DacLookup.Found(dac, ["Using the DAC given by the user."]);
        }
        else
        {
            var identity = new ModuleIdentity(
                clr.BuildId.IsDefaultOrEmpty ? null : Convert.ToHexString(clr.BuildId.AsSpan()),
                clr.IndexTimeStamp,
                clr.IndexFileSize);
            lookup = locator.Locate(
                new DacRequest(os, kind, modulePath, identity)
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
                RuntimeOpenError.CrossPlatform => $"The dump was taken on {os}; analyse it on {os}.",
                RuntimeOpenError.CrossArchitecture => $"The dumped process is {target.DataReader.Architecture}; analyse it with DumpMiner running as {target.DataReader.Architecture}.",
                RuntimeOpenError.DacUnavailableOffline => "The DAC for this runtime build is not on this machine or in the symbol cache.",
                RuntimeOpenError.DacFetchFailed => "The DAC for this runtime build could not be downloaded, or its cached copy could not be used.",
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

            ulong heapBytes = 0;
            foreach (var segment in runtime.Heap.Segments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                heapBytes += segment.Length;
            }

            HeapCoverageResult heap = HeapCoverage.Measure(target.DataReader, runtime.Heap, fileRanges, cancellationToken);
            var summary = new RuntimeSummary(kind, version, fileVersion, modulePath, found, lookup.Notes, runtime.Threads.Length, heapBytes, heap.Coverage, heap.Walkable, runtime.Heap.IsServer, Error: null, ErrorCode: null);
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
