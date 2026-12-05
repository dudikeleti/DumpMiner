// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Dumps;

/// <summary>Operating system a dump was taken on.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DumpOS>))]
public enum DumpOS
{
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
    /// <summary>.NET (Core), .NET 5 and later.</summary>
    Core,

    /// <summary>.NET Framework.</summary>
    Framework,
}

/// <summary>Where a DAC was found.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DacSource>))]
public enum DacSource
{
    /// <summary>Path given by the user.</summary>
    UserSpecified,

    /// <summary>The runtime directory recorded in the dump exists on this machine and holds the same runtime build.</summary>
    RuntimeDirectory,

    /// <summary>A runtime installed on this machine is the same build as the dumped runtime.</summary>
    InstalledRuntime,

    /// <summary>ClrMD's own lookup, which can download the DAC from a symbol server.</summary>
    [JsonStringEnumMemberName("clrmd")]
    ClrMD,
}

/// <summary>Describes the runtime in a dump that needs a DAC.</summary>
/// <param name="OS">Operating system the dump was taken on.</param>
/// <param name="Kind">Kind of runtime.</param>
/// <param name="RuntimeModulePath">Path of the runtime library as recorded in the dump.</param>
/// <param name="Identity">Build identity of the runtime library in the dump.</param>
public sealed record DacRequest(DumpOS OS, RuntimeKind Kind, string RuntimeModulePath, ModuleIdentity Identity);

/// <summary>A DAC chosen for a dump.</summary>
/// <param name="Path">Full path of the DAC library, or <see langword="null"/> when ClrMD chose it.</param>
/// <param name="Source">Where it was found.</param>
/// <param name="Verified">
/// <see langword="true"/> when the runtime library next to the DAC has the same build identity as the dumped runtime.
/// </param>
public sealed record DacCandidate(string? Path, DacSource Source, bool Verified);

/// <summary>Result of a DAC search.</summary>
/// <param name="Dac">The DAC to use, or <see langword="null"/> when none was found on this machine.</param>
/// <param name="Notes">What was checked and why candidates were rejected, for diagnostics.</param>
public sealed record DacLookup(DacCandidate? Dac, IReadOnlyList<string> Notes);

/// <summary>
/// Finds the DAC (data access component) that matches the runtime in a dump, without a symbol server.
/// </summary>
/// <remarks>
/// A DAC must be the exact build of the dumped runtime. A candidate is accepted only when the runtime library
/// in the same directory has the same build identity (GNU build ID, Mach-O UUID or PE timestamp and size) as
/// the runtime recorded in the dump. Version numbers are not used: ClrMD 4.2 reports 0.0 for .NET runtimes in
/// Linux dumps, and a DAC from a different build can return corrupt data instead of failing.
/// </remarks>
public sealed class DacLocator
{
    private const string SharedFrameworkDirectory = "Microsoft.NETCore.App";

    private readonly IReadOnlyList<string> _installRoots;
    private readonly Func<string, ModuleIdentity?> _readIdentity;
    private readonly DumpOS _hostOS;

    /// <summary>Creates a locator.</summary>
    /// <param name="installRoots">.NET installation roots to search (folders that contain <c>shared/</c>).</param>
    /// <param name="hostOS">Operating system of this machine; defaults to the current one.</param>
    /// <param name="readIdentity">Reads a module identity from a path; defaults to <see cref="ModuleIdentityReader.TryRead(string)"/>.</param>
    public DacLocator(IReadOnlyList<string> installRoots, DumpOS? hostOS = null, Func<string, ModuleIdentity?>? readIdentity = null)
    {
        ArgumentNullException.ThrowIfNull(installRoots);
        _installRoots = installRoots;
        _hostOS = hostOS ?? CurrentOS();
        _readIdentity = readIdentity ?? ModuleIdentityReader.TryRead;
    }

    /// <summary>Creates a locator that searches the usual .NET installation folders of this machine.</summary>
    public static DacLocator CreateDefault() => new(DefaultInstallRoots());

    /// <summary>Searches for a DAC that matches <paramref name="request"/>.</summary>
    public DacLookup Locate(DacRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = new List<string>();

        if (request.OS != _hostOS)
        {
            notes.Add($"The dump was taken on {request.OS}; a {request.OS} DAC cannot be loaded on {_hostOS}.");
            return new DacLookup(null, notes);
        }

        if (!request.Identity.IsKnown)
        {
            notes.Add("The dump does not record a build identity for the runtime, so no local DAC can be verified.");
            return new DacLookup(null, notes);
        }

        string runtimeFile = FileName(request.RuntimeModulePath);
        string dacFile = DacFileName(request.OS, request.Kind);

        string? recordedDirectory = DirectoryName(request.RuntimeModulePath);
        if (recordedDirectory is not null && TryDirectory(recordedDirectory, runtimeFile, dacFile, request.Identity, notes) is { } recorded)
        {
            return new DacLookup(new DacCandidate(recorded, DacSource.RuntimeDirectory, Verified: true), notes);
        }

        if (request.Kind == RuntimeKind.Core)
        {
            foreach (string directory in InstalledSharedFrameworks())
            {
                if (TryDirectory(directory, runtimeFile, dacFile, request.Identity, notes) is { } installed)
                {
                    return new DacLookup(new DacCandidate(installed, DacSource.InstalledRuntime, Verified: true), notes);
                }
            }
        }

        notes.Add("No runtime build on this machine matches the dump.");
        return new DacLookup(null, notes);
    }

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

    internal static DumpOS CurrentOS() =>
        OperatingSystem.IsWindows() ? DumpOS.Windows : OperatingSystem.IsMacOS() ? DumpOS.MacOS : DumpOS.Linux;
}
