// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;

namespace DumpMiner.Reporting;

/// <summary>Says in words whether the code of a dump's program can be read, and what to give so that it can.</summary>
public static class ProgramFilesText
{
    /// <summary>
    /// The text for <paramref name="files"/>; null when there is nothing to know: no folder was given and every assembly
    /// can be read, or no runtime was opened.
    /// </summary>
    public static string? Of(ProgramFiles? files)
    {
        if (files is null || (files.Folder is null && files.NotFound.Count == 0))
        {
            return null;
        }

        var c = CultureInfo.InvariantCulture;
        string assemblies = files.Modules == 1 ? "the program's assembly" : string.Create(c, $"the program's {files.Modules:N0} assemblies");
        if (files.NotFound.Count == 0)
        {
            return $"the code of {assemblies} can be read, with the files in {files.Folder}";
        }

        int unread = files.Modules - files.Readable, more = unread - files.NotFound.Sum(static f => f.Count ?? 1);
        string names = $"{string.Join(", ", files.NotFound.Select(Named))}{(more > 0 ? string.Create(c, $" and {more:N0} more") : string.Empty)}";
        string which = unread == files.Modules ? assemblies : string.Create(c, $"{unread:N0} of {assemblies}");
        string advice = files.Folder is null && (more > 0 || files.NotFound.Any(static f => f.LoadedFromMemory is not true))
            ? "; give the folder with the program's files (--program) to have it read"
            : string.Empty;
        string fromMemory = files.NotFound.Any(static f => f.LoadedFromMemory is true) ? "; an assembly loaded from memory has no file, so take a full dump to have its code read" : string.Empty;
        return $"neither the dump nor {files.Folder ?? "this machine"} has the code of {which}: {names}{advice}{fromMemory}";

        string Named(ProgramFileNotFound file) =>
            file.OtherBuildInFolder ? $"{file.Name} (the folder holds another build)"
            : (file.LoadedFromMemory, file.Count) switch
            {
                (true, > 1) => string.Create(c, $"{file.Name} (loaded {file.Count:N0} times from memory)"),
                (true, _) => $"{file.Name} (loaded from memory)",
                (_, > 1) => string.Create(c, $"{file.Name} (loaded {file.Count:N0} times)"),
                _ => file.Name,
            };
    }
}
