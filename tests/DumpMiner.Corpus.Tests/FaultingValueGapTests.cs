// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What was null or zero, in dumps that lack one of the things that the search reads beside the code.</summary>
public sealed class FaultingValueGapTests : FaultingValueChecks
{
    // The same where the program is gone, as on another machine: the dump then lacks the code of what the compiler put into a
    // caller, such as a getter, and the finder may not take what is left for all there is.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_file_of_the_program(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        bool[] nativeCode = OperatingSystem.IsLinux() ? [true, false] : [true];
        string[] paths = [corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)];
        List<(ulong Start, ulong End)> away = [];
        if (OperatingSystem.IsLinux())
        {
            // A dump has some of the program's code in it too, and these methods are so many and so small that it has all of
            // theirs. A minidump does not tell where, and it is of the same process.
            using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            away = CorpusCase.IntermediateCodeAwayFromFrames(session);
            Assert.NotEmpty(away);
        }

        foreach ((string path, bool withNativeCode) in paths.SelectMany(p => nativeCode.Select(n => (p, n))))
        {
            AssertSameWithout(corpusCase, path, withNativeCode ? away : [.. away, .. AwayFromFrames(corpusCase, path, withMaps: true)], Program);
        }
    }

    // The same for a minidump that lacks what some of the calls reach, as each does by chance: that the dump does not tell the
    // method which returned a value is no sign that the value is of another expression.
    [Theory]
    [MemberData(nameof(Variants))]
    public void What_was_null_is_never_named_wrong_without_what_some_of_the_calls_reach(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        ulong[] cells;
        List<(ulong Start, ulong End)> last;
        List<(ulong Start, ulong End)> next;
        List<(ulong Start, ulong End)> code;
        using (DumpSession session = DumpSession.Open(variant.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            cells = [.. CorpusCase.CellsOfCalls(session)];
            last = [.. CorpusCase.CellsAtThrows(session, next: false).Select(static c => (c, c + sizeof(ulong)))];
            next = [.. CorpusCase.CellsAtThrows(session, next: true).Select(static c => (c, c + sizeof(ulong)))];
        }

        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            code = CorpusCase.IntermediateCodeAwayFromFrames(session);
        }

        Assert.NotEmpty(cells);
        for (int half = 0; half < 2; half++)
        {
            List<(ulong Start, ulong End)> away = [.. cells.Where((_, i) => i % 2 == half).Select(static c => (c, c + sizeof(ulong)))];
            AssertSameWithout(corpusCase, variant.Path, away);
            AssertSameWithout(corpusCase, variant.Path, [.. away, .. code], Program);
        }

        // And without only what the code called last before it failed: all else tells what the value can be of.
        AssertSameWithout(corpusCase, variant.Path, last);

        // Or without what it would have called next, where the machine has the program's files and lacks those of a library: some of the
        // methods that can have given the value are then read, and others are not.
        AssertSameWithout(corpusCase, variant.Path, [.. next, .. code], Library);
    }

    // The same without the metadata of the modules, whose files are there. The runtime's data access library then does not tell
    // the whole name of a type, such as what a list is of.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_metadata_of_the_modules(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> metadata;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            metadata = [.. session.Runtime!.EnumerateModules().Where(static m => m.MetadataAddress != 0).Select(static m => (m.MetadataAddress, m.MetadataAddress + m.MetadataLength))];
        }

        Assert.NotEmpty(metadata);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            AssertSameWithout(corpusCase, dump, metadata);
        }
    }

    // The same with all of the code, and without one of the other things that dumps of Windows lack: the maps, or the basic types.
    // The code then tells what a value is of, and not which statement needed it, or which method a frame is of.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_maps_or_the_basic_types(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> maps;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            maps = [.. Maps(session, all: true)];
        }

        List<(ulong Start, ulong End)> basicTypes = [.. LackingBasicTypesTests.Memory(corpusCase)];
        Assert.NotEmpty(maps);
        Assert.NotEmpty(basicTypes);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            AssertSameWithout(corpusCase, dump, maps);
            AssertSameWithout(corpusCase, dump, basicTypes);
        }
    }

    // The same without what the runtime keeps of the program's structs: the name of a method then does not have the struct that it
    // is of.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_types_of_the_structs(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> structs;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            structs = [.. session.Runtime!.EnumerateModules().Where(CodeReader.IsOfProgram).SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(static t => t.MethodTable)
                .Where(t => session.Runtime.GetTypeByMethodTable(t) is { IsValueType: true }).Select(static t => (t, t + LackingBasicTypesTests.MethodTableSize))];
        }

        Assert.NotEmpty(structs);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            AssertSameWithout(corpusCase, dump, structs);
        }
    }

    // What an object left behind can look like an array of any length where the dump lacks the objects around it, and the element
    // that the code read would be in that array. Without the maps nothing but its address tells which element it was.
    [Theory]
    [MemberData(nameof(ReleaseShapes))]
    public void What_was_null_is_in_no_array_that_ends_behind_the_heap(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> maps;
        ulong[] first;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            maps = [.. Maps(session, all: true)];
            first = [.. session.Runtime!.Heap.Segments.Select(static s => s.EnumerateObjects().FirstOrDefault(static o => o is { IsArray: true, Type.ComponentSize: sizeof(int) }).Address).Where(static a => a != 0)];
        }

        Assert.NotEmpty(first);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            foreach (ulong array in first)
            {
                DumpMemory.Write(copy, array + sizeof(ulong), int.MaxValue);
            }

            AssertSameWithout(corpusCase, copy, maps);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // The same with the first character alone of each text that is written in the code, and without the length of the program's
    // arrays: the rest of an object can be on a page that the dump lacks, and what is there is not all of the text.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_from_the_start_of_the_texts_and_arrays(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> texts = [];
        List<(ulong Start, ulong End)> lengths = [];
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            foreach (ClrObject text in session.Runtime!.Heap.Segments.Where(static s => s.Kind is GCSegmentKind.Frozen or GCSegmentKind.Pinned).SelectMany(static s => s.EnumerateObjects()))
            {
                // A string is its method table, its length, then its characters.
                ulong characters = text.Address + sizeof(ulong) + sizeof(int);
                if (text.Type?.IsString == true && session.Runtime.DataTarget.DataReader.Read(text.Address + sizeof(ulong), out int length) && length > 1)
                {
                    texts.Add((characters + sizeof(char), characters + ((ulong)length * sizeof(char))));
                }
            }

            foreach (ClrObject array in session.Runtime.Heap.EnumerateObjects().Where(static o => o.IsArray && (o.Type!.Name == "System.Int32[]" || (o.Type.ComponentType is { } type && CodeReader.IsOfProgram(type.Module)))))
            {
                lengths.Add((array.Address + sizeof(ulong), array.Address + sizeof(ulong) + sizeof(int)));
            }
        }

        Assert.NotEmpty(texts);
        Assert.NotEmpty(lengths);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            // A core with more than 10,000 parts is not opened, and each place that is gone makes one more.
            foreach ((ulong, ulong)[] part in texts.Concat(lengths).Chunk(6_000))
            {
                AssertSameWithout(corpusCase, dump, [.. part]);
            }
        }
    }
}
