// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;
using DumpMiner.Symbols;

namespace DumpMiner.Dumps;

/// <summary>Operating system a dump was taken on.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DumpOS>))]
public enum DumpOS
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Windows.</summary>
    Windows,

    /// <summary>Linux.</summary>
    Linux,

    /// <summary>macOS.</summary>
    [JsonStringEnumMemberName("macos")]
    MacOS,
}

/// <summary>Kind of CLR found in a dump.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RuntimeKind>))]
public enum RuntimeKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>.NET (Core), .NET 5 and later.</summary>
    Core,

    /// <summary>.NET Framework.</summary>
    Framework,
}

/// <summary>Where a DAC was found.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DacSource>))]
public enum DacSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Path given by the user.</summary>
    UserSpecified,

    /// <summary>The runtime directory recorded in the dump exists on this machine and holds the same runtime build.</summary>
    RuntimeDirectory,

    /// <summary>A runtime installed on this machine is the same build as the dumped runtime.</summary>
    InstalledRuntime,

    /// <summary>The symbol cache, from an earlier download or copied there by the user.</summary>
    SymbolCache,

    /// <summary>Downloaded from a symbol server during this lookup.</summary>
    SymbolServer,
}

/// <summary>How a DAC was matched to the dumped runtime.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DacVerification>))]
public enum DacVerification
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Not verified: the user chose the DAC.</summary>
    None,

    /// <summary>The DAC, or the runtime library next to it, has the same build identity as recorded in the dump.</summary>
    BuildIdentity,

    /// <summary>
    /// The DAC carries the same version and source commit stamp as the dumped runtime, read from the dump or from the
    /// runtime binary that has the dumped build identity.
    /// </summary>
    SameVersionAndCommit,

    /// <summary>
    /// A symbol server indexes the DAC under the dumped runtime's build identity, and the file is a complete library
    /// for this machine, but nothing else ties it to the runtime: the runtime's version stamp was not available.
    /// </summary>
    SymbolServerIndex,
}

/// <summary>Why a runtime in a dump could not be opened.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RuntimeOpenError>))]
public enum RuntimeOpenError
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The dump comes from another operating system, and no DAC that reads it runs on this machine's.</summary>
    CrossPlatform,

    /// <summary>The dumped process has another architecture, and no DAC for it runs in this process.</summary>
    CrossArchitecture,

    /// <summary>No DAC for the runtime build exists on this machine, and the symbol servers that were asked do not have it.</summary>
    DacNotFound,

    /// <summary>The DAC is not on this machine or in the symbol cache, and symbol servers may not be used.</summary>
    DacUnavailableOffline,

    /// <summary>
    /// A symbol server could not be reached or sent a file that failed verification, or a cached copy could not be
    /// trusted or replaced.
    /// </summary>
    DacFetchFailed,

    /// <summary>The DAC failed the Windows signature check.</summary>
    DacSignatureRejected,

    /// <summary>A DAC was found but the runtime could not be opened with it.</summary>
    DacLoadFailed,

    /// <summary>
    /// The dump file is shorter than its own headers describe, as when a copy or download stopped early, so the memory
    /// the runtime is read from may be missing. The runtime is not opened, and no DAC is looked for.
    /// </summary>
    DumpTruncated,

    /// <summary>
    /// The dump does not record which build of the runtime it holds: no build identity that a runtime on this machine
    /// matches, and no key to ask the symbol servers for its DAC, so the symbol servers were not asked. A damaged dump
    /// is the usual cause.
    /// </summary>
    RuntimeNotIdentified,

    /// <summary>
    /// The DAC opened the runtime but found no managed heap in it: the runtime had not started, or not finished starting,
    /// when the dump was written, or the dump lacks or damages the runtime's memory. The DAC answers both alike.
    /// </summary>
    NoManagedHeap,
}

