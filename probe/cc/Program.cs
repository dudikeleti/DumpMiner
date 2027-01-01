// Of every object that a frame holds: whether a walk of the heap finds it; and what is there when it does not.
using DumpMiner.Analysis; using DumpMiner.Dumps; using Microsoft.Diagnostics.Runtime;
using var s = DumpSession.Open(args[0], new DumpOpenOptions { Symbols = new() { Offline = true } });
ClrRuntime rt = s.Runtime; ClrHeap h = rt.Heap; IDataReader m = rt.DataTarget.DataReader; int bad = 0, all = 0;
foreach (ClrThread t in rt.Threads.Where(t => t.IsAlive && t.OSThreadId != 0))
{
    StackReport r = StackReport.Read(s, t.ManagedThreadId, new StackOptions { Top = 0 }, default);
    foreach (var f in r.Frames!.Items) foreach (var x in f.Roots ?? [])
    {
        if (x.Target?.Address is not { } a) { continue; }
        all++; ulong at = Convert.ToUInt64(a, 16);
        if (ObjectReader.At(h, at) is not null && args.Length < 2) { continue; }
        bad++; ClrObject o = h.GetObject(at);
        Console.WriteLine($"MISSED {a} {o.Type?.Name} size {o.Size} held by {f.Kind} {f.Method?.Name} ip {f.InstructionPointer} sp {f.StackPointer} slot {x.Slot} reg {x.Register} interior {x.Interior} pinned {x.Pinned} note {r.RootsNote} walk {h.CanWalkHeap}");
        ClrSegment g = h.GetSegmentByAddress(at); Console.WriteLine($"segment {g?.Kind} {g?.ObjectRange} committed {g?.CommittedMemory} first {g?.FirstObjectAddress:x}");
        foreach (ClrThread c in rt.Threads) Console.WriteLine($"  thread {c.ManagedThreadId} os {c.OSThreadId:x} state {c.State} gc {c.GCMode} alloc {AllocOf(c)}");
        foreach (var c in h.EnumerateAllocationContexts()) Console.WriteLine($"  context {c.Start:x}-{c.End:x} {(c.Start <= at && at < c.End + 32 ? "HOLDS IT" : "")}");
        ulong p = h.FindPreviousObjectOnSegment(at, carefully: false), q = h.FindPreviousObjectOnSegment(at, carefully: true);
        Console.WriteLine($"previous {p:x} careful {q:x}; next of it {(q == 0 ? 0 : h.FindNextObjectOnSegment(q, carefully: true)):x}");
        if (g is not null) { ulong last = 0; int n = 0; foreach (ClrObject w in g.EnumerateObjects(carefully: true)) { if (w.Address >= at - 0x200 && w.Address <= at + 0x200) Console.WriteLine($"  walk {w.Address:x} {w.Type?.Name} {w.Size:x}"); if (w.Address <= at) last = w.Address; n++; } ClrObject l = h.GetObject(last); Console.WriteLine($"  {n} objects, last before {last:x} {l.Type?.Name} size {l.Size:x} ends {last + l.Size:x}"); }
        for (ulong w = at - 0x60; w < at + 0x60; w += 8) { m.ReadPointer(w, out ulong v); Console.WriteLine($"  {w:x}{(w == at ? "*" : " ")} {v:x} {(v > 0x10000 && (v & 7) == 0 ? rt.GetTypeByMethodTable(v)?.Name : "")}"); }
        foreach (var f2 in r.Frames.Items.Take(14)) Console.WriteLine($"  frame {f2.Kind} {f2.InstructionPointer} {f2.Method?.Name} roots {string.Join(", ", (f2.Roots ?? []).Select(y => $"{y.Register}{y.Slot}={y.Target?.Address} {y.Target?.Type}"))}");
        if (bad > 2) { return 1; }
    }
}
Console.WriteLine($"{all} held, {bad} missed"); return bad > 0 ? 1 : 0;
static string AllocOf(ClrThread t) => "";
