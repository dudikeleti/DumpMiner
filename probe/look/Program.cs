using System.Reflection; using System.Text.Json; using DumpMiner.Analysis; using DumpMiner.Dumps; using DumpMiner.Native; using Microsoft.Diagnostics.Runtime;
using var s = DumpSession.Open(args[0], new DumpOpenOptions(), default);
var rt = s.Runtime; var mem = s.Target.DataReader;
if (args is [_, "objects", var type]) { foreach (var o in rt.Heap.EnumerateObjects().Where(o => o.Type?.Name == type)) Console.WriteLine(o.Address.ToString("x")); return; }
if (args is [_, "locks"])
{
    foreach (var a in new ThreadStacks(rt, s.Dac, default).Activities.Where(a => a.Blocking == Blocking.Lock && a.CallerIndex >= 0))
    {
        var f = a.Frames[a.CallerIndex];
        Console.WriteLine($"lock wait {a.Thread.ManagedThreadId} caller {f.Method?.Name} {GcInfoHeader.Of(s, rt, f.InstructionPointer)} roots={a.Thread.EnumerateStackRoots().Count(r => r.StackFrame?.StackPointer == f.StackPointer)}");
    }
    return;
}
if (args is [_, "queues"])
{
    var pool = ThreadPoolState.Read(rt, default);
    Console.WriteLine($"queued {pool.Queues?.Count}: " + string.Join(", ", pool.Queues?.Queues.Select(q => $"{q.Kind}={q.Count}") ?? []));
    return;
}
if (args is [_, "roots"])
{
    foreach (var a in new ThreadStacks(rt, dac: null, default).Activities.Where(a => a.Blocking == Blocking.Lock && a.CallerIndex >= 0))
    {
        var f = a.Frames[a.CallerIndex];
        Console.WriteLine($"lock wait {a.Thread.ManagedThreadId} caller {f.Method?.Name} sp={f.StackPointer:x} ip={f.InstructionPointer:x} gcinfo={(s.Dac?.CodeHeaderAt(f.InstructionPointer) is { } h ? $"{h.GCInfo:x} readable={mem.Read(h.GCInfo, new byte[16])}" : "-")} versions={s.Dac?.CodeVersions(f.Method?.MethodDesc ?? 0)?.Count}");
        foreach (var r in a.Thread.EnumerateStackRoots().Take(24)) Console.WriteLine($"   {r.StackFrame?.StackPointer:x} {r.StackFrame?.Method?.Name ?? r.StackFrame?.FrameName} {r.Object.Type?.Name}");
    }
    return;
}
if (args is [_, "failed"])
{
    foreach (var t in rt.Threads.Where(t => t.IsAlive))
    foreach (var f in s.Dac.Frames(t.OSThreadId) ?? [])
    {
        var m = rt.GetMethodByInstructionPointer(f.InstructionPointer);
        if (!f.Failed && f.ReadArguments is not null) continue;
        string V(IReadOnlyList<DacVariable> v) => v is null ? "none" : string.Join(",", v.Select(x => x is null ? "FAILED" : $"{x.Name}:{x.Flags}:{x.Bytes?.Length}"));
        Console.WriteLine($"{t.ManagedThreadId} {f.InstructionPointer:x} {m?.Signature} versions={s.Dac.CodeVersions(m?.MethodDesc ?? 0)?.Count} il={s.Dac.IlOffset(f.InstructionPointer - 1)} failed={f.Failed}\n    args {V(f.ReadArguments)}\n    locals {V(f.ReadLocals)}");
    }
    return;
}
Console.WriteLine($"runtime {rt.ClrInfo.Version} threads {rt.Threads.Length}");
var heaps = rt.EnumerateClrNativeHeaps().ToArray();
foreach (var g in heaps.GroupBy(h => h.Kind)) Console.WriteLine($"heaps {g.Key}: {g.Count()} {string.Join(" ", g.Take(4).Select(h => $"{h.MemoryRange.Start:x}-{h.MemoryRange.End:x}"))}");
foreach (var m in rt.EnumerateJitManagers()) Console.WriteLine($"jit {m.Kind} {m.Address:x} dac: {string.Join(" ", (s.Dac?.CodeHeaps(m.Address) ?? []).Select(h => $"{(h.Host ? "host" : "loader")} {h.Start:x}+{h.Size:x}"))} | clrmd: {string.Join(" ", m.EnumerateNativeHeaps().Select(h => $"{h.Kind} {h.MemoryRange.Start:x}-{h.MemoryRange.End:x}"))}");
foreach (var a in new ThreadStacks(rt, s.Dac, default).Activities.Where(a => a.Thread.IsFinalizer))
    Console.WriteLine($"activity frames {string.Join(" < ", a.Frames.Select(f => f.Method?.Name ?? "-"))} blocking={a.Blocking} waits={a.WaitsFor} caller={a.Caller?.Name} unseen={a.RunsUnseenCode} code={string.Join(" ", ThreadWalk.Frames(a.Thread).Select(f => { var h = s.Dac?.CodeHeaderAt(f.InstructionPointer); var b = new byte[16]; return $"{f.InstructionPointer:x}:start={h?.Start:x} size={h?.Size} prolog={(h is null ? 0 : mem.Read(h.Start, b))}:{Convert.ToHexString(b)} real={mem.ReadPointer((h?.Start ?? 8) - 8):x}"; }))}");
foreach (var t in rt.Threads.Where(t => t.IsAlive && (t.IsFinalizer || args.Length > 1)))
{
    Console.WriteLine($"thread {t.OSThreadId:x} managed {t.ManagedThreadId} {t.GCMode} {t.State} frames {string.Join(" < ", ThreadWalk.Frames(t).Take(8).Select(f => f.Method?.Name ?? f.FrameName ?? "?"))}");
    foreach (var e in NativeStack.Read(s.NativeModules, mem, rt, t.OSThreadId, [], false, default).OfType<NativeEntry>().Take(24))
        Console.WriteLine($"  {e.InstructionPointer:x} sp={e.StackPointer:x} {e.Module?.FileName} source={e.Source} note={e.Note} compiled={ClrCode.IsCompiledCaller(rt, e.InstructionPointer)} method={rt.GetMethodByInstructionPointer(e.InstructionPointer)?.Name}");
    var c = NativeStack.ManagedCaller(s.NativeModules, mem, rt, t.OSThreadId, default);
    Console.WriteLine($"  managed caller {c?.Rip:x} {c?.StackPointer:x}");
    var last = NativeStack.Read(s.NativeModules, mem, rt, t.OSThreadId, [], false, default).OfType<NativeEntry>().LastOrDefault();
    if (last is null) continue;
    for (ulong a = last.StackPointer - 0x40; a < last.StackPointer + 0x300; a += 8)
    {
        if (mem.ReadPointer(a) is not (> 0x10000 and var w)) continue;
        var mod = s.NativeModules.Find(w); var method = rt.GetMethodByInstructionPointer(w);
        var region = s.MemoryMap?.ToString();
        if (mod is null && method is null && !heaps.Any(h => h.MemoryRange.Contains(w)) && !(w >> 32 == last.InstructionPointer >> 32)) continue;
        Console.WriteLine($"    {a:x}: {w:x} {mod?.FileName}{(mod is null ? "" : "+" + (w - mod.Base).ToString("x"))} {method?.Signature} {string.Join(",", heaps.Where(h => h.MemoryRange.Contains(w)).Select(h => h.Kind))}");
    }
}
