// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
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

        HashSet<string> here = Roots(whole);
        HashSet<string> there = Roots(lacking);
        if (corpusCase.RuntimeMajorVersion < 9)
        {
            // Without the metadata of a module, the library does not say where its thread-static fields are (see StaticStorage).
            here.RemoveWhere(root => root.StartsWith(nameof(RootKind.ThreadStatic), StringComparison.Ordinal) && !there.Contains(root));
        }

        Assert.True(here.SetEquals(there), $"Only with the program's files: {string.Join(", ", here.Except(there).Take(10))}. Only without: {string.Join(", ", there.Except(here).Take(10))}.");
    }

    /// <summary>
    /// The runtime's library looks for the type that a field is declared with, and can need memory for it that the dump lacks.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_type_has_the_fields_that_the_runtime_counts(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        nint library = FieldRecords.LibraryOf(runtime);
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong length = (ulong)memory.PointerSize + (2 * sizeof(uint));

        // An image that ngen made has types that this process never used, and the dump then lacks the records of some.
        IEnumerable<ClrType?> types = runtime.Heap.EnumerateObjects(carefully: true).Select(static o => o.Type).Concat(
            corpusCase.IsNetFramework ? [] : runtime.EnumerateModules().SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(t => runtime.GetTypeByMethodTable(t.MethodTable)));
        string[] lacking = [.. from type in types.OfType<ClrType>().DistinctBy(static t => t.MethodTable)
            let known = DacProcess.MethodTableAt(library, type.MethodTable)
            where known is { InstanceFields: not null, StaticFields: not null }
            let found = type.Fields.Length + type.StaticFields.Length + type.ThreadStaticFields.Length
            where found < known.InstanceFields + known.StaticFields
            let next = known.FirstField + (length * (ulong)(type.Fields.Count(f => f.ContainingType == type) + type.StaticFields.Length + type.ThreadStaticFields.Length))
            select $"{type.DisplayName} has {found} of {known.InstanceFields} and {known.StaticFields} fields; the dump {(memory.Read(next, out uint _) ? "has" : "lacks")} the record of the next."];

        Assert.Empty(lacking);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Show_what_types_without_a_base_type_have(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        nint library = FieldRecords.LibraryOf(runtime);
        IDataReader memory = runtime.DataTarget.DataReader;
        HashSet<ulong> ofObjects = [.. runtime.Heap.EnumerateObjects(carefully: true).Select(static o => o.Type?.MethodTable ?? 0)];
        System.Text.StringBuilder text = new();
        int wrong = 0, all = 0, wrongUsed = 0, shown = 0;
        foreach (ulong table in ofObjects.Concat(runtime.EnumerateModules().SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(static t => t.MethodTable)).Distinct())
        {
            if (runtime.GetTypeByMethodTable(table) is not { } type || DacProcess.MethodTableAt(library, table) is not { } known)
            {
                continue;
            }

            all++;
            int own = type.Fields.Count(f => f.ContainingType == type) + type.StaticFields.Length + type.ThreadStaticFields.Length;
            ulong[] owners = [.. Enumerable.Range(0, own).Select(i => memory.ReadPointer(known.FirstField + (16 * (ulong)i)))];
            ulong Class(ulong t) => memory.ReadPointer(t + 40);
            if (known.FirstField == 0 || owners.All(o => Class(o) == Class(table)))
            {
                continue;
            }

            wrong++;
            wrongUsed += ofObjects.Contains(table) ? 1 : 0;
            if (!ofObjects.Contains(table) && shown++ < 14)
            {
                text.AppendLine($"## {type.Name} at {table:x} used {ofObjects.Contains(table)} base {type.BaseType?.Name ?? "none"} parent {known.Parent:x} raw flags {memory.Read<ulong>(table):x} {memory.Read<ulong>(table + 8):x} parent word {memory.ReadPointer(table + 16):x} -> {memory.ReadPointer(memory.ReadPointer(table + 16) & ~3UL):x} module {memory.ReadPointer(table + 24):x} written {memory.ReadPointer(table + 32):x} class {Class(table):x} -> {memory.ReadPointer(Class(table) & ~3UL):x}");
                text.AppendLine($"   {known.InstanceFields} instance {known.StaticFields} static, first {known.FirstField:x}; {string.Join(", ", type.Fields.Select(f => (f.ContainingType == type ? "" : "^") + f.Name))} | {string.Join(", ", type.StaticFields.Select(static f => f.Name))}");
                text.AppendLine($"   owners {string.Join(" ", owners.Select((o, i) => $"{o:x}/{Class(o):x}/{runtime.GetTypeByMethodTable(o)?.Name}/{runtime.GetTypeByMethodTable(known.FirstField + (16 * (ulong)i) + o)?.Name}"))}");
            }
        }

        Assert.Fail($"{wrong} of {all} types, {wrongUsed} used\n{text}");
    }

    /// <summary>
    /// ClrMD reads as many records in a row as a type has fields that its base types do not have. A minidump can lack a base type, and
    /// then what follows the type's own fields is no field of it: the first of another type's, or null.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void No_type_has_a_field_of_another(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        foreach (string dump in corpusCase.Variants.Select(static v => v.Path).Prepend(corpusCase.DumpPath))
        {
            using var session = DumpSession.Open(dump, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            ClrRuntime runtime = session.Runtime!;
            nint library = FieldRecords.LibraryOf(runtime);
            IDataReader memory = runtime.DataTarget.DataReader;
            ulong pointer = (ulong)memory.PointerSize;

            IEnumerable<ClrType?> types = runtime.Heap.EnumerateObjects(carefully: true).Select(static o => o.Type)
                .Concat(runtime.EnumerateModules().SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(t => runtime.GetTypeByMethodTable(t.MethodTable)));
            string[] others = [.. from type in types.OfType<ClrType>().DistinctBy(static t => t.MethodTable)
                let first = DacProcess.MethodTableAt(library, type.MethodTable)?.FirstField ?? 0
                where first != 0
                from i in Enumerable.Range(0, type.Fields.Count(f => f.ContainingType == type) + type.StaticFields.Length + type.ThreadStaticFields.Length)
                let owner = OwnerOf(first + ((ulong)i * (pointer + (2 * sizeof(uint)))))
                where ClassOf(owner) != ClassOf(type.MethodTable)
                select $"{Path.GetFileName(dump)}: {type.DisplayName}, base {type.BaseType?.DisplayName ?? "unknown"}, record {i} of {owner:x}"];

            Assert.Empty(others);

            // .NET Framework can keep how far away the method table is.
            ulong OwnerOf(ulong record) =>
                memory.ReadPointer(record) is var owner && corpusCase.IsNetFramework && !memory.ReadPointer(owner, out _) ? record + owner : owner;

            // The EEClass of a method table, or that of the method table it leads to: with the mark 1, and in .NET Framework with 2, or
            // with 3 by way of a cell.
            ulong? ClassOf(ulong methodTable) => !memory.ReadPointer(methodTable + 16 + (3 * pointer), out ulong leads) ? null
                : (leads & 3) switch
                {
                    0 => leads,
                    3 => memory.ReadPointer(leads & ~3UL, out ulong table) ? ClassOf(table) : null,
                    _ => ClassOf(leads & ~3UL),
                };
        }
    }

    /// <summary>
    /// Another version of the runtime can keep other bits in its records. Read as another version's, they would give wrong
    /// fields without a word, so the records of the runtime's own types have to agree with what its library says of them.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_layout_of_the_records_is_the_one_that_the_runtimes_own_types_have(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        nint library = FieldRecords.LibraryOf(runtime);

        FieldRecordLayout layout = Assert.IsType<FieldRecordLayout>(FieldRecordLayout.Of(runtime, library));

        Assert.Equal(corpusCase.IsNetFramework ? FieldRecordLayout.Framework : FieldRecordLayout.Whole, layout);

        // The library does not say how a field can be accessed, and the metadata does.
        IDataReader memory = runtime.DataTarget.DataReader;
        ClrType[] types = [.. runtime.BaseClassLibrary.EnumerateTypeDefToMethodTableMap().Take(1_000).Select(t => runtime.GetTypeByMethodTable(t.MethodTable)).OfType<ClrType>().Where(static t => t.StaticFields.Length > 0)];
        Assert.NotEmpty(types);
        Assert.All(types, type =>
        {
            Dictionary<int, FieldAttributes> attributes = type.Fields.Where(f => f.ContainingType == type).Cast<ClrField>().Concat(type.StaticFields).Concat(type.ThreadStaticFields).ToDictionary(static f => f.Token, static f => f.Attributes);
            ulong first = DacProcess.MethodTableAt(library, type.MethodTable)!.FirstField;
            for (int i = 0; i < attributes.Count; i++)
            {
                ulong record = first + ((ulong)i * ((ulong)memory.PointerSize + (2 * sizeof(uint))));
                Assert.Equal((attributes[(int)layout.Describe(memory, record)!.Value.Field] & FieldAttributes.FieldAccessMask) == FieldAttributes.Public, layout.ArePublic(memory, record, 1));
            }
        });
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
    // A static field goes by its name, which a computer without the files does not have.
    private static HashSet<string> Roots(DumpSession session) =>
        [.. new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session).Roots.Select(static r => $"{r.Kind}{(r.Kind == RootKind.Stack ? $" of {r.Name}" : "")} {r.Object:x}")];
}
