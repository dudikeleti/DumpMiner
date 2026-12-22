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

        int unread = files.Modules - files.Readable;
        string more = unread > files.NotFound.Count ? string.Create(c, $" and {unread - files.NotFound.Count:N0} more") : string.Empty;
        string names = $"{string.Join(", ", files.NotFound.Select(static f => f.OtherBuildInFolder ? $"{f.Name} (the folder holds another build)" : f.Name))}{more}";
        string which = unread == files.Modules ? assemblies : string.Create(c, $"{unread:N0} of {assemblies}");
        return files.Folder is { } folder
            ? $"neither the dump nor {folder} has the code of {which}: {names}"
            : $"neither the dump nor this machine has the code of {which}: {names}; give the folder with the program's files (--program) to have it read";
    }
}
