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
    public static TheoryData<string> Cases => [.. CorpusCase.CorpusDirectory is null ? [CorpusCase.NoCorpus] : CorpusCase.IdsOf("report-in-progress")];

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
        var withoutTable = new WithoutBasicTypes(dump, types.ToDictionary(static t => t.Type, t => Number(t.Type)));

        using DacProcess lacking = Open(session, withoutTable);
        List<DacFrame> unread = Frames(lacking, runtime);
        using DacProcess supplied = Open(session, withoutTable);
        supplied.BasicTypes = () => types;

        List<DacFrame> whole = Frames(session.Dac, runtime);
        Assert.Contains(unread, static f => f.Failed);
        Assert.DoesNotContain(whole, static f => f.Failed);
        Assert.Equal(whole.Select(Show), Frames(supplied, runtime).Select(Show));

        DacProcess Open(DumpSession session, IDataReader reader)
        {
            string dacPath = session.Summary.Runtimes.Single(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName).Dac!.Path;
            DacProcess? dac = DacProcess.TryCreate(reader, DumpModules.Images(dump, runtime), DumpModules.FlatImages(dump, runtime, session.MemoryMap), session.Files, dacPath, runtime.ClrInfo.ModuleInfo.ImageBase, corpusCase.OpenOptions.VerifyDacSignature, out string? failure);
            Assert.True(dac is not null, failure);
            return dac;
        }

        ClrElementType Number(ulong type) =>
            type == runtime.Heap.StringType.MethodTable ? ClrElementType.String
            : type == runtime.Heap.ObjectType.MethodTable ? ClrElementType.Object
            : runtime.GetTypeByMethodTable(type)!.ElementType;
    }

    private static List<DacFrame> Frames(DacProcess dac, ClrRuntime runtime) => [.. runtime.Threads.Where(static t => t.IsAlive).SelectMany(t => dac.Frames(t.OSThreadId) ?? [])];

    private static string Show(DacFrame frame) =>
        $"{frame.InstructionPointer:x}: {string.Join("; ", (frame.ReadArguments ?? []).Select(Show))} | {string.Join("; ", (frame.ReadLocals ?? []).Select(Show))}";

    private static string Show(DacVariable? variable) =>
        variable is null ? "not read" : $"{variable.Name} {variable.Flags} {(variable.Bytes is { } bytes ? Convert.ToHexString(bytes) : "no data")} at {variable.Home:x}";

    // The table holds the method tables of the types in the order of ECMA-335's numbers for them.
    private sealed class WithoutBasicTypes(IDataReader dump, Dictionary<ulong, ClrElementType> types) : IDataReader
    {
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
            && types.TryGetValue(BinaryPrimitives.ReadUInt64LittleEndian(buffer), out ClrElementType type)
            && Entry(address, type, ClrElementType.Int32) && Entry(address, type, ClrElementType.Double) ? 0 : count;

        private bool Entry(ulong address, ClrElementType type, ClrElementType other) =>
            dump.ReadPointer(address + (ulong)(((long)other - (long)type) * sizeof(ulong)), out ulong entry) && types.TryGetValue(entry, out ClrElementType found) && found == other;

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged => dump.Read(address, out value);

        public T Read<T>(ulong address)
            where T : unmanaged => dump.Read<T>(address);

        public bool ReadPointer(ulong address, out ulong value) => dump.ReadPointer(address, out value);

        public ulong ReadPointer(ulong address) => dump.ReadPointer(address);
    }
}
