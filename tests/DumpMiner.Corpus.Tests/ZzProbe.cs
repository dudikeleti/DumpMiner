// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0
#pragma warning disable
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
namespace DumpMiner.Tests.Corpus;
public sealed class ZzProbe
{
    [Fact]
    public void Scan()
    {
        string[] dumps = [.. Environment.GetEnvironmentVariable("PROBE_ROOTS")!.Split(';').SelectMany(d => Directory.GetFiles(d, "*.dmp", SearchOption.AllDirectories)).Where(f => !f.Contains(".mini.") && new FileInfo(f).Length < 900_000_000).Order()];
        Parallel.ForEach(dumps, new ParallelOptions { MaxDegreeOfParallelism = 4 }, f =>
        {
            var log = new StringBuilder();
            try { One(f, log); Sos(f, log); } catch (Exception e) { log.AppendLine($"{f} {e.GetType().Name} {e.Message}"); }
            lock (this) Console.WriteLine(log.ToString().TrimEnd());
        });
    }

    private static void Sos(string f, StringBuilder log)
    {
        if (Environment.GetEnvironmentVariable("DUMPMINER_DOTNET_DUMP") is not { Length: > 0 } sos) return;
        using var session = DumpSession.Open(f, new DumpOpenOptions { Symbols = new() { Offline = true } });
        ClrRuntime runtime = session.Runtime!;
        var start = new System.Diagnostics.ProcessStartInfo(sos) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        string dir = Path.GetDirectoryName(runtime.ClrInfo.ModuleInfo.FileName)!;
        foreach (string a in (string[])["analyze", f, "--command", $"setclrpath \"{dir}\"", "--command", "dumpheap", "--command", "exit"]) start.ArgumentList.Add(a);
        using var process = System.Diagnostics.Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string[] lines = process.StandardOutput.ReadToEnd().ReplaceLineEndings("\n").Split('\n');
        process.WaitForExit();
        var rows = lines.Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^\s*([0-9a-f]{12,16})\s+([0-9a-f]{12,16})\s+([\d,]+)(\s|$)")).Where(m => m.Success)
            .Select(m => (Address: Convert.ToUInt64(m.Groups[1].Value, 16), Mt: Convert.ToUInt64(m.Groups[2].Value, 16), Size: ulong.Parse(m.Groups[3].Value.Replace(",", "")))).ToList();
        var ours = runtime.Heap.EnumerateObjects().ToDictionary(o => o.Address, o => (Mt: o.Type?.MethodTable ?? 0, o.Size));
        var theirs = rows.ToDictionary(r => r.Address, r => (r.Mt, r.Size));
        var onlySos = theirs.Where(p => !ours.ContainsKey(p.Key)).ToList();
        var onlyUs = ours.Where(p => !theirs.ContainsKey(p.Key)).ToList();
        log.AppendLine($"  SOS exit {process.ExitCode} objects {theirs.Count}, here {ours.Count}; only SOS {onlySos.Count}, only here {onlyUs.Count}, other type or size {theirs.Count(p => ours.TryGetValue(p.Key, out var o) && o != p.Value)}");
        var contexts = runtime.Threads.Select(t => ($"thread {t.ManagedThreadId}", t.AllocationContext)).Concat(runtime.Heap.SubHeaps.Select(h => ($"heap {h.Index}", h.AllocationContext))).ToList();
        foreach (var p in onlySos.OrderBy(p => p.Key).Take(12))
        {
            var near = contexts.Where(c => c.Item2.Start <= p.Key + 64 && c.Item2.End + 64 >= p.Key).Select(c => $"{c.Item1} {c.Item2.Start:x}-{c.Item2.End:x}");
            ulong previous = ours.Keys.Where(k => k < p.Key).DefaultIfEmpty().Max(), next = ours.Keys.Where(k => k > p.Key).DefaultIfEmpty().Min();
            log.AppendLine($"    only SOS {p.Key:x} mt {p.Value.Mt:x} size {p.Value.Size}; previous here {previous:x}+{(previous == 0 ? 0 : ours[previous].Size)}, next here {next:x}; contexts near: {string.Join("; ", near)}");
        }
        foreach (var p in onlyUs.OrderBy(p => p.Key).Take(6)) log.AppendLine($"    only here {p.Key:x} mt {p.Value.Mt:x} size {p.Value.Size}");
        log.AppendLine($"    full contexts: {string.Join("; ", contexts.Where(c => c.Item2.Start != 0 && c.Item2.Start == c.Item2.End).Select(c => $"{c.Item1} {c.Item2.Start:x}"))}");
    }

