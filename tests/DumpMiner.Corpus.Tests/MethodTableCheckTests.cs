// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// What is given to the runtime's library as a method's descriptor. On Linux and macOS the library of any version can end the process on
/// memory that is none, so a check that let too much through ends the run of these tests, and one that let too little leaves methods out.
/// </summary>
public sealed class MethodTableCheckTests
{
    // Of the types of a dump, enough to have thousands of each kind of address.
    private const int MaxTypes = 2_000;

    // A method table's own words, and those of the records that the runtime puts behind it.
    private const int WordsOfTable = 40;

    private const int WordsOfClass = 12;

    private const int WordsOfModule = 256;

    private const int WordsOfObject = 12;

    private const int Stacks = 3, FreeRegions = 3, WordsOfStack = 100;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_method_has_a_descriptor_that_can_be_one(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, "The check is made for the libraries of .NET, on Linux and macOS.");
        using DumpSession session = Open(corpusCase);
        ClrRuntime runtime = session.Runtime!;
        IDataReader memory = runtime.DataTarget.DataReader;

        ClrMethod[] methods = [.. Types(runtime).SelectMany(static t => t.Methods).Concat(runtime.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Select(static f => f.Method).OfType<ClrMethod>())
            .Where(static m => m.MethodDesc != 0).DistinctBy(static m => m.MethodDesc)];

        Assert.NotEmpty(methods);
        Assert.Empty(methods.Where(m => !MethodTableCheck.IsPossibleMethod(memory, m.MethodDesc, corpusCase.RuntimeMajorVersion >= 9)).Select(static m => $"{m.MethodDesc:x} {m.Signature}"));
        Assert.Empty(Types(runtime).Where(t => !MethodTableCheck.IsPossible(memory, t.MethodTable)).Select(static t => $"{t.MethodTable:x} {t.DisplayName}"));
    }

    /// <summary>
    /// A person can give the address of a method table for that of a method, and a rule can read one where the code of the runtime
    /// looks like a stub.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void An_address_in_the_runtimes_records_that_is_no_descriptor_names_no_method(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        ClrRuntime runtime = session.Runtime!;
        IDataReader memory = runtime.DataTarget.DataReader;
        uint pointer = (uint)memory.PointerSize;

        // The runtime makes some types that no assembly has, such as those for what async methods keep while they wait.
        ClrObject[] objects = [.. runtime.Heap.EnumerateObjects().Where(static o => o.IsValid).DistinctBy(static o => o.Type!.MethodTable)];
        ulong[] tables = [.. Types(runtime).Take(MaxTypes).Concat(objects.Select(static o => o.Type!)).Select(static t => t.MethodTable).Distinct()];
        ulong[] classes = [.. tables.Select(t => memory.ReadPointer(t + 16 + (3 * pointer), out ulong eeClass) ? eeClass : 0).Where(static c => c != 0 && (c & 3) == 0)];
        ulong[] modules = [.. runtime.EnumerateModules().Select(static m => m.Address)];
        Assert.All((ulong[])[.. tables, .. modules, ulong.MaxValue], a => Assert.Null(runtime.GetMethodByHandle(a)));

        // The descriptors of a type's methods can come right behind its method table, so what is there can name one, but no other.
        IEnumerable<ulong> words = [.. Words(tables, WordsOfTable), .. Words(classes, WordsOfClass), .. Words(modules, WordsOfModule)];
        Assert.All(words.Distinct(), a => Assert.Equal(a, runtime.GetMethodByHandle(a)?.MethodDesc ?? a));

        // Two objects that lead to each other can look like a descriptor and its method table, and so can the last one with what is behind it.
        ulong[] stacks = [.. StackBounds.Read(runtime).Values.Take(Stacks).Select(s => s.Base - (WordsOfStack * pointer))];
        ulong[] ends = [.. runtime.Heap.Segments.Select(static s => s.ObjectRange.End)];
        // Memory that the garbage collector keeps for later still holds what was there.
        ulong[] free = [.. runtime.EnumerateClrNativeHeaps().Where(MemoryComposition.IsFreeRegion).Select(static h => h.MemoryRange.Start).Take(FreeRegions)];
        Assert.All((ulong[])[.. Words([.. objects.Select(static o => o.Address), .. ends], WordsOfObject), .. Words([.. stacks, .. free], WordsOfStack)],
            a => Assert.Null(ClrCode.MethodDescribedAt(runtime, a)));

        IEnumerable<ulong> Words(ulong[] starts, int count) => starts.SelectMany(s => Enumerable.Range(0, count).Select(i => s + ((ulong)i * pointer)));
    }

    private static DumpSession Open(CorpusCase corpusCase) => DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

    private static IEnumerable<ClrType> Types(ClrRuntime runtime) =>
        runtime.EnumerateModules().SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(t => runtime.GetTypeByMethodTable(t.MethodTable)).OfType<ClrType>();
}