/// <summary>Describes the runtime in a dump that needs a DAC.</summary>
/// <param name="OS">Operating system the dump was taken on.</param>
/// <param name="Kind">Kind of runtime.</param>
/// <param name="RuntimeModulePath">Path of the runtime library as recorded in the dump.</param>
/// <param name="Identity">Build identity of the runtime library in the dump.</param>
public sealed record DacRequest(DumpOS OS, RuntimeKind Kind, string RuntimeModulePath, ModuleIdentity Identity)
{
    /// <summary>Gets the architecture of the dumped process, or <see langword="null"/> when it is not known.</summary>
    public Architecture? Architecture { get; init; }

    /// <summary>Gets the symbol server keys under which a DAC for this runtime can be published, in order of preference.</summary>
    public IReadOnlyList<DacIndex> SymbolIndexes { get; init; } = [];

    /// <summary>
    /// Gets a function that reads the runtime's version stamp (<c>@(#)Version ...</c>) from the dump, or returns
    /// <see langword="null"/> when the dump lacks the memory that holds it. It is called only when a DAC indexed under
    /// the runtime has to be checked.
    /// </summary>
    public Func<string?> ReadRuntimeStamp { get; init; } = static () => null;
}

/// <summary>A symbol server key for a DAC.</summary>
/// <param name="Key">The key.</param>
/// <param name="Identity">
/// The DAC's own build identity when the key is made of it, or <see langword="null"/> when the key is made of the
/// runtime's identity and the DAC can only be checked for format and architecture.
/// </param>
public sealed record DacIndex(SymbolKey Key, ModuleIdentity? Identity);

/// <summary>A DAC chosen for a dump.</summary>
/// <param name="Path">Full path of the DAC library.</param>
/// <param name="Source">Where it was found.</param>
/// <param name="Verification">How it was matched to the dumped runtime.</param>
public sealed record DacCandidate(string Path, DacSource Source, DacVerification Verification);

/// <summary>Result of a DAC search: either a DAC or the reason there is none.</summary>
public sealed record DacLookup
{
    private DacLookup(DacCandidate? dac, RuntimeOpenError? error, IReadOnlyList<string> notes)
    {
        Dac = dac;
        Error = error;
        Notes = notes;
    }

    /// <summary>Gets the DAC to use, or <see langword="null"/> when none was found.</summary>
    public DacCandidate? Dac { get; }

    /// <summary>Gets why no DAC was found, or <see langword="null"/> when one was.</summary>
    public RuntimeOpenError? Error { get; }

    /// <summary>Gets what was checked and why candidates were rejected, for diagnostics.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>A search that found <paramref name="dac"/>.</summary>
    public static DacLookup Found(DacCandidate dac, IReadOnlyList<string> notes)
    {
        ArgumentNullException.ThrowIfNull(dac);
        return new DacLookup(dac, null, notes);
    }

    /// <summary>A search that found no DAC, because of <paramref name="error"/>.</summary>
    public static DacLookup Failed(RuntimeOpenError error, IReadOnlyList<string> notes) => new(null, error, notes);
}

/// <summary>
/// Finds the DAC (data access component) that matches the runtime in a dump: on this machine first, then on
/// symbol servers.
/// </summary>
/// <remarks>
/// A DAC must be the exact build of the dumped runtime. A local candidate is accepted only when the runtime library
/// in the same directory has the same build identity (GNU build ID, Mach-O UUID or PE timestamp and size) as
/// the runtime recorded in the dump. Version numbers are not used: ClrMD 4.2 reports 0.0 for .NET runtimes in
/// Linux dumps, and a DAC from a different build can return corrupt data instead of failing. A dump of another operating
/// system is read with a DAC from a symbol server alone, as only there a DAC is built for one system to read another.
/// </remarks>
public sealed class DacLocator
{
    private const string SharedFrameworkDirectory = "Microsoft.NETCore.App";

    private readonly IReadOnlyList<string> _installRoots;
    private readonly SymbolStore? _symbols;
    private readonly Func<string, ModuleIdentity?> _readIdentity;
    private readonly DumpOS _hostOS;
    private readonly Architecture _hostArchitecture;

