// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Modules;

/// <summary>A module file found outside the dump.</summary>
/// <param name="Path">Full path of the file.</param>
/// <param name="Source">Where it was found.</param>
internal sealed record ModuleFile(string Path, ModuleFileSource Source)
{
    /// <summary>
    /// The system the file's native code is for, such as "AMD64 macOS", when it is not the one the process ran on;
    /// <see langword="null"/> when it is, or when the dump does not say. The builds of an assembly for two systems can
    /// have the same timestamp and size, and a symbol server keeps one of them for both. Their metadata and IL are the
    /// same, but for where in the file they are; everything else is not.
    /// </summary>
    public string? OtherSystem { get; init; }
}

/// <summary>Lists the modules of a dump, PE modules and native libraries, and writes the PE modules back as files.</summary>
/// <remarks>
/// Modules come from the loader's list and from the runtime's, which also has assemblies loaded from bytes. Outside
/// Windows there is no PE loader: ClrMD lists every mapped file that is not ELF or Mach-O as a PE module, including the
/// runtime's second mapping of each assembly and files such as symbol files, so only mappings with a PE header in the
/// dump and a path the runtime does not list are kept. A file is rebuilt from the dump's memory; when the dump lacks
/// some of its pages, the same build is taken from this machine, the program's folder, the symbol cache or, for files of
/// a runtime version folder, a symbol server.
/// </remarks>
public sealed partial class ModuleExtractor
{
    private readonly DumpSession _session;
    private readonly Dictionary<string, Candidate> _candidates;
    private readonly Dictionary<(string File, int TimeStamp, int ImageSize), ModuleExtraction> _written = [];
    private readonly Lazy<IReadOnlyList<NativeLibrary>> _nativeLibraries;

    /// <summary>Reads the module lists of <paramref name="session"/>.</summary>
    public ModuleExtractor(DumpSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        var byBase = new SortedDictionary<ulong, Candidate>();
        foreach (ModuleInfo module in session.Target.EnumerateModules())
        {
            if (module.Kind == ModuleKind.PortableExecutable && module.ImageBase != 0)
            {
                byBase[module.ImageBase] = new Candidate(
                    new DumpModule(DacLocator.FileName(module.FileName), module.FileName, Hex.Address(module.ImageBase), module.ImageSize, InLoaderList: true, InRuntimeList: false),
                    module.ImageBase,
                    ModuleImage.IsMappedFile(module, session.Target.DataReader, session.MemoryMap) ? ImageLayout.Flat : null,
                    module.IndexTimeStamp,
                    module.IndexFileSize);
            }
        }

        var withoutImage = new List<string>();
        if (session.Runtime is { } runtime)
        {
            foreach (ClrModule module in runtime.EnumerateModules())
            {
                string? name = module.Name ?? module.AssemblyName;
                if (module.IsDynamic || module.ImageBase == 0)
                {
                    withoutImage.Add(name ?? Hex.Address(module.Address));
                    continue;
                }

                ImageLayout? layout = PeImageRebuilder.LayoutOf(module.Layout);
                var runtimeModule = new RuntimeModule(Hex.Address(module.Address), module.AssemblyAddress == 0 ? null : Hex.Address(module.AssemblyAddress), module.Layout.ToString(), (long)module.Size);
                byBase[module.ImageBase] = byBase.TryGetValue(module.ImageBase, out Candidate? listed)
                    ? listed with
                    {
                        Module = listed.Module with
                        {
                            // createdump lists an assembly loaded from memory under its name alone, which is no path.
                            Path = listed.Module.Path is { } listedPath && DacLocator.DirectoryName(listedPath) is not null ? listedPath : null,
                            InRuntimeList = true,
                            Runtime = listed.Module.Runtime ?? runtimeModule,
                            TimesLoaded = listed.Module.TimesLoaded + 1,
                        },
                        Layout = listed.Layout ?? layout,
                    }
                    : new Candidate(
                        new DumpModule(
                            FileNameOf(name ?? Hex.Address(module.ImageBase)),
                            name is not null && DacLocator.DirectoryName(name) is not null ? name : null,
                            Hex.Address(module.ImageBase),
                            (long)module.Size,
                            InLoaderList: false,
                            InRuntimeList: true)
                        { Runtime = runtimeModule, TimesLoaded = 1 },
                        module.ImageBase,
                        layout,
                        TimeStamp: 0,
                        ImageSize: 0);
            }
        }

        if (session.Summary.OS != DumpOS.Windows)
        {
            HashSet<string> runtimePaths = [.. byBase.Values.Where(c => c.Module.InRuntimeList).Select(c => c.Module.Path ?? c.Module.Name)];
            foreach (Candidate mapping in byBase.Values.Where(c => !c.Module.InRuntimeList).ToList())
            {
                if (mapping.Module.Path is { } path && runtimePaths.Contains(path) || !PeImageRebuilder.HasPEHeader(session.Target.DataReader.Read, mapping.ImageBase))
                {
                    byBase.Remove(mapping.ImageBase);
                }
            }
        }

        Modules = [.. byBase.Values.Select(c => c.Module)];
        ModulesWithoutImage = withoutImage;
        _nativeLibraries = new(() => ReadNativeLibraries(session), LazyThreadSafetyMode.None);
        _candidates = byBase.Values.ToDictionary(c => c.Module.ImageBase, StringComparer.Ordinal);
    }

