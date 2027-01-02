// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Symbols;

/// <summary>
/// Serves ClrMD's file requests from a <see cref="SymbolStore"/>. ClrMD asks for module images when a dump lacks
/// their pages (for example metadata of assemblies in heap dumps); without this locator it downloads them from
/// Microsoft's server on its own, unverified and regardless of offline mode.
/// </summary>
/// <remarks>
/// Only files of the dumped runtimes' installations, and the runtime's libraries indexed under its build ID, are
/// requested from symbol servers. Every other module comes from this machine, where the dump records it or in the
/// program's folder, or from the cache, so the names of the application's own files never leave the machine.
/// </remarks>
/// <param name="store">The symbol cache and servers.</param>
/// <param name="cancellationToken">Cancels downloads.</param>
/// <param name="program">The folder the user gave with the program's files; null when none was given.</param>
internal sealed class SymbolStoreFileLocator(SymbolStore store, CancellationToken cancellationToken, ProgramFolder? program = null) : IFileLocator
{
    private const string NotRuntimeFile =
        "it is not in a runtime version folder of a .NET installation recorded in the dump, and only those files are requested, so that the names of the application's own files stay on this machine.";

    private readonly Lock _notesLock = new();
    private readonly List<string> _notes = [];
    private volatile string[] _runtimeInstallations = [];
    private volatile ILookup<string, ModuleInfo> _modules = Enumerable.Empty<ModuleInfo>().ToLookup(static _ => "");
    private volatile ReadMemory _read = static (_, _) => 0;
    private volatile bool _musl;

    /// <summary>Gets what the lookups so far fetched or refused; what several of them say, such as for one file, once.</summary>
    public IReadOnlyList<string> Notes
    {
        get
        {
            lock (_notesLock)
            {
                return [.. _notes.Distinct()];
            }
        }
    }

    /// <summary>Gets the folder the user gave with the program's files; null when none was given.</summary>
    public ProgramFolder? Program => program;

    /// <summary>Gets how many notes the lookups made, for <see cref="NotesSince"/>.</summary>
    public int NoteCount
    {
        get
        {
            lock (_notesLock)
            {
                return _notes.Count;
            }
        }
    }

    /// <summary>Gets the notes added after the first <paramref name="count"/>, also those that an earlier lookup made too.</summary>
    public IReadOnlyList<string> NotesSince(int count)
    {
        lock (_notesLock)
        {
            return _notes[Math.Min(count, _notes.Count)..];
        }
    }

    /// <summary>
    /// Sets the dump whose files are looked for. Files in the runtime version folders of its runtimes' installations may
    /// be requested from symbol servers; see <see cref="DacLocator.IsRuntimeFile"/>.
    /// </summary>
    /// <param name="runtimeInstallations">Folders as recorded in the dump; see <see cref="DacLocator.RuntimeInstallationRoot"/>.</param>
    /// <param name="modules">
    /// The dump's modules, which tell where a file is that is asked for by its name alone: ClrMD on Windows drops the
    /// folders of a path that is not one of Windows, as every path in a Linux dump.
    /// </param>
    /// <param name="read">Reads the dump's memory, for the headers of those modules.</param>
    public void SetDump(IEnumerable<string> runtimeInstallations, IEnumerable<ModuleInfo> modules, ReadMemory read)
    {
        _runtimeInstallations = [.. runtimeInstallations];
        _modules = modules.ToLookup(static m => DacLocator.FileName(m.FileName), StringComparer.Ordinal);
        _musl = _modules.Any(static m => m.Key.StartsWith("ld-musl-", StringComparison.Ordinal));
        _read = read;
    }

    /// <remarks>ClrMD reads a file where the dump lacks the memory of its image, which only a build for the same system matches.</remarks>
    public string? FindPEImage(string fileName, int buildTimeStamp, int imageSize, bool checkProperties)
    {
        ModuleFile? file = FindImage(fileName, buildTimeStamp, imageSize, checkProperties);
        if (file?.OtherSystem is not { } system)
        {
            return file?.Path;
        }

        lock (_notesLock)
        {
            _notes.Add($"Did not read memory the dump lacks from {file.Path}: it is the same build for {system}.");
        }

        return null;
    }