    private static void One(string f, StringBuilder log)
    {
        using var session = DumpSession.Open(f, new DumpOpenOptions { Symbols = new() { Offline = true } });
        ClrRuntime runtime = session.Runtime!;
        ClrHeap heap = runtime.Heap;
        var graph = new HeapGraph(runtime, default);
        var notes = new Dictionary<int, string>();
        var roots = new List<(ClrRoot Root, ClrThread? Thread)>();
        foreach (var h in runtime.EnumerateHandles().Where(h => h.IsStrong && h.Object.IsValid)) roots.Add((h, null));
        foreach (var r in heap.EnumerateFinalizerRoots()) roots.Add((r, null));
        var reports = new Dictionary<int, StackReport>();
        foreach (ClrThread t in runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0))
        {
            StackReport s = StackReport.Read(session, t.ManagedThreadId, new StackOptions { Top = 0 }, default);
            reports[t.ManagedThreadId] = s;
            if (s.RootsNote == StackRootsNote.ExceptionDispatch) { log.AppendLine($"{f} exception dispatch"); return; }
            foreach (var r in t.EnumerateStackRoots()) roots.Add((r, t));
        }
        HashSet<ulong> live = [];
        Stack<(ulong, int)> todo = new();
        Dictionary<ulong, int> from = [];
        for (int i = 0; i < roots.Count; i++)
            if (roots[i].Root.Object is { IsValid: true } o && live.Add(o.Address)) { from[o.Address] = i; todo.Push((o.Address, i)); }
        while (todo.TryPop(out var item))
            foreach (ulong c in heap.GetObject(item.Item1).EnumerateReferenceAddresses(false, true))
                if (heap.GetObject(c) is { IsValid: true } && live.Add(c)) { from[c] = item.Item2; todo.Push((c, item.Item2)); }
        var missing = live.Where(a => !graph.IsLive(a) && heap.GetObject(a).Type?.Name != "System.Object[]").ToList();
        log.AppendLine($"{f} live to ClrMD's roots {live.Count}, here {graph.LiveObjects}, missing here {missing.Count}, threads {reports.Count}, unscanned {graph.UnscannedThreads.Count}, exited {graph.ExitedThreads}");
        foreach (var g in missing.GroupBy(a => from[a]).OrderByDescending(g => g.Count()).Take(12))
        {
            var (r, t) = roots[g.Key];
            string at = r is ClrStackRoot sr ? $"interior={sr.IsInterior} register={sr.RegisterName} offset={sr.RegisterOffset} frame={sr.StackFrame?.Method?.Signature ?? sr.StackFrame?.FrameName} ip={sr.StackFrame?.InstructionPointer:x} sp={sr.StackFrame?.StackPointer:x}" : "";
            ulong slot = r.Address; string held = runtime.DataTarget.DataReader.ReadPointer(slot, out ulong v) ? v.ToString("x") : "unreadable";
            log.AppendLine($"  {g.Count()} objects from {r.RootKind} {r.Object.Address:x} {r.Object.Type?.Name} slot={slot:x} holds={held} {at}");
            log.AppendLine($"    types: {string.Join(", ", g.Select(a => heap.GetObject(a).Type?.Name).GroupBy(n => n).OrderByDescending(x => x.Count()).Take(6).Select(x => $"{x.Count()} {x.Key}"))}");
            if (t is not null && reports[t.ManagedThreadId] is { } s)
            {
                bool scanned = graph.StackThreads.Values.Any(x => x.ManagedThreadId == t.ManagedThreadId);
                byte[] ctx = new byte[ThreadRegisters.ContextSize];
                var regs = ThreadRegisters.Read(runtime.DataTarget.DataReader, t.OSThreadId, ctx);
                log.AppendLine($"    thread {t.ManagedThreadId} os {t.OSThreadId:x} mode {t.GCMode} state {t.State} rootsNote {s.RootsNote} scanned {scanned} base {t.StackBase:x} limit {t.StackLimit:x} sp {regs?.Item1:x} regs {(regs is { } rr ? string.Join(",", rr.Item2.Select(x => x.ToString("x"))) : "none")}");
                if (notes.TryAdd(t.ManagedThreadId, ""))
                    foreach (var fr in s.Frames!.Items.Take(14)) log.AppendLine($"      {fr.StackPointer} {fr.Kind} {fr.Method?.Signature ?? fr.Name} note={fr.RootsNote} roots={fr.Roots?.Count}");
            }
        }
    }
}
