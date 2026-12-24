// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0
#pragma warning disable
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;
namespace DumpMiner.Tests.Corpus;
public sealed class ZzProbe
{
    [Fact]
    public void Scan()
    {
        foreach (string id in CorpusCase.Ids().Select(r => (string)r.Data))
        {
            var log = new StringBuilder();
            try { One(id, log); } catch (Exception e) { log.AppendLine($"{id} {e.GetType().Name} {e.Message}"); }
            Console.WriteLine(log.ToString().TrimEnd());
        }
    }

    private static void One(string id, StringBuilder log)
    {
        var c = CorpusCase.Load(id);
        using OpenDump dump = c.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        var ids = dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0).Select(t => t.OSThreadId).ToHashSet();
        using OpenDump unlisted = c.Open(new Later(reader, ids));
        log.AppendLine($"== {id}");
        foreach (ClrThread t in dump.Runtime.Threads.Where(t => ids.Contains(t.OSThreadId) && t.CurrentException is null))
        {
            ClrThread u = unlisted.Runtime.Threads.Single(x => x.Address == t.Address);
            var with = t.EnumerateStackRoots().ToList(); var without = u.EnumerateStackRoots().ToList();
            log.AppendLine($" thread {t.ManagedThreadId} {t.GCMode} base {t.StackBase:x} limit {t.StackLimit:x} roots {with.Count} / {without.Count}, managed frames alike {with.Where(r => r.StackFrame?.InstructionPointer is > 0).Select(r => (r.Address, r.StackFrame.StackPointer)).ToHashSet().SetEquals(without.Where(r => r.StackFrame?.InstructionPointer is > 0).Select(r => (r.Address, r.StackFrame.StackPointer)))}: {string.Join(" | ", t.EnumerateStackTrace().Take(5).Select(f => f.FrameName ?? f.Method?.Name))}");
            foreach (var (k, l) in new[] { ("with", with), ("without", without) })
                foreach (var r in l.Where(r => r.StackFrame?.InstructionPointer is not > 0 || !r.Object.IsValid || r.Address == 0).Take(8))
                    log.AppendLine($"   {k} at {r.Address:x} obj {r.Object.Address:x} valid {r.Object.IsValid} interior {r.IsInterior} reg {r.RegisterName} {r.RegisterOffset} frame {r.StackFrame?.FrameName ?? r.StackFrame?.Method?.Name} ip {r.StackFrame?.InstructionPointer:x} sp {r.StackFrame?.StackPointer:x}");
        }
    }

    private sealed class Later(IDataReader d, HashSet<uint> th) : IDataReader, IThreadReader {
 public string DisplayName => d.DisplayName; public bool IsThreadSafe => d.IsThreadSafe; public OSPlatform TargetPlatform => d.TargetPlatform; public Architecture Architecture => d.Architecture; public int ProcessId => d.ProcessId; public int PointerSize => d.PointerSize;
 public IEnumerable<ModuleInfo> EnumerateModules() => d.EnumerateModules();
 public IEnumerable<uint> EnumerateOSThreadIds() => ((IThreadReader)d).EnumerateOSThreadIds().Where(t => !th.Contains(t));
 public ulong GetThreadTeb(uint i) => ((IThreadReader)d).GetThreadTeb(i);
 public bool GetThreadContext(uint i, uint f, Span<byte> c) => !th.Contains(i) && d.GetThreadContext(i, f, c);
 public void FlushCachedData() => d.FlushCachedData(); public int Read(ulong a, Span<byte> b) => d.Read(a, b);
 public bool Read<T>(ulong a, out T v) where T : unmanaged => d.Read(a, out v); public T Read<T>(ulong a) where T : unmanaged => d.Read<T>(a);
 public bool ReadPointer(ulong a, out ulong v) => d.ReadPointer(a, out v); public ulong ReadPointer(ulong a) => d.ReadPointer(a);
}
}
