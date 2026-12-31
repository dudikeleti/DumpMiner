using System.Diagnostics; using System.Text;
using DumpMiner.Analysis; using DumpMiner.Dumps; using Microsoft.Diagnostics.Runtime;
// ask <dump> <seconds> <seed>: random addresses to all that takes one, the last one kept beside the dump; ask <dump> <what> 0x<address>: that one again; show <dump> 0x<address>
using DumpSession session = DumpSession.Open(args[0], new DumpOpenOptions(), default); var m = session.Target.DataReader; var rt = session.Runtime; var lookup = new AddressLookup(rt, session.Dac, session.MemoryMap);
(string Name, Action<ulong> Ask)[] asks = [("whatis", a => lookup.At(a).Count()), ("method", a => MethodReport.Read(session, a)), ("object", a => ObjectReport.Read(session, a, new ObjectOptions(), default)), ("type", a => RuntimeReport.ReadType(session, "0x" + a.ToString("x"), default)),
    ("obj", a => { var o = rt.Heap.GetObject(a); if (o.IsValid) o.EnumerateReferences(true).Take(50).Count(); })];
var heaps = rt.EnumerateClrNativeHeaps().Select(h => (h.MemoryRange.Start, h.MemoryRange.Length, Kind: h.Kind.ToString())).ToList();
List<(ulong Start, ulong Length, string Kind)> areas = [.. heaps, .. rt.Heap.Segments.Select(s => (s.ObjectRange.Start, s.ObjectRange.Length, "heap")), .. StackBounds.Read(rt).Values.Select(s => (s.Base - 0x4000, 0x4000UL, "stack")), .. m.EnumerateModules().Select(x => (x.ImageBase, (ulong)Math.Max(x.ImageSize, 0), "image:" + Path.GetFileName(x.FileName)))];
areas = [.. areas.Where(a => a.Length is > 16 and < 1UL << 34)];
string Where(ulong a) => areas.FirstOrDefault(r => a >= r.Start && a < r.Start + r.Length) is { Kind: { } k } r ? $"{k}+{a - r.Start:x}" : "";
if (args[2].StartsWith("0x"))
{
    ulong at = Convert.ToUInt64(args[2], 16); var seen = new HashSet<ulong>();
    if (args[1] == "show") Console.WriteLine("before: " + string.Join(" ", Enumerable.Range(1, 48).Reverse().Select(i => m.ReadPointer((at & ~7UL) - (ulong)i * 8, out ulong v) ? v.ToString("x") : "-")));
    Show(at & ~7UL, 0);
    void Show(ulong a, int depth)
    {
        if (!seen.Add(a) || seen.Count > 60) return;
        var words = Enumerable.Range(0, depth == 0 ? 20 : 10).Select(i => m.ReadPointer(a + (ulong)(i * 8), out ulong v) ? v : (ulong?)null).ToArray();
        Console.WriteLine($"{new string(' ', depth * 2)}{a:x} [{Where(a)}]: {string.Join(" ", words.Select(w => w is { } v ? v.ToString("x") : "-"))}");
        if (depth < 3) foreach (var w in words.OfType<ulong>().Where(w => w > 0x10000 && m.ReadPointer(w & ~7UL, out _)).Take(depth == 0 ? 20 : 4)) Show(w & ~7UL, depth + 1);
    }
    if (args[1] != "show") try { asks.First(x => x.Name == args[1]).Ask(at); Console.WriteLine("back"); } catch (Exception e) { Console.WriteLine(e.GetType().Name + " " + e.Message.Length); }
    return;
}
int seed = int.Parse(args[2]); var rnd = new Random(seed); var kinds = areas.GroupBy(a => a.Kind.Split(':')[0]).Select(g => g.ToArray()).ToArray();
using var f = new FileStream(args[0] + ".at", FileMode.Create); var w = Stopwatch.StartNew(); long n = 0; Dictionary<string, int> errors = [];
while (w.Elapsed.TotalSeconds < double.Parse(args[1]))
{
    var k = kinds[rnd.Next(kinds.Length)]; var r = k[rnd.Next(k.Length)]; ulong a = r.Start + (ulong)rnd.NextInt64((long)r.Length); if (rnd.Next(8) != 0) a &= ~7UL;
    for (int hops = rnd.Next(3); hops > 0 && m.ReadPointer(a, out ulong v) && v > 0x1000; hops--) a = v + (rnd.Next(4) == 0 ? (ulong)(rnd.Next(-16, 16) * 8) : 0);
    foreach (var (name, ask) in asks)
    {
        f.Position = 0; f.Write(Encoding.ASCII.GetBytes($"{name} 0x{a:x} {r.Kind}".PadRight(120))); f.Flush(); n++;
        try { ask(a); } catch (Exception e) when (e is not OutOfMemoryException) { if (e.GetType().Name is not ("UnknownMethodException" or "UnknownObjectException" or "UnknownTypeException")) { string t = $"{name} {e.GetType().Name} {e.TargetSite?.DeclaringType?.Name}.{e.TargetSite?.Name}"; errors[t] = errors.GetValueOrDefault(t) + 1; } }
    }
}
Console.WriteLine($"asked {n}"); foreach (var e in errors.OrderByDescending(x => x.Value).Take(6)) Console.WriteLine($"   {e.Value} {e.Key}");
