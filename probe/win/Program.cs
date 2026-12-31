using Microsoft.Diagnostics.Runtime.DataReaders.Implementation; using System.Runtime.InteropServices;
using DumpMiner.Analysis; using DumpMiner.Dumps; using Microsoft.Diagnostics.Runtime;
// win <what> <dump>: what the runtime's library and the dump have for exceptions' frames, threads or places of dynamic methods
using DumpSession session = DumpSession.Open(args[1], new DumpOpenOptions(), default); var rt = session.Runtime; var m = rt.DataTarget.DataReader; var dac = session.Dac;
var lib = new LibraryMemory(rt); string H(ulong a) => a.ToString("x"); string W(ulong a) => m.ReadPointer(a, out ulong v) ? H(v) : "-";
if (args[0] == "threads")
{
    foreach (var t in rt.Threads)
    {
        var ctx = new byte[1232]; bool has = m is IThreadReader r && r.EnumerateOSThreadIds().Contains(t.OSThreadId); bool got = m.GetThreadContext(t.OSThreadId, 0x10000F, ctx);
        int frames = t.EnumerateStackTrace().Count(); int? walked = dac.Frames(t.OSThreadId)?.Count;
        Console.WriteLine($"thread {t.ManagedThreadId} os {t.OSThreadId:x} alive {t.IsAlive} state {t.State} finalizer {t.IsFinalizer} in dump {has} context {got} frames {frames} walked {walked?.ToString() ?? "NULL"}{(walked is null && t.IsAlive ? " <<<<" : "")}");
    }
}
if (args[0] == "run")
    foreach (var t in rt.Threads.Where(t => t.IsAlive && t.ManagedThreadId > 1 && !t.IsFinalizer))
    {
        var ctx = new byte[1232]; bool got = m.GetThreadContext(t.OSThreadId, 0x10000F, ctx); ulong ip = BitConverter.ToUInt64(ctx, 0xF8), sp = BitConverter.ToUInt64(ctx, 0x98); var f = ThreadWalk.Frames(t).ToArray();
        var caller = (m as WalkContextReader)?.ManagedCaller(t.OSThreadId); var native = rt.DataTarget.EnumerateModules().FirstOrDefault(x => ip >= x.ImageBase && ip < x.ImageBase + (ulong)x.ImageSize);
        Console.WriteLine($"thread {t.ManagedThreadId} state {t.State} gc {t.GCMode} context {got} ip {H(ip)} in {(native is null ? "no module" : Path.GetFileName(native.FileName))} code {dac.MethodAt(ip) is not null} caller {caller} frames {f.Length}: {string.Join(" < ", f.Take(6).Select(x => x.Method?.Name ?? x.FrameName ?? x.Kind.ToString()))}{(f.Length == 0 ? (t.ManagedThreadId <= 3 ? " empty" : caller is null ? " <<<< LOST" : " EMPTY") : "")}");
        var near = new byte[48]; int got48 = m.Read(ip - 24, near); Console.WriteLine($"   code at ip: {Code(ip)} bytes {got48} {Convert.ToHexString(near)} code versions of the program's {string.Join(" ", rt.EnumerateModules().Where(x => x.Name?.Contains("DumpMiner.Corpus.dll") == true).SelectMany(x => x.EnumerateTypeDefToMethodTableMap()).Select(x => rt.GetTypeByMethodTable(x.MethodTable)).Where(x => x?.Name?.Contains("RouteKey") == true || x?.Name?.Contains("HashCollisions") == true || x?.Name?.Contains("TravelTimes") == true).SelectMany(x => x.Methods).Select(x => (x, v: dac.CodeVersions(x.MethodDesc))).Where(x => x.v is { Count: > 0 }).Select(x => $"{x.x.Name}={string.Join("/", x.v.Select(c => $"{H(c.Start)}:{c.Tier}"))}"))}");
        if (f.Length == 0) { for (ulong q = sp; q < sp + 0x1800; q += 8) if (m.ReadPointer(q, out ulong w) && rt.GetMethodByInstructionPointer(w) is { } x) Console.WriteLine($"   +{q - sp:x} {H(w)} {x.Signature}"); }
    }
