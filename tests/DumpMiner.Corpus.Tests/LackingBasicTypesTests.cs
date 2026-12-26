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
    public static TheoryData<string> Cases => [.. CorpusCase.IdsOf("report-in-progress")];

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
        (ulong Type, ulong Owner)[] types = [.. DacProcess.BasicTypesOf(runtime)];
        var withoutTable = new WithoutBasicTypes(dump, runtime);

        using DacProcess lacking = Open(corpusCase, session, withoutTable);
        List<DacFrame> unread = Frames(lacking, runtime);
        using DacProcess supplied = Open(corpusCase, session, withoutTable);
        supplied.BasicTypes = () => types;

        List<DacFrame> whole = Frames(session.Dac, runtime);
        Assert.Contains(unread, static f => f.Failed);
        Assert.DoesNotContain(whole, f => f.Failed && !LacksItsVariables(f));
        Assert.Equal(whole.Select(Show), Frames(supplied, runtime).Select(Show));

        // Where the variables of a method's code are is kept with the map from the code to the method's IL.
        bool LacksItsVariables(DacFrame frame) => OperatingSystem.IsWindows() && CorpusCase.LaterCode(session, frame.InstructionPointer, runtime.GetMethodByInstructionPointer(frame.InstructionPointer)!.MethodDesc) is not null;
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
    private sealed class WithoutBasicTypes(IDataReader dump, ClrRuntime runtime) : IDataReader
    {
        private readonly Dictionary<ulong, ClrElementType> _types = DacProcess.BasicTypesOf(runtime).ToDictionary(
            static t => t.Type,
            t => t.Type == runtime.Heap.StringType.MethodTable ? ClrElementType.String
                : t.Type == runtime.Heap.ObjectType.MethodTable ? ClrElementType.Object
                : runtime.GetTypeByMethodTable(t.Type)!.ElementType);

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
            dump.Read(address, buffer) is var count && count == sizeof(ulong)
            && _types.TryGetValue(BinaryPrimitives.ReadUInt64LittleEndian(buffer), out ClrElementType type)
            && Entry(address, type, ClrElementType.Int32) && Entry(address, type, ClrElementType.Double) ? 0 : count;

        private bool Entry(ulong address, ClrElementType type, ClrElementType other) =>
            dump.ReadPointer(address + (ulong)(((long)other - (long)type) * sizeof(ulong)), out ulong entry) && _types.TryGetValue(entry, out ClrElementType found) && found == other;

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged => dump.Read(address, out value);

        public T Read<T>(ulong address)
            where T : unmanaged => dump.Read<T>(address);

        public bool ReadPointer(ulong address, out ulong value) => dump.ReadPointer(address, out value);

        public ulong ReadPointer(ulong address) => dump.ReadPointer(address);
    }
}