    /// <summary>
    /// Finds the PE file recorded at <paramref name="fileName"/> by its build: the file itself when it is on this
    /// machine, then the program's folder, then the cache, then symbol servers for files of a runtime installation. The
    /// same build for another system comes last on this machine and says so in <see cref="ModuleFile.OtherSystem"/>.
    /// </summary>
    /// <param name="fileName">Path recorded in the dump, or a file name.</param>
    /// <param name="buildTimeStamp">The PE <c>TimeDateStamp</c>.</param>
    /// <param name="imageSize">The PE <c>SizeOfImage</c>.</param>
    /// <param name="checkProperties">Whether the file must have that stamp and size, not only be a PE file.</param>
    public ModuleFile? FindImage(string fileName, int buildTimeStamp, int imageSize, bool checkProperties = true)
    {
        // ClrMD asks with a zero stamp and size for modules that are not PE files; no server indexes those.
        if (buildTimeStamp == 0 || imageSize == 0)
        {
            return null;
        }

        ModuleInfo? recorded = Recorded(fileName, buildTimeStamp, imageSize);
        ushort? machine = recorded is null ? null : PeImageRebuilder.ReadMachine(_read, recorded.ImageBase);
        SymbolFileCheck sameBuild = SymbolFileChecks.Module(ModuleFormat.PE, build: new ModuleIdentity(null, buildTimeStamp, imageSize));
        if (FindOnThisMachine(fileName, path => sameBuild(path) ?? OtherSystem(path, machine)) is { } local)
        {
            return local;
        }

        if (SymbolKey.TryNormalizeFileName(fileName) is null)
        {
            return null;
        }

        var key = SymbolKey.ForPE(fileName, buildTimeStamp, imageSize);
        SymbolFileCheck check = checkProperties ? sameBuild : SymbolFileChecks.Module(ModuleFormat.PE);
        SymbolFetchResult result = Record(IsRuntimeFile(fileName) || (recorded is not null && IsRuntimeFile(recorded.FileName))
            ? store.Fetch(key, check, cancellationToken)
            : store.FetchCached(key, check, NotRuntimeFile));
        if ((FileOf(result) ?? FindOnThisMachine(fileName, sameBuild)) is not { } file)
        {
            return null;
        }

        return OtherSystem(file.Path, machine) is not { } system ? file
            : FindInPackage(recorded!, machine!.Value, sameBuild) ?? file with { OtherSystem = system };
    }

    // Symbol servers have no key that tells the builds of a file for two systems apart, but Microsoft's packages of the
    // runtime are each for one system.
    private ModuleFile? FindInPackage(ModuleInfo recorded, ushort machine, SymbolFileCheck sameBuild)
    {
        if (!IsRuntimeFile(recorded.FileName) || RuntimePackage.Of(recorded.FileName, machine, _musl) is not { } package)
        {
            return null;
        }

        var key = SymbolKey.ForPE(recorded.FileName, recorded.IndexTimeStamp, recorded.IndexFileSize, machine);
        return FileOf(Record(store.FetchFromPackage(
            key, path => sameBuild(path) ?? (OtherSystem(path, machine) is { } system ? $"it is built for {system}." : null), package.Id, package.Version, RuntimePackage.File(key.FileName), cancellationToken)));
    }

