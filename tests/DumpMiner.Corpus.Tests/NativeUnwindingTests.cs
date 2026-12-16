// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Native unwinding reads the tables a dump holds, which a damaged or hostile dump can fill with anything: each walk
/// still ends, with a note where it stopped early, and never throws.
/// </summary>
public sealed class NativeUnwindingTests
{
    // CONTEXT_AMD64 | CONTEXT_CONTROL | CONTEXT_INTEGER
    private const uint ControlAndInteger = 0x100003;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Walks_over_damaged_memory_end_with_a_note_and_never_throw(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        IDataReader memory = dump.Runtime.DataTarget.DataReader;
        Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");

        ModuleInfo[] modules = [.. dump.Runtime.DataTarget.EnumerateModules()];
        Dictionary<uint, ClrThread> managed = dump.Runtime.Threads.Where(t => t.OSThreadId != 0).DistinctBy(t => t.OSThreadId).ToDictionary(t => t.OSThreadId);
        uint[] threads = [.. (memory is IThreadReader reader ? reader.EnumerateOSThreadIds() : managed.Keys).Distinct()];
        Assert.NotEmpty(threads);

        byte[] buffer = new byte[Marshal.SizeOf<AMD64Context>()];
        Assert.True(threads.Any(t => memory.GetThreadContext(t, ControlAndInteger, buffer)), $"{id}: no thread has registers.");
        var context = X64Registers.From(MemoryMarshal.Read<AMD64Context>(buffer));

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int stopped = 0;
        // More seeds damage other bytes: DUMPMINER_DAMAGE_SEEDS=200 runs a longer search.
        int seeds = int.TryParse(Environment.GetEnvironmentVariable("DUMPMINER_DAMAGE_SEEDS"), out int n) ? n : 1;
        foreach ((ulong seed, int density) in Enumerable.Range(1, seeds).SelectMany(s => ((int[])[2, 6, 10, 14]).Select(d => ((ulong)s, d))))
        {
            var damaged = new DamagedMemory(memory, seed, density);
            using var set = new NativeModuleSet(modules, damaged, _ => null);
            foreach (uint thread in threads)
            {
                ClrStackFrame[] frames = managed.TryGetValue(thread, out ClrThread? clrThread) ? [.. clrThread.EnumerateStackTrace(includeContext: true)] : [];
                NativeEntry[] native = [.. NativeStack.Read(set, damaged, dump.Runtime, thread, frames, cut: false, cancellationToken).OfType<NativeEntry>()];
                Assert.InRange(native.Length, 0, (frames.Length + 1) * NativeStack.MaxNativeFrames);
                foreach (NativeEntry frame in native)
                {
                    _ = frame.Symbol();
                }

                stopped += native.Count(f => f.Note is not null);
            }

            // Every module's tables, also those no walk reaches, asked about instructions all over the module.
            var stack = new StackMemory(damaged);
            foreach (ModuleInfo info in modules.Where(m => m.ImageSize > 0))
            {
                NativeModule module = set.Find(info.ImageBase)!;
                UnwindTable? unwind = module.Unwind;
                ExportTable? exports = module.Exports;
                for (ulong k = 1; k <= 32; k++)
                {
                    X64Registers registers = context.Clone();
                    registers.Rip = module.Base + (k * 0x9E3779B97F4A7C15 % (ulong)info.ImageSize);
                    _ = unwind?.Unwind(registers, stack);
                    _ = unwind?.FunctionStart(registers.Rip);
                    _ = exports?.Find(registers.Rip, unwind);
                }
            }
        }

        // The damage reached the tables: some walk stopped early and said why.
        Assert.True(stopped > 0, $"{id}: no walk over damaged memory stopped early.");
    }

    // The dump's memory with about one byte in 2^density changed, the same bytes on every read; the threads' registers intact.
    private sealed class DamagedMemory(IDataReader memory, ulong seed, int density) : IDataReader
    {
        public string DisplayName => memory.DisplayName;

        public bool IsThreadSafe => memory.IsThreadSafe;

        public OSPlatform TargetPlatform => memory.TargetPlatform;

        public Architecture Architecture => memory.Architecture;

        public int ProcessId => memory.ProcessId;

        public int PointerSize => memory.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => memory.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => memory.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => memory.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer)
        {
            int read = memory.Read(address, buffer);
            for (int i = 0; i < read; i++)
            {
                ulong hash = ((address + (ulong)i) ^ (seed * 0x9E3779B97F4A7C15)) * 0xBF58476D1CE4E5B9;
                hash ^= hash >> 31;
                if ((hash & ((1UL << density) - 1)) == 0)
                {
                    buffer[i] ^= (byte)((hash >> 40) | 1);
                }
            }

            return read;
        }

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged
        {
            value = default;
            return Read(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1))) == Unsafe.SizeOf<T>();
        }

        public T Read<T>(ulong address)
            where T : unmanaged => Read(address, out T value) ? value : default;

        public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

        public ulong ReadPointer(ulong address) => Read<ulong>(address);
    }
}