    /// <summary>Creates a locator.</summary>
    /// <param name="installRoots">.NET installation roots to search (folders that contain <c>shared/</c>).</param>
    /// <param name="symbols">Symbol store to download DACs from, or <see langword="null"/> to search this machine only.</param>
    /// <param name="hostOS">Operating system of this machine; defaults to the current one.</param>
    /// <param name="hostArchitecture">Architecture of this process, which a DAC must be built for; defaults to the current one.</param>
    /// <param name="readIdentity">Reads a module identity from a path; defaults to <see cref="ModuleIdentityReader.TryRead(string)"/>.</param>
    public DacLocator(
        IReadOnlyList<string> installRoots,
        SymbolStore? symbols = null,
        DumpOS? hostOS = null,
        Architecture? hostArchitecture = null,
        Func<string, ModuleIdentity?>? readIdentity = null)
    {
        ArgumentNullException.ThrowIfNull(installRoots);
        _installRoots = installRoots;
        _symbols = symbols;
        _hostOS = hostOS ?? DumpOS.Current;
        _hostArchitecture = hostArchitecture ?? RuntimeInformation.ProcessArchitecture;
        _readIdentity = readIdentity ?? ModuleIdentityReader.TryRead;
    }

    /// <summary>Creates a locator that searches the usual .NET installation folders of this machine, then <paramref name="symbols"/>.</summary>
    public static DacLocator CreateDefault(SymbolStore? symbols = null) => new(DefaultInstallRoots(), symbols);

    /// <summary>Gets the operating system of the machine the DAC must run on.</summary>
    public DumpOS HostOS => _hostOS;

    /// <summary>Gets the architecture the DAC must be built for.</summary>
    public Architecture HostArchitecture => _hostArchitecture;

    /// <summary>Searches for a DAC that matches <paramref name="request"/>.</summary>
    /// <param name="request">The dumped runtime.</param>
    /// <param name="cancellationToken">Cancels downloads.</param>
    public DacLookup Locate(DacRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = new List<string>();

        // The DAC in a runtime's folder runs on that runtime's system. For its Linux builds of .NET, Microsoft also publishes
        // a DAC that runs on Windows, indexed under the Linux runtime.
        bool crossPlatform = request.OS != _hostOS;
        if (crossPlatform && request.SymbolIndexes.Count == 0)
        {
            notes.Add($"The dump was taken on {request.OS}; a {request.OS} DAC cannot be loaded on {_hostOS}, and ClrMD knows no {_hostOS} DAC for that runtime.");
            return DacLookup.Failed(RuntimeOpenError.CrossPlatform, notes);
        }

        // A local runtime of the dumped architecture can be the same build, but its DAC cannot be loaded into this
        // process; only a DAC built for this architecture can read the dump, and such DACs come from symbol servers.
        bool crossArchitecture = request.Architecture is { } architecture && architecture != HostArchitecture;
        if (crossArchitecture && request.SymbolIndexes.Count == 0)
        {
            notes.Add($"The dumped process is {request.Architecture}; DumpMiner runs as {HostArchitecture}, and ClrMD knows no {HostArchitecture} DAC for that runtime.");
            return DacLookup.Failed(RuntimeOpenError.CrossArchitecture, notes);
        }

        if (!crossPlatform && !crossArchitecture && LocateLocal(request, notes) is { } local)
        {
            return DacLookup.Found(local, notes);
        }

        return LocateOnSymbolServers(request, notes, cancellationToken);
    }

    private DacCandidate? LocateLocal(DacRequest request, List<string> notes)
    {
        if (!request.Identity.IsKnown)
        {
            notes.Add("The dump does not record a build identity for the runtime, so no local DAC can be verified.");
            return null;
        }

        string runtimeFile = FileName(request.RuntimeModulePath);
        string dacFile = DacFileName(request.OS, request.Kind);

        // The path comes from the dump. A network path would make this lookup contact a remote machine.
        string? recordedDirectory = DirectoryName(request.RuntimeModulePath);
        if (recordedDirectory is not null && IsLocalPath(recordedDirectory) && TryDirectory(recordedDirectory, runtimeFile, dacFile, request.Identity, notes) is { } recorded)
        {
            return new DacCandidate(recorded, DacSource.RuntimeDirectory, DacVerification.BuildIdentity);
        }

        if (request.Kind == RuntimeKind.Core)
        {
            foreach (string directory in InstalledSharedFrameworks())
            {
                if (TryDirectory(directory, runtimeFile, dacFile, request.Identity, notes) is { } installed)
                {
                    return new DacCandidate(installed, DacSource.InstalledRuntime, DacVerification.BuildIdentity);
                }
            }
        }

        notes.Add("No runtime build on this machine matches the dump.");
        return null;
    }

