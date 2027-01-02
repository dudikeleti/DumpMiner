// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// A corpus dump that lacks the images of the assemblies that the process loaded from bytes. The heap dumps that Windows
/// writes do, since such an image lies in memory backed by the page file, and only its metadata is saved. From a copy of a
/// Linux dump the images are taken out.
/// </summary>
internal sealed class DumpWithoutImages : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-images-").FullName;

    public DumpWithoutImages(CorpusCase corpusCase)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is taken out of a Linux dump only.");
        Path = corpusCase.DumpPath;
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        List<(ulong Start, ulong End)> images;
        using (OpenDump dump = corpusCase.Open())
        {
            images = [.. dump.Runtime.EnumerateModules()
                .Where(static m => !m.IsDynamic && m.ImageBase != 0 && !(m.Name ?? m.AssemblyName ?? "/").Contains('/', StringComparison.Ordinal))
                .Select(static m => (m.ImageBase, m.ImageBase + m.Size))];
        }

        Assert.NotEmpty(images);
        Path = System.IO.Path.Combine(_folder, "dump.dmp");
        File.Copy(corpusCase.DumpPath, Path);
        DumpMemory.Hide(Path, images);
    }

    /// <summary>Gets the path of the dump.</summary>
    public string Path { get; }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
