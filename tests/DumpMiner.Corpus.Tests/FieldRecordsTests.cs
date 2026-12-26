// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The fields of the program's types in a dump that is read without the program's files, against those of the same dump read
/// with them, which the runtime's library describes.
/// </summary>
public sealed class FieldRecordsTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Fields_are_where_they_are_with_the_programs_files(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "A dump of macOS has the metadata of the program's files.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var without = new DumpWithoutCode(corpusCase, withNames: false);
        using var whole = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var lacking = DumpSession.Open(without.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        Dictionary<ulong, ClrType> with = TypesOfProgram(whole);
        Dictionary<ulong, ClrType> unnamed = TypesOfProgram(lacking);
        Assert.Equal(with.Keys.Order(), unnamed.Keys.Order());
        Assert.All(with, type => Assert.Equal(Describe(type.Value), Describe(unnamed[type.Key])));

        ClrAppDomain[] domains = [.. whole.Runtime!.AppDomains];
        ClrAppDomain[] others = [.. lacking.Runtime!.AppDomains];
        ClrType[] statics = [.. with.Values.Where(static t => t.StaticFields.Length > 0)];
        Assert.NotEmpty(statics);
        Assert.All(statics, type => Assert.Equal(Values(type, type, domains), Values(type, unnamed[type.MethodTable], others)));
        Assert.Equal(Roots(whole), Roots(lacking));
    }

    private static Dictionary<ulong, ClrType> TypesOfProgram(DumpSession session) => session.Runtime!.EnumerateModules().Where(CodeReader.IsOfProgram)
        .SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(t => session.Runtime.GetTypeByMethodTable(t.MethodTable))
        .Concat(session.Runtime.Heap.EnumerateObjects(carefully: true).Select(static o => o.Type)).OfType<ClrType>()
        .Where(static t => t.Module is { } module && CodeReader.IsOfProgram(module)).DistinctBy(static t => t.MethodTable).ToDictionary(static t => t.MethodTable);

    // A field's own type is left out: only the metadata has it.
    private static string[] Describe(ClrType type) =>
    [
        .. type.Fields.Select(static f => $"0x{f.Token:x8} at {f.Offset}: {Kind(f)}"),
        .. type.StaticFields.Select(static f => $"static 0x{f.Token:x8}: {KindOfStatic(f)}"),
        .. type.ThreadStaticFields.Select(static f => $"thread-static 0x{f.Token:x8}: {KindOfStatic(f)}"),
    ];

    // ClrMD types a reference field whose type the runtime never loaded as System.Void.
    private static ClrElementType Kind(ClrField field) => field.IsObjectReference || field.Type is { DisplayName: "System.Void" } ? ClrElementType.Class : field.ElementType;

    // The runtime keeps a static struct in a box, so its record is that of a reference.
    private static ClrElementType KindOfStatic(ClrField field) => field.ElementType == ClrElementType.Struct ? ClrElementType.Class : Kind(field);

    // What the fields that hold references with the program's files have.
    private static ulong[] Values(ClrType named, ClrType type, ClrAppDomain[] domains) =>
    [
        .. named.StaticFields.Where(static f => f.IsObjectReference).Join(type.StaticFields, static f => f.Token, static f => f.Token, static (_, f) => f)
            .SelectMany(f => domains.SelectMany(d => new[] { f.GetAddress(d), f.ReadObject(d).Address })),
    ];

    // What keeps the heap alive, by the kind of each root and its object.
    private static string[] Roots(DumpSession session) =>
        [.. new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session).Roots.Select(static r => $"{r.Kind} {r.Object:x}").Order(StringComparer.Ordinal)];
}