    private DacLookup LocateOnSymbolServers(DacRequest request, List<string> notes, CancellationToken cancellationToken)
    {
        if (_symbols is null)
        {
            notes.Add("Symbol servers are not used.");
            return DacLookup.Failed(RuntimeOpenError.DacUnavailableOffline, notes);
        }

        if (request.SymbolIndexes.Count == 0)
        {
            notes.Add("The dump records no symbol server key for this runtime's DAC, so the symbol servers were not asked.");
            return DacLookup.Failed(RuntimeOpenError.RuntimeNotIdentified, notes);
        }

        ModuleFormat format = _hostOS.NativeModuleFormat;
        string? runtimeStamp = null;
        bool stampSearched = false;
        bool offline = true, failed = false;
        foreach (DacIndex index in request.SymbolIndexes)
        {
            SymbolFileCheck check = SymbolFileChecks.Module(format, _hostArchitecture, index.Identity);
            if (index.Identity is null)
            {
                if (!stampSearched)
                {
                    runtimeStamp = request.ReadRuntimeStamp() ?? FetchRuntimeStamp(request, notes, cancellationToken);
                    stampSearched = true;
                }

                check = WithStamp(check, runtimeStamp);
            }

            var result = _symbols.Fetch(index.Key, check, cancellationToken);
            notes.AddRange(result.Notes);
            if (result.Path is { } path)
            {
                var source = result.Status == SymbolFetchStatus.Cached ? DacSource.SymbolCache : DacSource.SymbolServer;
                var verification = index.Identity is not null ? DacVerification.BuildIdentity
                    : runtimeStamp is not null ? DacVerification.SameVersionAndCommit
                    : DacVerification.SymbolServerIndex;
                return DacLookup.Found(new DacCandidate(path, source, verification), notes);
            }

            offline &= result.Status == SymbolFetchStatus.NotCachedOffline;
            failed |= result.Status == SymbolFetchStatus.Failed;
        }

        RuntimeOpenError error = offline ? RuntimeOpenError.DacUnavailableOffline
            : failed ? RuntimeOpenError.DacFetchFailed
            : RuntimeOpenError.DacNotFound;

        // Few builds have a DAC published that reads a process of another system or architecture, so a DAC missing for such
        // a dump is no sign of an unpublished build or a damaged dump.
        if (error == RuntimeOpenError.DacNotFound)
        {
            if (request.OS != _hostOS)
            {
                notes.Add($"The symbol servers have no DAC that runs on {_hostOS} and reads this build's {request.OS} runtime.");
                error = RuntimeOpenError.CrossPlatform;
            }
            else if (request.Architecture is { } architecture && architecture != HostArchitecture)
            {
                notes.Add($"The symbol servers have no DAC that runs as {HostArchitecture} and reads this build's {architecture} runtime.");
                error = RuntimeOpenError.CrossArchitecture;
            }
        }

        return DacLookup.Failed(error, notes);
    }