    /// <summary>
    /// Finds the ELF file recorded at <paramref name="fileName"/> by its GNU build ID: the file itself when it is on
    /// this machine, then the program's folder, then the cache, then symbol servers for files of a runtime installation.
    /// </summary>
    /// <param name="fileName">Path recorded in the dump.</param>
    /// <param name="buildId">The module's GNU build ID, as the dump records it.</param>
    public ModuleFile? FindElfImage(string fileName, ImmutableArray<byte> buildId)
    {
        if (buildId.IsDefaultOrEmpty)
        {
            return null;
        }

        SymbolFileCheck sameBuild = SymbolFileChecks.Module(ModuleFormat.Elf, build: new ModuleIdentity(Convert.ToHexString(buildId.AsSpan()), 0, 0));
        if (FindOnThisMachine(fileName, sameBuild) is { } local)
        {
            return local;
        }

        if (SymbolKey.TryNormalizeFileName(fileName) is null)
        {
            return null;
        }

        var key = SymbolKey.ForElf(fileName, buildId.AsSpan(), ofRuntime: false);
        SymbolFetchResult result = Record(IsRuntimeFile(fileName)
            ? store.Fetch(key, sameBuild, cancellationToken)
            : store.FetchCached(key, sameBuild, NotRuntimeFile));
        return FileOf(result);
    }

    /// <summary>
    /// Finds the PE file recorded at <paramref name="fileName"/> by its build as <see cref="FindImage"/> does, but asks no
    /// symbol server and notes nothing: for telling whether a file is there before anything needs it.
    /// </summary>
    /// <param name="fileName">Path recorded in the dump, or a file name.</param>
    /// <param name="build">The PE <c>TimeDateStamp</c> and <c>SizeOfImage</c>.</param>
    public ModuleFile? FindKeptImage(string fileName, ModuleIdentity build)
    {
        SymbolFileCheck sameBuild = SymbolFileChecks.Module(ModuleFormat.PE, build: build);
        return FindOnThisMachine(fileName, sameBuild)
            ?? (SymbolKey.TryNormalizeFileName(fileName) is null
                ? null
                : FileOf(store.FetchCached(SymbolKey.ForPE(fileName, build.TimeStamp, build.ImageSize), sameBuild, NotRuntimeFile)));
    }

    /// <summary>
    /// Finds the file recorded at <paramref name="fileName"/> that <paramref name="sameBuild"/> accepts at that path on
    /// this machine, else in the program's folder. A path the dump records is opened only on this machine's own drives: a
    /// network path from a dump must not make this machine connect anywhere.
    /// </summary>
    public ModuleFile? FindOnThisMachine(string fileName, SymbolFileCheck sameBuild) =>
        DacLocator.IsLocalPath(fileName) && sameBuild(fileName) is null ? new ModuleFile(fileName, ModuleFileSource.LocalFile)
        : program?.Find(fileName, sameBuild) is { } path ? new ModuleFile(path, ModuleFileSource.ProgramFolder)
        : null;

    private ModuleInfo? Recorded(string fileName, int buildTimeStamp, int imageSize) =>
        _modules[DacLocator.FileName(fileName)].FirstOrDefault(m => m.IndexTimeStamp == buildTimeStamp && m.IndexFileSize == imageSize);

    private static string? OtherSystem(string path, ushort? machine) =>
        machine is { } ran && ModuleIdentityReader.TryReadInfo(path)?.NativeMachine is { } built && built != ran ? ModuleImageReader.Describe(built) : null;

    private static ModuleFile? FileOf(SymbolFetchResult result) => result switch
    {
        { Path: { } path, Status: SymbolFetchStatus.Downloaded } => new ModuleFile(path, ModuleFileSource.SymbolServer),
        { Path: { } path } => new ModuleFile(path, ModuleFileSource.SymbolCache),
        _ => null,
    };

    public string? FindPEImage(string fileName, SymbolProperties archivedUnder, ImmutableArray<byte> buildIdOrUUID, OSPlatform originalPlatform, bool checkProperties)
    {
        bool ofRuntime = archivedUnder == SymbolProperties.Coreclr;
        if (buildIdOrUUID.IsDefaultOrEmpty || SymbolKey.TryNormalizeFileName(fileName) is null
            || SymbolKey.ForBuildId(DumpOS.From(originalPlatform), fileName, buildIdOrUUID.AsSpan(), ofRuntime) is not { } key)
        {
            return null;
        }

        ModuleIdentity? own = ofRuntime ? null : new ModuleIdentity(Convert.ToHexString(buildIdOrUUID.AsSpan()), 0, 0);
        SymbolFileCheck check = SymbolFileChecks.Module(DumpOS.Current.NativeModuleFormat, RuntimeInformation.ProcessArchitecture, own);

        // A runtime library is indexed under the runtime's build ID, so its key reveals nothing about the application.
        return Record(ofRuntime ? store.Fetch(key, check, cancellationToken) : store.FetchCached(key, check, NotRuntimeFile)).Path;
    }

