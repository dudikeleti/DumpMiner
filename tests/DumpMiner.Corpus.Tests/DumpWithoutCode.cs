// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Code;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// A copy of a corpus dump on a computer without the program's files, that lacks the IL of the program, and its metadata too
/// where a test says so. Linux writes both into a dump, so they are taken out there; the heap dumps that Windows writes have
/// neither, and macOS writes both.
/// </summary>
internal sealed class DumpWithoutCode : IDisposable
{
    private const ulong PageSize = 0x1000;
    private readonly MovedDump _moved;

    public DumpWithoutCode(CorpusCase corpusCase, bool withNames = true)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || !withNames, "Memory is taken out of a Linux dump only.");
        List<(ulong Start, ulong End)> code = [];
        using (OpenDump dump = corpusCase.Open())
        {
            // The folder of the program holds libraries too, some of them .NET's own: a computer without it lacks them as well.
            foreach (ClrModule module in dump.Runtime.EnumerateModules().Where(m => OperatingSystem.IsLinux() && m.ImageBase != 0 && m.MetadataLength != 0
                && (withNames ? CodeReader.IsOfProgram(m) : MovedDump.IsMoved(m.Name))))
            {
                if (!withNames)
                {
                    code.Add((module.ImageBase, PageEnd(module.ImageBase + module.Size)));
                    continue;
                }

                // The first page has the headers. The IL is before the metadata, and what comes after is of no use here.
                code.Add((module.ImageBase + PageSize, module.MetadataAddress / PageSize * PageSize));
                code.Add((PageEnd(module.MetadataAddress + module.MetadataLength), PageEnd(module.ImageBase + module.Size)));
            }
        }

        code.RemoveAll(static c => c.Start >= c.End);
        Assert.Equal(OperatingSystem.IsLinux(), code.Count > 0);
        _moved = new MovedDump(corpusCase.DumpPath);
        if (code.Count > 0)
        {
            DumpMemory.Hide(_moved.Path, code);
        }
    }

    /// <summary>Gets the path of the copy.</summary>
    public string Path => _moved.Path;

    public void Dispose() => _moved.Dispose();

    private static ulong PageEnd(ulong address) => (address + PageSize - 1) / PageSize * PageSize;
}