    /// <summary>
    /// Fetches the runtime binary that has the dumped build identity and returns its version stamp, so a DAC indexed
    /// under the runtime can be checked against it.
    /// </summary>
    private string? FetchRuntimeStamp(DacRequest request, List<string> notes, CancellationToken cancellationToken)
    {
        if (_symbols is null || SymbolKey.TryNormalizeFileName(request.RuntimeModulePath) is null)
        {
            return null;
        }

        ModuleIdentity identity = request.Identity;
        SymbolKey? runtimeKey = (request.OS, identity) switch
        {
            (DumpOS.Windows, { TimeStamp: not 0, ImageSize: not 0 }) => SymbolKey.ForPE(request.RuntimeModulePath, identity.TimeStamp, identity.ImageSize),
            (not DumpOS.Windows, { BuildId: { Length: > 0 } buildId }) => SymbolKey.ForBuildId(request.OS, request.RuntimeModulePath, Convert.FromHexString(buildId), ofRuntime: false),
            _ => null,
        };
        if (runtimeKey is not { } key)
        {
            return null;
        }

        var result = _symbols.Fetch(key, SymbolFileChecks.Module(request.OS.NativeModuleFormat, build: identity), cancellationToken);
        notes.AddRange(result.Notes);
        string? stamp = result.Path is { } path ? RuntimeBuildStamp.TryRead(path) : null;
        if (stamp is null)
        {
            notes.Add("The runtime's version stamp is not available, so a DAC indexed under the runtime can only be matched by its symbol server key.");
        }

        return stamp;
    }

    private static SymbolFileCheck WithStamp(SymbolFileCheck check, string? runtimeStamp) => runtimeStamp is null ? check : path =>
        check(path) ?? (RuntimeBuildStamp.TryRead(path) is var stamp && stamp == runtimeStamp
            ? null
            : $"built as '{stamp ?? "(no version stamp)"}', the dumped runtime is '{runtimeStamp}'.");

    /// <summary>Returns the DAC file name for a runtime.</summary>
    public static string DacFileName(DumpOS os, RuntimeKind kind) => (os, kind) switch
    {
        (DumpOS.Windows, RuntimeKind.Framework) => "mscordacwks.dll",
        (DumpOS.Windows, _) => "mscordaccore.dll",
        (DumpOS.MacOS, _) => "libmscordaccore.dylib",
        _ => "libmscordaccore.so",
    };

