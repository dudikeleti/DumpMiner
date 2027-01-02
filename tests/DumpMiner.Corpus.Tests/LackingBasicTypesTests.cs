// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The variables of a dump without the runtime's table of basic types, as the heap dumps that .NET 10 writes on Windows
/// are. Every dump is read here as though it lacked the table.
/// </summary>
public sealed class LackingBasicTypesTests
{
    internal const ulong MethodTableSize = 8 * sizeof(ulong);

    public static TheoryData<string> Cases => [.. CorpusCase.IdsOf("report-in-progress")];

    public static TheoryData<string, bool> CasesWithAndWithoutTable => [.. CorpusCase.IdsOf("report-in-progress").SelectMany(static id => ((string, bool)[])[(id, true), (id, false)])];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Variables_are_read_as_in_a_dump_that_has_the_table(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        IDataReader dump = session.Target.DataReader;
        Assert.SkipUnless(dump.Architecture == Architecture.X64, "Variables are read on x64 only.");
        Assert.True(session.Dac is not null, session.DacFailure);
        (ClrElementType Kind, ulong MethodTable)[] types = [.. DacProcess.BasicTypesOf(runtime)];
        var withoutTable = new WithoutBasicTypes(dump, runtime);

        using DacProcess lacking = Open(corpusCase, session, withoutTable);
        List<DacFrame> unread = Frames(lacking, runtime);
        using DacProcess supplied = Open(corpusCase, session, withoutTable);
        supplied.BasicTypes = () => types;

        Assert.Equal(types.Length, supplied.LackingBasicTypes().Count);
        Assert.All(supplied.LackingBasicTypes(), e => Assert.Equal(e.Value, dump.ReadPointer(e.Key)));
        List<DacFrame> whole = Frames(session.Dac, runtime);
        Assert.Contains(unread, static f => f.Failed);
        Assert.DoesNotContain(whole, f => f.Failed && !LacksItsVariables(f));
        Assert.Equal(whole.Select(Show), Frames(supplied, runtime).Select(Show));

        // Where the variables of a method's code are is kept with the map from the code to the method's IL.
        bool LacksItsVariables(DacFrame frame) => OperatingSystem.IsWindows() && CorpusCase.LaterCode(session, frame.InstructionPointer, runtime.GetMethodByInstructionPointer(frame.InstructionPointer)!.MethodDesc) is not null;
    }

    /// <summary>
    /// A minidump that .NET 8 or 10 writes on Windows has nothing of <c>int</c> and the like: neither the table nor the types,
    /// but for <c>string</c> and <c>object</c>. One of Linux has the table, and can lack the types. No entry of the table is then
    /// taken for that of another type, and a variable of such a type still has its place and its bytes.
    /// </summary>
    [Theory]
    [MemberData(nameof(CasesWithAndWithoutTable))]
    public void Variables_are_read_where_the_dump_has_nothing_of_their_types(string id, bool withTable)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        Assert.SkipUnless(session.Target.DataReader.Architecture == Architecture.X64, "Variables are read on x64 only.");
        Assert.True(session.Dac is not null, session.DacFailure);
        using DacProcess few = Open(corpusCase, session, new WithoutBasicTypes(session.Target.DataReader, runtime, withTable, withTypes: false));
        (ClrElementType Kind, ulong MethodTable)[] objects = [.. DacProcess.BasicTypesOf(runtime).Where(static t => t.Kind is ClrElementType.String or ClrElementType.Object)];
        few.BasicTypes = () => objects;

        List<DacVariable?> whole = Variables(session.Dac);
        List<DacVariable?> read = Variables(few);
        Assert.Equal(whole.Count, read.Count);
        int numbers = 0;
        foreach ((DacVariable? expected, DacVariable? found) in whole.Zip(read))
        {
            if (expected is null)
            {
                continue;
            }

            Assert.True(found is not null, Show(expected));
            Assert.Equal((expected.Name, expected.Home, expected.InRegister), (found.Name, found.Home, found.InRegister));
            Assert.True(found.Flags == 0 || (found.Flags == expected.Flags && (expected.Flags & DacValueFlags.Primitive) == 0), $"{Show(expected)} reads {Show(found)}");
            Assert.Equal(expected.Bytes is null, found.Bytes is null);
            if (expected.Bytes is { } bytes)
            {
                Assert.Equal(bytes, found.Bytes![..bytes.Length]);
            }

            numbers += (expected.Flags & DacValueFlags.Primitive) != 0 ? 1 : 0;
        }

        Assert.True(numbers > 0, "No variable is a number.");
        Assert.Equal(withTable ? 0 : objects.Length, few.LackingBasicTypes().Count);
        Assert.All(few.LackingBasicTypes(), e => Assert.Equal(e.Value, session.Target.DataReader.ReadPointer(e.Key)));