    /// <summary>
    /// Finds the portable PDB of the module recorded at <paramref name="modulePath"/> by its ID: the cache, then symbol
    /// servers for a module of a runtime installation.
    /// </summary>
    /// <param name="modulePath">Path of the module, as recorded in the dump.</param>
    /// <param name="pdbFileName">The PDB's file name, as the module's debug directory records it.</param>
    /// <param name="id">The GUID of the PDB's ID.</param>
    /// <param name="check">Decides whether a cached or downloaded file is that PDB.</param>
    public string? FindPortablePdb(string modulePath, string pdbFileName, Guid id, SymbolFileCheck check)
    {
        if (SymbolKey.TryNormalizeFileName(pdbFileName) is null)
        {
            return null;
        }

        var key = SymbolKey.ForPortablePdb(pdbFileName, id);
        return Record(IsRuntimeFile(modulePath)
            ? store.Fetch(key, check, cancellationToken)
            : store.FetchCached(key, check, NotRuntimeFile)).Path;
    }

    /// <summary>
    /// Finds the separate debug file of the ELF module recorded at <paramref name="modulePath"/> by the module's build ID:
    /// the cache, then, for a module of a runtime installation, the parts of the symbol servers' file that name its
    /// functions. The whole file is mostly DWARF that DumpMiner does not read (about 130 MB for libcoreclr.so).
    /// </summary>
    /// <param name="modulePath">Path of the module, as recorded in the dump.</param>
    /// <param name="buildId">The module's GNU build ID.</param>
    /// <param name="check">Decides whether a cached or downloaded file is that module's debug file.</param>
    public string? FindElfDebugFile(string modulePath, ImmutableArray<byte> buildId, SymbolFileCheck check)
    {
        if (buildId.IsDefaultOrEmpty)
        {
            return null;
        }

        var key = SymbolKey.ForElfDebugFile(buildId.AsSpan());
        return IsRuntimeFile(modulePath)
            ? Record(store.FetchParts(key, check, ElfSymbolParts.Write, cancellationToken)).Path
            : Quiet(store.FetchCached(key, check, NotRuntimeFile)).Path;
    }

    /// <summary>
    /// Finds the PDB of a Windows module by the GUID and age its debug directory records, in the cache only: a PDB is
    /// read whole, and the runtime's are large (about 45 MB for coreclr.dll), so none is downloaded.
    /// </summary>
    /// <param name="pdbFileName">The PDB's file name, as the module's debug directory records it.</param>
    /// <param name="id">The PDB's GUID.</param>
    /// <param name="age">The PDB's age.</param>
    /// <param name="check">Decides whether a cached file is that PDB.</param>
    public string? FindPdb(string pdbFileName, Guid id, uint age, SymbolFileCheck check) =>
        SymbolKey.TryNormalizeFileName(pdbFileName) is null
            ? null
            : Quiet(store.FetchCached(SymbolKey.ForPdb(pdbFileName, id, age), check, "a PDB is not downloaded.")).Path;

    private bool IsRuntimeFile(string modulePath) => _runtimeInstallations.Any(root => DacLocator.IsRuntimeFile(modulePath, root));

    // A module without debug symbols in the cache is the usual case, not worth a note in every report; a cached file
    // that cannot be used is.
    private SymbolFetchResult Quiet(SymbolFetchResult result) => result.Status == SymbolFetchStatus.Failed ? Record(result) : result;

    /// <summary>Adds a note about a lookup made elsewhere.</summary>
    public void Note(string note)
    {
        lock (_notesLock)
        {
            _notes.Add(note);
        }
    }

    private SymbolFetchResult Record(SymbolFetchResult result)
    {
        lock (_notesLock)
        {
            _notes.AddRange(result.Notes);
        }

        return result;
    }
}