if (args[0] == "maps")
{
    // the map of each stop's code in the small dump next to that in the whole one
    using DumpSession small = DumpSession.Open(Path.ChangeExtension(args[1], ".mini.dmp"), new DumpOpenOptions(), default);
    foreach (var f in small.Runtime.Threads.SelectMany(t => t.EnumerateStackTrace().Take(100)).Where(f => f.Method is not null).DistinctBy(f => f.InstructionPointer))
        foreach (var code in DumpMiner.Code.NativeCode.Regions(session, f.InstructionPointer))
        {
            var one = small.Dac.IlOffsets(code.Start, code.Size, f.InstructionPointer); var all = dac.IlOffsets(code.Start, code.Size, f.InstructionPointer);
            if (one.Count == 0 || one.SequenceEqual(all)) continue;
            var x = rt.GetMethodByInstructionPointer(f.InstructionPointer); string S(IReadOnlyList<(ulong Start, int Offset)> l) => $"{l.Count}: {string.Join(" ", l.Take(14).Select(y => $"{y.Start - code.Start:x}={y.Offset}"))}";
            Console.WriteLine($"DIFF {H(f.InstructionPointer)} {f.Method.Signature} now {H(f.Method.NativeCode)} whole says {x?.Name} now {H(x?.NativeCode ?? 0)} code {H(code.Start)}+{code.Size:x}\n   small {S(one)}\n   whole {S(all)}\n   {Code(f.InstructionPointer)}");
        }
}
if (args[0] == "inner")
    foreach (var t in rt.Threads)
        for (var e = t.CurrentException; e is not null; e = e.Inner)
        {
            ulong[] rec = ExceptionStack.Recorded(e); Console.WriteLine($"thread {t.ManagedThreadId} {e.Type.Name} {H(e.Address)}");
            foreach (var f in ExceptionStack.Frames(e).Take(6))
            {
                ulong ip = f.InstructionPointer, d = ExceptionStack.MethodDescOf(rec, ip, f.StackPointer); var x = d == 0 ? null : rt.GetMethodByHandle(d); var h = dac.CodeHeaderAt(ip); var v = d == 0 ? null : dac.CodeVersions(d);
                Console.WriteLine($"   ip {H(ip)} clrmd {f.Method?.Name ?? "-"} desc {H(d)} {x?.Name} now {H(x?.NativeCode ?? 0)} byte {m.Read(ip, out byte _)} header {(h is null ? "NONE" : $"{H(h.Start)}+{h.Size:x}")} il {dac.IlOffset(ip)?.ToString() ?? "NONE"} versions {string.Join(" ", (v ?? []).Select(c => $"{H(c.Start)}:{c.Tier}"))} map {Map(ip)} code {Code(ip)}");
            }
        }
