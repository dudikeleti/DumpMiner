using System.Reflection; using System.Text.Json; using DumpMiner.Analysis; using DumpMiner.Dumps; using DumpMiner.Native; using Microsoft.Diagnostics.Runtime;
using var s = DumpSession.Open(args[0], new DumpOpenOptions(), default);
var rt = s.Runtime; var mem = s.Target.DataReader;
if (args is [_, "objects", var type]) { foreach (var o in rt.Heap.EnumerateObjects().Where(o => o.Type?.Name == type)) Console.WriteLine(o.Address.ToString("x")); return; }
if (args is [_, "walk"])
{
    string Show(IEnumerable<ClrStackFrame> frames) => string.Join(" | ", frames.Take(4).Select(f => $"{f.Kind} {f.InstructionPointer:x} {f.StackPointer:x} {f.Method?.Name ?? f.FrameName}"));
    string At(ulong a, int n) { var b = new byte[n]; int r = mem.Read(a, b); return $"{a:x} {r}/{n} {Convert.ToHexString(b, 0, Math.Max(r, 0))}"; }
    using var raw = DataTarget.LoadDump(args[0], new DataTargetOptions { FileLocator = s.Files }); using var rawRt = raw.ClrVersions[0].CreateRuntime(s.Summary.Runtimes[0].Dac.Path, true);
    foreach (var t in rt.Threads.Where(t => t.IsFinalizer))
    {
        var rawThread = rawRt.Threads.Single(r => r.OSThreadId == t.OSThreadId);
        Console.WriteLine($"raw walk: {Show(rawThread.EnumerateStackTrace())}");
        var given = (mem as WalkContextReader)?.ManagedCaller(t.OSThreadId);
        Console.WriteLine($"reader {mem.GetType().Name} lost={ThreadWalk.IsLost(t)} given {given?.Rip:x} {given?.StackPointer:x} start {ThreadRegisters.WalkStart(mem, t.OSThreadId, new byte[ThreadRegisters.ContextSize])}");
        Console.WriteLine($"walk: {Show(t.EnumerateStackTrace())} || with context {Show(t.EnumerateStackTrace(true))} || ours {Show(ThreadWalk.Frames(t))}");
        Console.WriteLine($"dac frames: {s.Dac.Frames(t.OSThreadId)?.Count}");
        if (NativeStack.ManagedCaller(s.NativeModules, mem, rt, t.OSThreadId, default) is not { } c) { Console.WriteLine("no managed caller"); continue; }
        foreach (ulong ip in new[] { c.Rip, mem.ReadPointer(c.StackPointer + 0x28) })
        {
            var h = s.Dac.CodeHeaderAt(ip); var m = rt.GetMethodByInstructionPointer(ip);
            Console.WriteLine($"ip {ip:x} method {m?.Name} header {h} versions {string.Join(" ", s.Dac.CodeVersions(m?.MethodDesc ?? 0)?.Select(v => $"{v.Start:x}") ?? [])}");
            Console.WriteLine($"  around {At(ip - 15, 30)}");
            if (h is null) { for (ulong a = ip & ~0xFUL; a > ip - 0x200; a -= 16) if (mem.ReadPointer(a - 8) is > 0x10000 and var w && w >> 40 == ip >> 40) { Console.WriteLine($"  back {At(a - 8, 8)}"); break; } continue; }
            Console.WriteLine($"  before {At(h.Start - 8, 8)}"); ulong real = mem.ReadPointer(h.Start - 8); if (real != 0) Console.WriteLine($"  real {At(real, 80)}");
            Console.WriteLine($"  after {At((h.Start + h.Size + 3) & ~3UL, 24)}");
            Console.WriteLine($"  desc {At(m?.MethodDesc ?? 0, 32)}");
        }
    }
    return;
}
if (args is [_, "caller"])
{
    string Bytes(ulong a, int n) { var b = new byte[n]; int r = mem.Read(a, b); return $"{a:x} {r}/{n} {Convert.ToHexString(b, 0, Math.Max(r, 0))}"; }
    foreach (var t in rt.Threads.Where(t => t.IsAlive && (t.IsFinalizer || t.GCMode == GCMode.Cooperative)))
    {
        var items = StackReport.ReadOSThread(s, t.OSThreadId, new StackOptions { Top = 0 }).Frames.Items;
        var first = items.FirstOrDefault(f => f.Method is not null);
        Console.WriteLine($"caller {t.OSThreadId:x} finalizer {t.IsFinalizer} first {first?.Method?.Name} note {first?.UnwindNote} frames {items.Count}");
        if (first is null || first.UnwindNote is null) continue;
        Console.WriteLine("  last one of the walk");
        foreach (var f in items.Take(14)) Console.WriteLine($"  shown {f.Index} {f.Kind} {f.Method?.Name} {f.UnwindNote} {f.InstructionPointer} {f.StackPointer}");
        var frames = ThreadWalk.Frames(t, includeContext: true).ToList();
        Console.WriteLine($"  only {ThreadWalk.IsManagedCallerOnly(t)} library {t.EnumerateStackTrace().Count()} dac {string.Join(" | ", (s.Dac.Frames(t.OSThreadId, null) ?? []).Select(f => $"{f.InstructionPointer:x} {f.StackPointer:x} lacks {f.LacksCaller}"))}");
        foreach (var f in frames.Take(12)) Console.WriteLine($"  frame {f.Kind} {f.InstructionPointer:x} {f.StackPointer:x} {f.Method?.Type.Name}.{f.Method?.Name ?? f.FrameName}");
        var end = frames.Last(f => f.Method is not null); ulong ip = end.InstructionPointer, sp = end.StackPointer; var h = s.Dac.CodeHeaderAt(ip);
        Console.WriteLine($"  last {end.Method.CompilationType} header {h} code {Bytes(ip - 16, 32)}");
        if (h is not null) { Console.WriteLine($"  before {Bytes(h.Start - 8, 8)} real {Bytes(mem.ReadPointer(h.Start - 8), 96)}"); Console.WriteLine($"  start {Bytes(h.Start, 64)}"); Console.WriteLine($"  after {Bytes((h.Start + h.Size + 3) & ~3UL, 32)}"); }
        for (int i = 0; i < 60; i++)
        {
            ulong at = sp + (ulong)i * 8; bool there = mem.ReadPointer(at, out ulong w);
            var c = there && w > 0x10000 ? rt.GetMethodByInstructionPointer(w) : null; var g = there && w > 0x10000 ? s.Dac.CodeHeaderAt(w) : null;
            var module = s.Target.EnumerateModules().FirstOrDefault(m => w >= m.ImageBase && w - m.ImageBase < (ulong)m.IndexFileSize);
            Console.WriteLine($"  sp+{i * 8:x} {(there ? $"{w:x}" : "not there")} {c?.Type.Name?.Split('.').Last()}.{c?.Name} {c?.CompilationType} header {g} {Path.GetFileName(module?.FileName)} {(there && w > 0x10000 && module is null ? Bytes(w - 8, 16) : "")} {(g is not null ? "after " + Bytes((g.Start + g.Size + 3) & ~3UL, 16) : "")}");
        }
    }
    return;
}
if (args is [_, "busy"])
{
    string At(ulong a, int n) { var b = new byte[n]; int r = mem.Read(a, b); return $"{a:x} {r}/{n} {Convert.ToHexString(b, 0, Math.Max(r, 0))}"; }
    foreach (var t in rt.Threads.Where(t => t.GCMode == GCMode.Cooperative))
    {
        var frames = ThreadWalk.Frames(t).ToList();
        Console.WriteLine($"busy {t.OSThreadId:x} frames {frames.Count}: {string.Join(" | ", frames.Take(12).Select(f => $"{f.InstructionPointer:x} {f.StackPointer:x} {f.Method?.Type.Name?.Split('.').Last()}.{f.Method?.Name ?? f.FrameName}"))}");
        if (frames.Count > 3) continue;
        var regs = new byte[ThreadRegisters.ContextSize]; var walk = mem as WalkContextReader; ThreadRegisters.WalkStart(mem, t.OSThreadId, regs); var real = System.Runtime.InteropServices.MemoryMarshal.Read<AMD64Context>(regs);
        Console.WriteLine($"  only {ThreadWalk.IsManagedCallerOnly(t)} raw rip {real.Rip:x} rsp {real.Rsp:x} managed {rt.GetMethodByInstructionPointer(real.Rip)?.Name} module {s.Target.EnumerateModules().FirstOrDefault(m => real.Rip >= m.ImageBase && real.Rip < m.ImageBase + (ulong)m.ImageSize)?.FileName} caller {walk?.ManagedCaller(t.OSThreadId)} code {At(real.Rip - 16, 32)}");
        foreach (var f in StackReport.ReadOSThread(s, t.OSThreadId, new StackOptions()).Frames.Items.Take(6)) Console.WriteLine($"  shown {f.Index} {f.Kind} {f.Method?.Name} {f.UnwindNote} {f.InstructionPointer}");
        ulong ip = frames[^1].InstructionPointer, sp = frames[^1].StackPointer; var h = s.Dac.CodeHeaderAt(ip); var m = rt.GetMethodByInstructionPointer(ip);
        Console.WriteLine($"  last {m?.CompilationType} header {h} code {At(ip - 16, 32)}");
        if (h is not null) { Console.WriteLine($"  before {At(h.Start - 8, 8)} real {At(mem.ReadPointer(h.Start - 8), 96)}"); Console.WriteLine($"  start {At(h.Start, 64)}"); Console.WriteLine($"  after {At((h.Start + h.Size + 3) & ~3UL, 32)}"); }
        for (int i = 0; i < 80; i++) if (mem.ReadPointer(sp + (ulong)i * 8) is > 0x10000 and var w && rt.GetMethodByInstructionPointer(w) is { } c)
            Console.WriteLine($"  sp+{i * 8:x} {w:x} {c.Type.Name?.Split('.').Last()}.{c.Name} {c.CompilationType} header {s.Dac.CodeHeaderAt(w)} after {(s.Dac.CodeHeaderAt(w) is { } g ? At((g.Start + g.Size + 3) & ~3UL, 16) : "")}");
    }
    return;
}
if (args is [_, "models"])
{
    foreach (var o in rt.Heap.EnumerateObjects().Where(o => o.Type is not null && (o.Type.Name.EndsWith("ShopContext") || o.Type.Name.EndsWith("Internal.CurrentDbContext") || o.Type.Name.EndsWith("Metadata.Internal.Model") || o.Type.Name.EndsWith(".RuntimeModel") || o.Type.Name.EndsWith("SqliteRuntimeModelConvention") || o.Type.Name.EndsWith("Memory.CacheEntry") || o.Type.Name.EndsWith("ServiceProviderCache") || o.Type.Name.EndsWith("ModelRuntimeInitializer"))))
    {
        Console.WriteLine($"{o.Address:x} {o.Type.Name} gen {rt.Heap.GetSegmentByAddress(o.Address)?.GetGeneration(o.Address)}");
        if (o.Type.Name.EndsWith("Internal.Model")) foreach (var f in o.Type.Fields.Where(f => f.Name is "_modelFinalizedConventions" or "_conventionDispatcher" or "_scopedModelDependencies" or "_modelDependencies" or "_builder")) Console.WriteLine($"   {f.Name}+{f.Offset:x} = {f.ReadObject(o.Address, false).Address:x} {f.ReadObject(o.Address, false).Type?.Name}");
        if (o.Type.Name.EndsWith("Internal.Model")) for (var t = o.Type; t is not null; t = t.BaseType) foreach (var f in t.Fields.Where(f => f.ContainingType == t && f.Name.Contains("untimeAnnotations"))) { var d = f.ReadObject(o.Address, false); Console.WriteLine($"   {f.Name} = {d.Address:x} {d.Type?.Name}"); }
    }
    return;
}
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