    /// <summary>Returns the .NET installation roots that exist on this machine, most specific first.</summary>
    public static IReadOnlyList<string> DefaultInstallRoots()
    {
        var roots = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return;
            }

            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!roots.Contains(full, StringComparer.Ordinal))
            {
                roots.Add(full);
            }
        }

        Add(Environment.GetEnvironmentVariable("DOTNET_ROOT"));

        // The runtime running this process: <root>/shared/Microsoft.NETCore.App/<version>/
        string? runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (!string.IsNullOrEmpty(runtimeDirectory))
        {
            Add(Path.Combine(runtimeDirectory, "..", "..", ".."));
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            Add("/usr/local/share/dotnet");
        }
        else
        {
            Add("/usr/share/dotnet");
            Add("/usr/lib/dotnet");
            Add("/usr/lib64/dotnet");
        }

        Add(Path.Combine(home, ".dotnet"));
        return roots;
    }

    private IEnumerable<string> InstalledSharedFrameworks()
    {
        foreach (string root in _installRoots)
        {
            string shared = Path.Combine(root, "shared", SharedFrameworkDirectory);
            if (!Directory.Exists(shared))
            {
                continue;
            }

            foreach (string version in Directory.EnumerateDirectories(shared).Order(StringComparer.Ordinal))
            {
                yield return version;
            }
        }
    }

    private string? TryDirectory(string directory, string runtimeFile, string dacFile, ModuleIdentity expected, List<string> notes)
    {
        string runtimePath = Path.Combine(directory, runtimeFile);
        string dacPath = Path.Combine(directory, dacFile);
        if (!File.Exists(runtimePath) || !File.Exists(dacPath))
        {
            return null;
        }

        if (expected.Matches(_readIdentity(runtimePath)))
        {
            notes.Add($"Matched the runtime build in {directory}.");
            return dacPath;
        }

        notes.Add($"Skipped {directory}: a different runtime build.");
        return null;
    }

    /// <summary>Returns the file name of a path recorded in a dump, which can use either separator.</summary>
    internal static string FileName(string path)
    {
        int separator = path.AsSpan().LastIndexOfAny('/', '\\');
        return separator < 0 ? path : path[(separator + 1)..];
    }

    /// <summary>Returns the directory of a path recorded in a dump, which can use either separator.</summary>
    internal static string? DirectoryName(string path)
    {
        int separator = path.AsSpan().LastIndexOfAny('/', '\\');
        return separator <= 0 ? null : path[..separator];
    }

    /// <summary>
    /// Returns the folder of the installation that holds the runtime recorded at <paramref name="runtimeModulePath"/>:
    /// <c>shared</c> of a .NET installation, or <c>Microsoft.NET</c> for .NET Framework. Returns
    /// <see langword="null"/> for any other layout, such as a self-contained app, whose runtime folder also holds the
    /// app. Only the runtime version folders in it hold Microsoft's files alone; see <see cref="IsRuntimeFile"/>.
    /// </summary>
    internal static string? RuntimeInstallationRoot(string runtimeModulePath)
    {
        if (DirectoryName(runtimeModulePath) is not { } versionDirectory
            || DirectoryName(versionDirectory) is not { } frameworkDirectory
            || DirectoryName(frameworkDirectory) is not { } root)
        {
            return null;
        }

        string framework = FileName(frameworkDirectory);
        string rootName = FileName(root);
        bool dotnet = framework.Equals(SharedFrameworkDirectory, StringComparison.OrdinalIgnoreCase) && rootName.Equals("shared", StringComparison.OrdinalIgnoreCase);
        bool netFramework = (framework.Equals("Framework", StringComparison.OrdinalIgnoreCase) || framework.Equals("Framework64", StringComparison.OrdinalIgnoreCase))
            && rootName.Equals("Microsoft.NET", StringComparison.OrdinalIgnoreCase);
        return dotnet || netFramework ? root : null;
    }

    /// <summary>
    /// Returns whether a path recorded in a dump is a file directly in a runtime version folder of
    /// <paramref name="installation"/>, a folder that <see cref="RuntimeInstallationRoot"/> returned:
    /// <c>shared/Microsoft.*/&lt;version&gt;</c>, or <c>Microsoft.NET/Framework*/&lt;version&gt;</c>; or what starts an app
    /// with the .NET installation: its <c>dotnet</c> program and its <c>hostfxr</c> library, in <c>host/fxr/&lt;version&gt;</c>.
    /// Other folders of an installation hold application assemblies too: the global assembly cache, and ASP.NET's copies of
    /// web apps.
    /// </summary>
    internal static bool IsRuntimeFile(string path, string installation)
    {
        if (FileName(installation).Equals("shared", StringComparison.OrdinalIgnoreCase) && IsHostFile(path, DirectoryName(installation)))
        {
            return true;
        }

        if (DirectoryName(path) is not { } versionDirectory
            || DirectoryName(versionDirectory) is not { } frameworkDirectory
            || !string.Equals(DirectoryName(frameworkDirectory), installation, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return false;
        }

        string framework = FileName(frameworkDirectory);
        return FileName(installation).Equals("shared", StringComparison.OrdinalIgnoreCase)
            ? framework.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
            : framework.Equals("Framework", StringComparison.OrdinalIgnoreCase) || framework.Equals("Framework64", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHostFile(string path, string? dotnetRoot)
    {
        if (dotnetRoot is null || !path.StartsWith(dotnetRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return false;
        }

        return path[dotnetRoot.Length..].Split('/', '\\') switch
        {
            ["", "dotnet" or "dotnet.exe"] => true,
            ["", "host", "fxr", _, "libhostfxr.so" or "libhostfxr.dylib" or "hostfxr.dll"] => true,
            _ => false,
        };
    }

    /// <summary>
    /// Returns whether <paramref name="path"/> is an absolute path on a local drive of this machine: a drive letter
    /// path on Windows, a path from the root elsewhere. Network, device and namespace paths are not.
    /// </summary>
    public static bool IsLocalPath(string path) => OperatingSystem.IsWindows()
        ? path is [var drive, ':', '\\' or '/', ..] && char.IsAsciiLetter(drive)
        : path is ['/', ..] && !path.StartsWith("//", StringComparison.Ordinal);
}