string Code(ulong ip)
{
    foreach (var j in rt.EnumerateJitManagers())
    {
        ulong first = Enumerable.Range(0, 64).Select(i => m.ReadPointer(j.Address + (ulong)i * 8)).FirstOrDefault(p => p != 0 && j.EnumerateNativeHeaps().Any(n => m.ReadPointer(p + 0x10) is var s && s >= n.MemoryRange.Start && s - n.MemoryRange.Start < 0x1000));
        for (ulong h = first; h != 0; h = m.ReadPointer(h))
        {
            ulong b = m.ReadPointer(h + 0x20), end = m.ReadPointer(h + 0x18), map = m.ReadPointer(h + 0x28);
            if (ip < b || ip >= end) continue;
            long bucket = (long)((ip - b) / 32); int pos = (int)(ip - b) % 32;
            for (long k = bucket; k >= 0 && k > bucket - 4096; k--)
            {
                if (!m.Read(map + (ulong)(k / 8) * 4, out uint w)) return $"word of {H(b + (ulong)k * 32)} is missing";
                uint nib = (w >> (28 - (int)(k % 8) * 4)) & 15; if (nib == 0 || k == bucket && (nib - 1) * 4 > pos) continue;
                ulong start = b + (ulong)k * 32 + (nib - 1) * 4; string head = W(start - 8);
                if (head == "-") return $"start {H(start)} header cell MISSING, code there {m.Read(start, out byte _)}, first missing byte {Enumerable.Range(0, 4096).FirstOrDefault(i => !m.Read(start + (ulong)i, out byte _), -1):x}";
                ulong real = m.ReadPointer(start - 8); ulong gc = m.ReadPointer(real + 16);
                return $"start {H(start)} header {head}: debug {W(real)} eh {W(real + 8)} gc {W(real + 16)} -> {W(gc)} method {W(real + 24)} -> {rt.GetMethodByHandle(m.ReadPointer(real + 24))?.Name}";
            }
            return "no start";
        }
    }
    return "no heap";
}
string Map(ulong ip)
{
    foreach (var j in rt.EnumerateJitManagers())
    {
        ulong first = Enumerable.Range(0, 64).Select(i => m.ReadPointer(j.Address + (ulong)i * 8)).FirstOrDefault(p => p != 0 && j.EnumerateNativeHeaps().Any(n => m.ReadPointer(p + 0x10) is var s && s >= n.MemoryRange.Start && s - n.MemoryRange.Start < 0x1000));
        for (ulong h = first; h != 0; h = m.ReadPointer(h))
        {
            ulong b = m.ReadPointer(h + 0x20), end = m.ReadPointer(h + 0x18), map = m.ReadPointer(h + 0x28);
            if (ip >= b && ip < end) return string.Join("", Enumerable.Range(-6, 10).Select(i => m.Read(map + (ulong)((long)((ip - b) / 256) + i) * 4, out uint w) ? (w == 0 ? "0" : "x") : "?"));
        }
    }
    return "no heap";
}
if (args[0] == "exceptions")
    foreach (var e in rt.Heap.EnumerateObjects().Where(o => o.IsException).Select(o => o.AsException()))
    {
        ulong[] rec = ExceptionStack.Recorded(e); if (rec.Length < 4) continue;
        Console.WriteLine($"{e.Type.Name} {H(e.Address)} words {rec.Length} head {H(rec[0])} {H(rec[1])}");
        foreach (var f in ExceptionStack.Frames(e).Take(20))
        {
            ulong d = ExceptionStack.MethodDescOf(rec, f.InstructionPointer, f.StackPointer); var x = d == 0 ? null : rt.GetMethodByHandle(d); var at = dac.MethodAt(f.InstructionPointer);
            ulong chunk = MethodTableCheck.ChunkOf(m, d) ?? 0; var ed = ExceptionStack.Read(e, dac).FirstOrDefault(y => y.Frame.InstructionPointer == f.InstructionPointer && y.Frame.StackPointer == f.StackPointer);
            Console.WriteLine($"   ip {H(f.InstructionPointer)} clrmd {f.Method?.Signature ?? "-"} | desc {H(d)}: {W(d)} {W(d + 8)} {W(d + 16)} {W(d + 24)} {W(d + 32)} | possible {(d == 0 ? "" : MethodTableCheck.IsPossibleMethod(lib, d))} byhandle {x?.Signature ?? "-"} | chunk {H(chunk)}: {W(chunk)} {W(chunk + 8)} {W(chunk + 16)} | library at ip {at?.Name ?? "-"}, of desc {(d == 0 ? "-" : dac.MethodName(d) ?? "-")} | told {ed.Name}");
        }
    }
if (args[0] == "places")
{
    var methods = rt.Heap.EnumerateObjects().Where(o => o.Type?.Name == "System.Reflection.Emit.DynamicMethod").Select(o => o.ReadObjectField("_methodHandle")).Where(h => !h.IsNull).Select(h => m.ReadPointer(h.ReadValueTypeField("m_value").Address, out ulong d) ? d : 0).Where(d => d != 0).Distinct().ToArray();
    foreach (ulong c in methods.Select(d => MethodTableCheck.ChunkOf(m, d) ?? 0).Distinct())
    {
        Console.WriteLine($"chunk {H(c)}: {W(c)} {W(c + 8)} {W(c + 16)} methods {methods.Count(d => MethodTableCheck.ChunkOf(m, d) == c)}");
        for (ulong p = c; p < c + 0x1000; p += 8)
            if (MethodTableCheck.ChunkOf(m, p) == c)
            {
                m.Read(p + 6, out ushort kind); var x = rt.GetMethodByHandle(p); bool possible = MethodTableCheck.IsPossibleMethod(lib, p); ulong q = lib.KeepsCodeData ? 40UL : 32; m.ReadPointer(p + q, out ulong res);
                Console.WriteLine($"   {H(p)} {(methods.Contains(p) ? "METHOD" : "")} kind {kind & 7}: {W(p)} {W(p + 8)} {W(p + 16)} {W(p + 24)} {W(p + 32)} {W(p + 40)} | resolver {H(res)}: {W(res)} {W(res + 8)} {W(res + 16)} {W(res + 24)} | possible {possible} byhandle {x?.Signature ?? "-"}");
            }
    }
}
