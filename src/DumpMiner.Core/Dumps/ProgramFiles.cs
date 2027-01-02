// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Modules;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Whether the code of the dumped program can be read. A dump written without all memory leaves an assembly's code to its
/// file, and a machine other than the one that wrote the dump does not have the program's files: what reads code, such as
/// a rule that tells a lock from the code that releases it, then checks less, and says so. The program's assemblies are
/// the .NET modules outside a runtime's installation, whose files alone are looked for on symbol servers.
/// </summary>
/// <param name="Folder">Full path of the folder the user gave with the program's files; null when none was given.</param>
/// <param name="Modules">How many assemblies of the program the process had loaded, without those generated at run time.</param>
/// <param name="Readable">
/// How many of them can be read whole: the dump holds their image, or a file of the same build is on this machine where the
/// dump records it, in the folder given, or in the symbol cache.
/// </param>
/// <param name="NotFound">
/// The others: first those of which the folder given holds another build, last those the process loaded from memory, each
/// by name; at most 20 names, so the numbers tell how many more there are.
/// </param>
public sealed record ProgramFiles(string? Folder, int Modules, int Readable, IReadOnlyList<ProgramFileNotFound> NotFound)
{
    /// <summary>The most files that <see cref="NotFound"/> lists.</summary>
    public const int MaxNotFound = 20;

    /// <summary>
    /// Why <paramref name="path"/> cannot be the folder with the program's files, or null when it can: it does not exist,
    /// or it is a file.
    /// </summary>
    public static string? Unusable(string path) =>
        Directory.Exists(path) ? null
        : File.Exists(path) ? $"{path} is a file, not the folder with the program's files."
        : $"There is no folder {path}.";

    /// <summary>Looks for the code of the program's assemblies in the dump and in the files on this machine, without asking a symbol server.</summary>
    /// <returns>Null when no runtime was opened, or a damaged dump does not tell its modules.</returns>
    internal static ProgramFiles? Read(DumpSession session, CancellationToken cancellationToken)
    {
        try
        {
            return session.Runtime is { } runtime ? Read(session, runtime, cancellationToken) : null;
        }
        catch (Exception ex) when (DumpOrigin.IsDamage(ex) || DumpSession.ClrMDFailure(ex) is not null)
        {
            return null;
        }
    }

    private static ProgramFiles Read(DumpSession session, ClrRuntime runtime, CancellationToken cancellationToken)
    {
        string[] installations = [.. session.Target.ClrVersions.Select(static clr => DacLocator.RuntimeInstallationRoot(clr.ModuleInfo.FileName)).OfType<string>()];
        ProgramFolder? folder = session.Files.Program;
        int modules = 0, readable = 0;
        List<ProgramFileNotFound> notFound = [];
        foreach (ClrModule module in runtime.EnumerateModules().Where(static m => !m.IsDynamic).DistinctBy(static m => m.ImageBase == 0 ? m.Address : m.ImageBase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((module.Name ?? module.AssemblyName) is not { Length: > 0 } path || installations.Any(i => DacLocator.IsRuntimeFile(path, i)))
            {
                continue;
            }

            modules++;
            var sources = new ModuleSources(session, module);
            if (sources.IsReadable())
            {
                readable++;
            }
            else
            {
                string name = ModuleExtractor.FileNameOf(path);
                notFound.Add(new ProgramFileNotFound(name, OtherBuildInFolder: folder?.Named(name).Count > 0) { LoadedFromMemory = sources.IsLoadedFromMemory });
            }
        }

        if (notFound.Count > 0 && folder is { IsCutShort: true })
        {
            session.Files.Note($"{folder.Path} holds more than {ProgramFolder.MaxFiles:N0} files, and only that many were looked through for the program's; a folder that holds only the program's files is searched whole.");
        }

        return new ProgramFiles(folder?.Path, modules, readable, [.. notFound
            .CountBy(static f => f)
            .Select(static f => f.Key with { Count = f.Value })
            .OrderByDescending(static f => f.OtherBuildInFolder)
            .ThenBy(static f => f.LoadedFromMemory)
            .ThenBy(static f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxNotFound)]);
    }
}

/// <summary>An assembly of the program that can be read neither from the dump nor from a file.</summary>
/// <param name="Name">Its file name.</param>
/// <param name="OtherBuildInFolder">Whether the folder with the program's files holds a file of that name, but of another build than the dump records.</param>
public sealed record ProgramFileNotFound(string Name, bool OtherBuildInFolder)
{
    /// <summary>
    /// Whether the process loaded it from memory, such as bytes it had read or generated, not from a file: then no folder has
    /// it, and a full dump does. Null in a document of a version before 1.3.
    /// </summary>
    public bool? LoadedFromMemory { get; init; }

    /// <summary>How many assemblies of that name the process had loaded, which are listed once; null in a document of a version before 1.3.</summary>
    public int? Count { get; init; }
}