    /// <summary>Gets the PE modules, by address.</summary>
    public IReadOnlyList<DumpModule> Modules { get; }

    /// <summary>Gets the names of modules the runtime lists without a PE image in memory, which cannot be extracted.</summary>
    public IReadOnlyList<string> ModulesWithoutImage { get; }

    /// <summary>Gets the native libraries that are not PE files, by address; read on first use.</summary>
    public IReadOnlyList<NativeLibrary> NativeLibraries => _nativeLibraries.Value;

    /// <summary>The native libraries whose file name contains any of <paramref name="names"/>, ignoring case; all of them when it is empty.</summary>
    public IReadOnlyList<NativeLibrary> SelectNative(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count == 0 ? NativeLibraries : [.. NativeLibraries.Where(m => names.Any(n => m.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>The modules whose file name contains any of <paramref name="names"/>, ignoring case; all of them when it is empty.</summary>
    public IReadOnlyList<DumpModule> Select(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count == 0 ? Modules : [.. Modules.Where(m => names.Any(n => m.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>
    /// The modules loaded at <paramref name="imageBases"/>, each <c>0x</c> and hexadecimal digits, in the order of
    /// <see cref="Modules"/>; null, with <paramref name="unknown"/> naming the first, when an address is not where a
    /// module is loaded.
    /// </summary>
    public IReadOnlyList<DumpModule>? SelectAt(IReadOnlyCollection<string> imageBases, out string? unknown)
    {
        ArgumentNullException.ThrowIfNull(imageBases);
        HashSet<ulong> loaded = [.. Modules.Select(m => Base(m))];
        HashSet<ulong> wanted = [];
        foreach (string imageBase in imageBases)
        {
            if (!ObjectReport.TryParseAddress(imageBase, out ulong address) || !loaded.Contains(address))
            {
                unknown = imageBase;
                return null;
            }

            wanted.Add(address);
        }

        unknown = null;
        return [.. Modules.Where(m => wanted.Contains(Base(m)))];

        static ulong Base(DumpModule module) => ObjectReport.TryParseAddress(module.ImageBase, out ulong address) ? address : 0;
    }

    /// <summary>
    /// Why modules must not be extracted into <paramref name="folder"/>, or null when it is missing or empty. Module
    /// names come from the dump, so files are only ever created in a folder of their own, never next to the user's.
    /// </summary>
    public static string? CannotExtractInto(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        try
        {
            return File.Exists(folder) ? "it is a file."
                : Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any() ? "the folder is not empty."
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Creates a new, empty folder inside <paramref name="parent"/> for the modules of the dump at
    /// <paramref name="dumpPath"/>: <c>&lt;dump name&gt;-modules</c>, or with <c>-2</c>, <c>-3</c> and so on when that
    /// name is taken.
    /// </summary>
    /// <returns>The folder's full path.</returns>
    /// <exception cref="IOException">The folder cannot be created.</exception>
    /// <exception cref="UnauthorizedAccessException"><paramref name="parent"/> cannot be written to.</exception>
    public static string CreateFolder(string parent, string dumpPath) => OutputFolder.Create(parent, dumpPath, "modules");

    /// <summary>The report of <paramref name="modules"/>, what was extracted of them and what their files say about themselves.</summary>
    public ModuleReport Report(IReadOnlyList<DumpModule> modules, IReadOnlyList<ModuleExtraction> extractions, IReadOnlyList<ModuleImageInfo>? images = null, IReadOnlyList<NativeLibrary>? nativeLibraries = null) =>
        // Lookups for missing pages add symbol notes after the dump was opened.
        ModuleReport.Create(_session.Summary with { SymbolNotes = _session.SymbolNotes }, modules, ModulesWithoutImage, extractions, images ?? [], nativeLibraries ?? []);

    /// <summary>
    /// Reads what each of <paramref name="modules"/>' files says about itself, one at a time as the caller reads the
    /// results.
    /// </summary>
    public IEnumerable<ModuleImageInfo> ReadImages(IEnumerable<DumpModule> modules, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(modules);
        foreach (DumpModule module in modules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return ReadImage(module);
        }
    }

    /// <summary>
    /// Reads what <paramref name="module"/>'s file says about itself from the dump, or, when the dump lacks a part of
    /// it, from a file of the same build, looked for as <see cref="Extract(DumpModule, string)"/> does.
    /// </summary>
    /// <param name="module">One of <see cref="Modules"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="module"/> is not a module of this dump.</exception>
    public ModuleImageInfo ReadImage(DumpModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (!_candidates.TryGetValue(module.ImageBase, out Candidate? candidate) || candidate.Module != module)
        {
            throw new ArgumentException("The module is not one of this dump's modules.", nameof(module));
        }

        ModuleImageInfo image = ModuleImageReader.FromMemory(_session.Target.DataReader.Read, candidate.ImageBase, candidate.Layout, [], out var build);
        if (image.Missing.Count == 0)
        {
            return image;
        }

        // Missing says what the dump lacks of an image read from the dump; of one read from a file, only this note does.
        string lacks = $"The dump lacks {InWords([.. image.Missing.Select(PartName)])}.";
        var notes = new List<string>();
        (int timeStamp, int imageSize) = build ?? (candidate.TimeStamp, candidate.ImageSize);
        if (timeStamp == 0 || imageSize == 0)
        {
            notes.Add(NoBuild(module));
        }
        else if (FindSameBuild(module, timeStamp, imageSize, notes) is { } file)
        {
            if (file.OtherSystem is { } system)
            {
                return image with { Notes = [.. notes, $"{file.Path} is the same build for {system}, of which only the metadata and the IL are those of the process, so it was not used.", .. image.Notes] };
            }

            try
            {
                ModuleImageInfo found = ModuleImageReader.FromFile(file.Path, file.Source, module.ImageBase, [lacks, .. notes]);
                return OtherCopy(image.Headers?.CheckSum, found.Headers?.CheckSum) is { } other
                    ? found with { Headers = image.Headers, Signature = image.Signature, Notes = [.. found.Notes, $"{file.Path} {other} The headers and the signature here are those of the dump."] }
                    : found;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add($"{file.Path} has the same build but could not be read: {ex.Message}");
            }
        }

        return image with { Notes = [.. notes, .. image.Notes] };
    }

    /// <summary>
    /// Says that a file of the same build is not the very file the process loaded, by the <c>CheckSum</c> of their
    /// headers; <see langword="null"/> when it can be. The copies of an assembly in Microsoft's installers, packages and
    /// symbol server can each have a signature of their own, which the sum covers.
    /// </summary>
    private static string? OtherCopy(string? process, string? file) => process is not null && file is not null && process != file
        ? $"has the same build but is not the very file the process loaded: its header's CheckSum is {file}, not {process}."
        : null;

    private static string? CheckSum(string path)
    {
        using FileStream file = File.OpenRead(path);
        return CheckSum(file);
    }

    private static string? CheckSum(Stream file)
    {
        try
        {
            return new PEHeaders(file).PEHeader is { CheckSum: var sum } ? ModuleImageReader.Hex32(sum) : null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>Words of a list: "a", "a and b", "a, b and c".</summary>
    private static string InWords(string[] items) => items.Length < 2 ? string.Concat(items) : $"{string.Join(", ", items[..^1])} and {items[^1]}";

    private static string PartName(ImagePart part) => part switch
    {
        ImagePart.Headers => "the PE headers",
        ImagePart.CliHeader => "the CLI header",
        ImagePart.Metadata => "the metadata",
        ImagePart.ReadyToRunHeader => "the ReadyToRun header or a section it points to",
        ImagePart.DebugDirectory => "the debug directory",
        ImagePart.Imports => "the import table",
        ImagePart.Exports => "the export table",
        ImagePart.VersionResource => "the version resource",
        _ => part.ToString(),
    };

    /// <summary>
    /// Writes each of <paramref name="modules"/> into <paramref name="directory"/>, one at a time as the caller reads
    /// the results, so a caller that is cancelled knows how many were written.
    /// </summary>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder cannot be written to.</exception>
    public IEnumerable<ModuleExtraction> Extract(IEnumerable<DumpModule> modules, string directory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(modules);
        foreach (DumpModule module in modules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return Extract(module, directory);
        }
    }

    /// <summary>Writes <paramref name="module"/> into <paramref name="directory"/> as a file.</summary>
    /// <param name="module">One of <see cref="Modules"/>.</param>
    /// <param name="directory">Folder to write to; created when missing. An existing file of the same name is not replaced.</param>
    /// <exception cref="ArgumentException"><paramref name="module"/> is not a module of this dump.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder cannot be written to.</exception>
    public ModuleExtraction Extract(DumpModule module, string directory)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrEmpty(directory);
        if (!_candidates.TryGetValue(module.ImageBase, out Candidate? candidate) || candidate.Module != module)
        {
            throw new ArgumentException("The module is not one of this dump's modules.", nameof(module));
        }

        var notes = new List<string>();
        RebuiltImage? image = null;
        string? rebuildError = null;
        try
        {
            image = PeImageRebuilder.Rebuild(_session.Target.DataReader.Read, candidate.ImageBase, candidate.Layout);
            if (SameFileWritten(module, image.TimeStamp, image.SizeOfImage) is { } earlier)
            {
                return earlier;
            }

            if (image.PagesMissing == 0)
            {
                return Remember(module, image.TimeStamp, image.SizeOfImage, FromDump(module, directory, image, notes));
            }

            notes.Add($"The dump lacks {image.PagesMissing} of the module's {image.PagesTotal} pages.");
        }
        catch (InvalidDataException ex)
        {
            rebuildError = $"The module could not be rebuilt from the dump: {ex.Message}";
            notes.Add(rebuildError);
        }

        int timeStamp = image?.TimeStamp ?? candidate.TimeStamp;
        int imageSize = image?.SizeOfImage ?? candidate.ImageSize;
        if (timeStamp == 0 || imageSize == 0)
        {
            notes.Add(NoBuild(module));
        }
        else if (FindSameBuild(module, timeStamp, imageSize, notes) is { } file && Copy(directory, module, file.Path, notes) is { } copied)
        {
            notes.Add(file.OtherSystem is { } system
                ? $"Used {file.Path}, which is the same build for {system}: its metadata and IL are those of the process, its native code is not."
                : $"Used {file.Path}, which {(image is null ? null : OtherCopy(CheckSum(new MemoryStream(image.File)), CheckSum(copied))) ?? "has the same build."}");
            return Remember(module, timeStamp, imageSize, Written(module, copied, file.Source, missing: 0, notes));
        }

        if (image is null)
        {
            return new ModuleExtraction(module, null, null, 0, rebuildError) { Notes = notes };
        }

        notes.Add("The missing pages were written as zeros.");
        return Remember(module, image.TimeStamp, image.SizeOfImage, FromDump(module, directory, image, notes));
    }

    /// <summary>The .NET Framework runtime names assemblies loaded from bytes by display name ("X, Version=..."); the file is X.dll.</summary>
    internal static string FileNameOf(string name) =>
        name.IndexOf(", Version=", StringComparison.Ordinal) is > 0 and var comma ? $"{name[..comma]}.dll" : DacLocator.FileName(name);

    /// <summary>Returns a file name for <paramref name="module"/> that is valid on every operating system and unused in <paramref name="directory"/>.</summary>
    internal static string OutputPath(string directory, DumpModule module)
    {
        string name = PortableFileName.MakeValid(module.Name, "module.dll");
        string path = Path.Combine(directory, name);
        return File.Exists(path)
            ? Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)}_{module.ImageBase}{Path.GetExtension(name)}")
            : path;
    }

    /// <summary>Why no file of the same build as <paramref name="module"/> is looked for, when the dump does not tell its build.</summary>
    private static string NoBuild(DumpModule module) => module is { Path: null, InRuntimeList: true }
        ? "The process loaded the module from memory, not from a file, so there is no file to look for; a full dump holds it."
        : "The dump does not record the module's build, so no file of the same build could be looked for.";

    /// <summary>Looks for the same build outside the dump and adds what the lookup tried to <paramref name="notes"/>.</summary>
    private ModuleFile? FindSameBuild(DumpModule module, int timeStamp, int imageSize, List<string> notes)
    {
        int known = _session.Files.NoteCount;
        ModuleFile? file = _session.Files.FindImage(module.Path ?? module.Name, timeStamp, imageSize);
        notes.AddRange(_session.Files.NotesSince(known));
        if (file is null)
        {
            // Only a local path is checked: a network path from the dump must not make this machine connect anywhere.
            string? other = module.Path is { } path && DacLocator.IsLocalPath(path) && File.Exists(path) ? path
                : _session.Files.Program?.Named(module.Name) is [var first, ..] ? first
                : null;
            notes.Add(other is null
                ? "No file of the same build was found."
                : $"The file at {other} on this machine is another build, and no file of the same build was found.");
        }

        return file;
    }

    /// <summary>
    /// Returns the earlier result for the same file of the same build: a process can map one file twice, and both
    /// mappings rebuild to the same file.
    /// </summary>
    private ModuleExtraction? SameFileWritten(DumpModule module, int timeStamp, int imageSize) =>
        _written.TryGetValue(Key(module, timeStamp, imageSize), out ModuleExtraction? earlier)
            ? earlier with { Module = module, Notes = [$"The same file of the same build as the module at {earlier.Module.ImageBase}, written once."] }
            : null;

    private ModuleExtraction Remember(DumpModule module, int timeStamp, int imageSize, ModuleExtraction extraction)
    {
        _written[Key(module, timeStamp, imageSize)] = extraction;
        return extraction;
    }

    private (string File, int TimeStamp, int ImageSize) Key(DumpModule module, int timeStamp, int imageSize)
    {
        string file = module.Path ?? module.Name;
        return (_session.Summary.OS == DumpOS.Windows ? file.ToUpperInvariant() : file, timeStamp, imageSize);
    }

    private static ModuleExtraction FromDump(DumpModule module, string directory, RebuiltImage image, List<string> notes)
    {
        if (image.SignatureOmitted)
        {
            notes.Add("The file is signed, but the signature is not loaded into memory, so the file written has none.");
        }

        if (image.DataWrittenByProcess is not false)
        {
            notes.Add(image.DataWrittenByProcess is true
                ? "The module has native code, which writes parts of the image while it runs, such as its data sections and import cells; those parts of the file hold the process's values."
                : "The module's CLI header is not in the dump or is not valid, so whether parts of the file hold values the process wrote is unknown.");
        }

        return Written(module, Write(directory, module, image.File), ModuleFileSource.Dump, image.PagesMissing, notes) with
        {
            SignatureOmitted = image.SignatureOmitted,
            DataWrittenByProcess = image.DataWrittenByProcess,
        };
    }

    private static ModuleExtraction Written(DumpModule module, string path, ModuleFileSource source, int missing, List<string> notes) =>
        new(module, path, source, missing, Error: null) { Notes = notes };

    private static string Write(string directory, DumpModule module, byte[] file)
    {
        Directory.CreateDirectory(directory);
        string path = OutputPath(directory, module);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        stream.Write(file);
        return path;
    }

    /// <summary>Copies <paramref name="source"/>; returns <see langword="null"/>, with a note, when it cannot be read.</summary>
    private static string? Copy(string directory, DumpModule module, string source, List<string> notes)
    {
        byte[] file;
        try
        {
            file = File.ReadAllBytes(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notes.Add($"{source} has the same build but could not be read: {ex.Message}");
            return null;
        }

        return Write(directory, module, file);
    }

    // .NET's own native files, which stamp their version into themselves: only theirs are looked for outside the dump
    // when the dump lacks the stamp's page, as reading every library's file would be slow.
    [GeneratedRegex(@"^(dotnet|lib(coreclr|clrjit\w*|clrgc\w*|hostfxr|hostpolicy|mscordaccore|mscordbi|System\.[\w.]+|Microsoft\.[\w.]+)\.(so|dylib))$")]
    private static partial Regex DotNetFile();

    private static List<NativeLibrary> ReadNativeLibraries(DumpSession session)
    {
        IDataReader memory = session.Target.DataReader;
        var libraries = new SortedDictionary<ulong, NativeLibrary>();
        foreach (ModuleInfo module in DumpModules.All(session.Target, session.MemoryMap))
        {
            if (module.Kind is not (ModuleKind.Elf or ModuleKind.MachO) || module.ImageBase == 0 || libraries.ContainsKey(module.ImageBase))
            {
                continue;
            }

            string name = DacLocator.FileName(module.FileName);
            long size = (long)ModuleImage.Size(module, memory, session.MemoryMap);
            libraries[module.ImageBase] = new NativeLibrary(
                name,
                string.IsNullOrEmpty(module.FileName) ? null : module.FileName,
                Hex.Address(module.ImageBase),
                size,
                module.Kind == ModuleKind.Elf ? NativeLibraryFormat.Elf : NativeLibraryFormat.MachO)
            {
                BuildId = module.BuildId.IsDefaultOrEmpty ? null : Convert.ToHexStringLower(module.BuildId.AsSpan()),
                Version = RuntimeBuildStamp.FileVersion(DumpSession.ReadRuntimeStamp(memory, module.ImageBase, size) ?? (DotNetFile().IsMatch(name) ? StampOfSameBuild(session, module) : null)),
            };
        }

        return [.. libraries.Values];
    }

    /// <summary>
    /// The stamp of <paramref name="module"/>'s file, when one of the same build, by build ID, is on this machine, in the
    /// program's folder, in the symbol cache or on a symbol server; heap dumps leave out the read-only pages that hold it,
    /// which the file has.
    /// </summary>
    private static string? StampOfSameBuild(DumpSession session, ModuleInfo module)
    {
        if (module.BuildId.IsDefaultOrEmpty)
        {
            return null;
        }

        ModuleFile? file = module.Kind == ModuleKind.Elf
            ? session.Files.FindElfImage(module.FileName, module.BuildId)
            : session.Files.FindOnThisMachine(module.FileName, SymbolFileChecks.Module(ModuleFormat.MachO, build: new ModuleIdentity(Convert.ToHexString(module.BuildId.AsSpan()), 0, 0)));
        return file is null ? null : RuntimeBuildStamp.TryRead(file.Path);
    }

    private sealed record Candidate(DumpModule Module, ulong ImageBase, ImageLayout? Layout, int TimeStamp, int ImageSize);
}