        List<DacVariable?> Variables(DacProcess dac) => [.. Frames(dac, runtime).SelectMany(static f => (f.ReadArguments ?? []).Concat(f.ReadLocals ?? []))];
    }

    /// <summary>
    /// ClrMD reads the type of every field as in a dump that has the table: as the session opens it when the dump lacks the
    /// table, as those of .NET 10 on Windows do, and from a copy of a Linux dump that the table is taken out of.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Fields_have_the_types_of_a_dump_that_has_the_table(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        Assert.False(BasicTypeTable.IsMissing(session.Runtime!));
        List<string> fields = Fields(session.Runtime!);
        Assert.True(fields.Count > 1000, $"Only {fields.Count} fields were read.");
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");

        using DacProcess dac = Open(corpusCase, session, new WithoutBasicTypes(session.Target.DataReader, session.Runtime!));
        dac.BasicTypes = () => DacProcess.BasicTypesOf(session.Runtime!);
        string copy = Path.Combine(Directory.CreateTempSubdirectory("dumpminer-table-").FullName, "dump.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, dac.LackingBasicTypes().Keys.Select(static entry => (entry, entry + sizeof(ulong))));
            using (OpenDump lacking = corpusCase.Open(copy))
            {
                Assert.True(BasicTypeTable.IsMissing(lacking.Runtime));
                Assert.NotEqual(fields, Fields(lacking.Runtime));
            }

            using DumpSession supplied = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            Assert.Equal(fields, Fields(supplied.Runtime!));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(copy)!, recursive: true);
        }
    }

    /// <summary>
    /// The memory that a minidump of .NET 8 or 10 on Windows lacks of the basic types: their entries in the runtime's table,
    /// and the types themselves but for <c>string</c> and <c>object</c>.
    /// </summary>
    internal static IReadOnlyList<(ulong Start, ulong End)> Memory(CorpusCase corpusCase)
    {
        // A minidump of Linux has the table, and does not tell the types in it. The heap dump of the same process does.
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        using DacProcess lacking = Open(corpusCase, session, new WithoutBasicTypes(session.Target.DataReader, runtime));
        lacking.BasicTypes = () => DacProcess.BasicTypesOf(runtime);
        return
        [
            .. lacking.LackingBasicTypes().Keys.Select(static entry => (entry, entry + sizeof(ulong))),
            .. DacProcess.BasicTypesOf(runtime).Where(static t => t.Kind.IsPrimitive).Select(static t => (t.MethodTable, t.MethodTable + MethodTableSize)),
        ];
    }

    private static List<string> Fields(ClrRuntime runtime) =>
    [
        .. runtime.Heap.EnumerateObjects().Select(static o => o.Type).OfType<ClrType>().DistinctBy(static t => t.MethodTable).OrderBy(static t => t.MethodTable)
            .SelectMany(static t => t.Fields.Select(f => $"{t.Name}.{f.Name} at {f.Offset}: {f.ElementType} {f.Type?.Name ?? "of no type"}")),
    ];

    private static DacProcess Open(CorpusCase corpusCase, DumpSession session, IDataReader reader)
    {
        ClrRuntime runtime = session.Runtime!;
        IDataReader dump = session.Target.DataReader;
        string dacPath = session.Summary.Runtimes.Single(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName).Dac!.Path;
        DacProcess? dac = DacProcess.TryCreate(reader, DumpModules.Images(dump, runtime), DumpModules.FlatImages(dump, runtime, session.MemoryMap), session.Files, dacPath, runtime.ClrInfo.ModuleInfo.ImageBase, corpusCase.OpenOptions.VerifyDacSignature, out string? failure);
        Assert.True(dac is not null, failure);
        return dac;
    }

    private static List<DacFrame> Frames(DacProcess dac, ClrRuntime runtime) => [.. runtime.Threads.Where(static t => t.IsAlive).SelectMany(t => dac.Frames(t.OSThreadId) ?? [])];

    private static string Show(DacFrame frame) =>
        $"{frame.InstructionPointer:x}: {string.Join("; ", (frame.ReadArguments ?? []).Select(Show))} | {string.Join("; ", (frame.ReadLocals ?? []).Select(Show))}";

    private static string Show(DacVariable? variable) =>
        variable is null ? "not read" : $"{variable.Name} {variable.Flags} {(variable.Bytes is { } bytes ? Convert.ToHexString(bytes) : "no data")} at {variable.Home:x}";

    // The table holds the method tables of the types in the order of ECMA-335's numbers for them.
    private sealed class WithoutBasicTypes(IDataReader dump, ClrRuntime runtime, bool withTable = false, bool withTypes = true) : IDataReader
    {
        private readonly Dictionary<ulong, ClrElementType> _types = DacProcess.BasicTypesOf(runtime).ToDictionary(static t => t.MethodTable, static t => t.Kind);

        public string DisplayName => dump.DisplayName;

        public bool IsThreadSafe => dump.IsThreadSafe;

        public OSPlatform TargetPlatform => dump.TargetPlatform;

        public Architecture Architecture => dump.Architecture;

        public int ProcessId => dump.ProcessId;

        public int PointerSize => dump.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => dump.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => dump.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer) =>
            !withTypes && _types.Any(t => t.Value.IsPrimitive && address >= t.Key && address < t.Key + MethodTableSize) ? 0
            : dump.Read(address, buffer) is var count && !withTable && count == sizeof(ulong)
            && _types.TryGetValue(BinaryPrimitives.ReadUInt64LittleEndian(buffer), out ClrElementType type)
            && Entry(address, type, ClrElementType.Int32) && Entry(address, type, ClrElementType.Double) ? 0 : count;

        private bool Entry(ulong address, ClrElementType type, ClrElementType other) =>
            dump.ReadPointer(address + (ulong)(((long)other - (long)type) * sizeof(ulong)), out ulong entry) && _types.TryGetValue(entry, out ClrElementType found) && found == other;

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged => dump.Read(address, out value);

        public T Read<T>(ulong address)
            where T : unmanaged => dump.Read<T>(address);

        public bool ReadPointer(ulong address, out ulong value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(ulong)];
            bool read = Read(address, bytes) == bytes.Length;
            value = read ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : 0;
            return read;
        }

        public ulong ReadPointer(ulong address) => ReadPointer(address, out ulong value) ? value : 0;
    }
}
