// What a dump shows of the last allocations of a thread that threw, next to the generation its exception is in.
using DumpMiner.Dumps; using DumpMiner.Analysis; using Microsoft.Diagnostics.Runtime;
Dictionary<uint, string> known = [];
foreach (string path in args)
{
    using var s = DumpSession.Open(path, new DumpOpenOptions(), default);
    var rt = s.Runtime; var h = rt.Heap;
    bool mini = path.EndsWith(".mini.dmp");
    SortedDictionary<string, int> sums = [];
    List<string> lines = [];
    foreach (var th in rt.Threads.Where(t => t.IsAlive))
    {
        if (th.CurrentException is not { } ex) continue;
        var seg = h.GetSegmentByAddress(ex.Address);
        string gen = seg is null ? "none" : seg.GetGeneration(ex.Address).ToString();
        var c = th.AllocationContext;
        long before = (long)(c.Start - ex.Address), left = (long)(c.End - ex.Address);
        string at = c.Start == 0 ? "no context" : before >= 0 && left <= 0x2020 ? "same" : before >= 0 && left <= 0x10000 ? "near" : "far";
        string line = $"{(mini && known.TryGetValue(th.OSThreadId, out var was) ? was + " in the dump, " : "")}{gen}, {at}";
        if (!mini) known[th.OSThreadId] = gen;
        sums[line] = sums.GetValueOrDefault(line) + 1;
        if (lines.Count < 3 || at != "same" && lines.Count < 12) lines.Add($"    ex {ex.Address:x} {gen} context {c.Start:x}-{c.End:x} before={before:x} left={left:x} {ex.Type.Name}");
    }
    Console.WriteLine($"{Path.GetFileName(Path.GetDirectoryName(path))} {Path.GetFileName(path)} walk={h.CanWalkHeap} segments={h.Segments.Length} regions={h.SubHeaps.FirstOrDefault()?.HasRegions} contexts={h.EnumerateAllocationContexts().Count()}");
    foreach (var (k, v) in sums) Console.WriteLine($"  {v} {k}");
    foreach (var l in lines) Console.WriteLine(l);
}
