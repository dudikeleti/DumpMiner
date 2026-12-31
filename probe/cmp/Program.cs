// Sweep <dump> <dumpminer.dll> <pages in a group> <seed> <at once> [rest]: analyses copies of a dump that each lack a group of the pages
// where the runtime keeps its own data (with rest, of the other pages that are no image, stack or managed heap), and shows where a copy's report says something that the whole dump's does not.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using DumpMiner.Tests;
using Microsoft.Diagnostics.Runtime;

string dump = args[0], cli = args[1];
int size = int.Parse(args[2]), seed = int.Parse(args[3]), atOnce = int.Parse(args[4]);
string name = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(dump))!);
// With PAGES=1 only the pages are listed; with KEEP=<path>, HOLES=<n> and COPY=<i> only that copy is written.
if (Environment.GetEnvironmentVariable("PAGES") is not null)
{
    Console.WriteLine(string.Join(' ', Pages().Select(static p => $"{p:x}")));
    return;
}

if (Environment.GetEnvironmentVariable("KEEP") is { } keepAt)
{
    (ulong Start, ulong End) hole = Holes(int.Parse(Environment.GetEnvironmentVariable("HOLES")!))[int.Parse(Environment.GetEnvironmentVariable("COPY")!)];
    File.Copy(dump, keepAt, overwrite: true);
    DumpMemory.Zero(keepAt, hole.Start, hole.End);
    Console.WriteLine($"{hole.Start:x} {hole.End:x} {hole.End - hole.Start}");
    return;
}

(int _, JsonElement? whole, string error) = Analyze(dump);
if (whole is not { } b)
{
    Console.WriteLine($"{name}: the whole dump has no report: {error}");
    return;
}

string[] found = [.. b.GetProperty("rules").EnumerateArray().Where(r => Text(r, "outcome") == "found").Select(r => Text(r, "ruleId")!)];
string? old = Environment.GetEnvironmentVariable("OLD");
JsonElement? oldWhole = old is null ? null : Analyze(dump, old).Item2;
if (oldWhole is { } o && Environment.GetEnvironmentVariable("WHOLE") is not null)
{
    foreach (JsonElement rule in b.GetProperty("rules").EnumerateArray())
    {
        string id = Text(rule, "ruleId")!, now = Text(rule, "outcome")!;
        if (Outcome(o, id) is { } then && (then != now || !About(o).Keys.Where(k => k.StartsWith(id, StringComparison.Ordinal)).ToHashSet().SetEquals(About(b).Keys.Where(k => k.StartsWith(id, StringComparison.Ordinal)))))
        {
            Console.WriteLine($"~~ {name} {id} old {then}, new {now}; old: {Cut(string.Join(" ; ", Of(o, id)))}; new: {Cut(string.Join(" ; ", Of(b, id)))}");
        }
    }
}

var kept = new ConcurrentDictionary<string, int>();
ulong[] pages = Pages();
new Random(seed).Shuffle(pages);
ulong[][] groups = [.. pages.Chunk(size).Take(int.Parse(Environment.GetEnvironmentVariable("MAXGROUPS") ?? "100000"))];
// With HOLES=<n>: n stretches of the managed heap that read as zeros, and 8 files that end early and read as zeros from there on.
int holes = int.Parse(Environment.GetEnvironmentVariable("HOLES") ?? "0");
(ulong Start, ulong End)[] stretches = holes == 0 ? [] : Holes(holes);
double[] tails = holes == 0 ? [] : [0.2, 0.4, 0.55, 0.7, 0.8, 0.9, 0.95, 0.98];
if (holes > 0)
{
    groups = [.. Enumerable.Range(0, holes + tails.Length).Select(static i => new[] { (ulong)i })];
}

var outcomes = new ConcurrentDictionary<string, int>();
var watch = Stopwatch.StartNew();
Parallel.ForEach(groups.Index(), new ParallelOptions { MaxDegreeOfParallelism = atOnce }, group =>
{
    string copy = Path.Combine(Path.GetTempPath(), $"swcmp-{name}-{group.Index}.dmp");
    try
    {
        File.Copy(dump, copy, overwrite: true);
        if (holes == 0)
        {
            DumpMemory.Hide(copy, group.Item.Select(static p => (p, p + 0x1000)));
        }
        else if (group.Index < holes)
        {
            DumpMemory.Zero(copy, stretches[group.Index].Start, stretches[group.Index].End);
        }
        else
        {
            using FileStream file = File.Open(copy, FileMode.Open, FileAccess.Write);
            long length = file.Length;
            file.SetLength((long)(length * tails[group.Index - holes]));
            file.SetLength(length);
        }

        (int exit, JsonElement? report, string error) = Analyze(copy);
        List<string> odd = exit is 0 or 1 or 2 ? [] : [$"exit {exit} {error}"];
        if (report is not { } d)
        {
            odd.Add($"no report: {error}");
        }
        else
        {
            foreach (JsonElement rule in d.GetProperty("rules").EnumerateArray())
            {
                string id = Text(rule, "ruleId")!, outcome = Text(rule, "outcome")!;
                string? before = b.GetProperty("rules").EnumerateArray().Where(r => Text(r, "ruleId") == id).Select(r => Text(r, "outcome")).FirstOrDefault();
                if (outcome != before)
                {
                    outcomes.AddOrUpdate($"{before}>{outcome}", 1, static (_, n) => n + 1);
                }

                if (outcome == "failed" || (before, outcome) is ("found", not ("found" or "inconclusive" or "skipped" or "cancelled")) or (not "found", "found"))
                {
                    odd.Add($"{id}: {before}>{outcome} {Cut(Text(rule, "message"))}");
                }
            }

            if (d.TryGetProperty("dump", out JsonElement about) && b.TryGetProperty("dump", out JsonElement aboutWhole))
            {
                HashSet<string> errors = [.. Errors(aboutWhole)];
                odd.AddRange(Errors(about).Where(e => !errors.Contains(e)).Select(static e => $"error {Cut(e)}"));
            }

            HashSet<string> said = [.. Findings(b)];
            odd.AddRange(Findings(d).Where(f => !said.Contains(f)).Select(static f => $"new {Cut(f)}"));
        }

        // What the older version, whose program OLD names, says of the same copy, where this version's answer is not the whole dump's.
        if (oldWhole is { } ow && Differs(report))
        {
            (int _, JsonElement? oldReport, string _) = Analyze(copy, old);
            kept.AddOrUpdate("copies", 1, static (_, n) => n + 1);
            Count("new", report, b);
            Count("old", oldReport, ow);
            if (oldReport is { } od)
            {
                foreach (JsonElement rule in b.GetProperty("rules").EnumerateArray())
                {
                    string id = Text(rule, "ruleId")!, truth = Text(rule, "outcome")!;
                    string? now = Outcome(report, id), then = Outcome(od, id);
                    string pair = $"{id} whole {truth}, old {then}, new {now ?? "no report"}";
                    if (truth == "found" && then == "found" && now != "found" || truth != "found" && now == "found" && then == truth)
                    {
                        // With the same words as for the whole dump the old finding is right.
                        bool same = truth != "found" || Of(ow, id).SetEquals(Of(od, id));
                        kept.AddOrUpdate($"{(same ? "LOST" : "lost, other words")} {pair}", 1, static (_, n) => n + 1);
                        odd.Add($"{(same ? "LOST" : "lost")} {pair} {Cut(Message(report, id))} OLD {Cut(string.Join(" ; ", Of(od, id)))}");
                    }
                    else if (truth == "found" && now == "found" && report is { } r && !Of(r, id).SetEquals(Of(b, id)) && Of(ow, id).SetEquals(Of(od, id)))
                    {
                        kept.AddOrUpdate($"WORDS {id}", 1, static (_, n) => n + 1);
                        odd.Add($"WORDS {id} {Cut(string.Join(" ; ", Of(r, id)))}");
                    }
                    else if (truth == "found" && now == "found" && then != "found" || truth != "found" && then == "found" && now != "found" || truth == "found" && then == "ruled-out" && now == "inconclusive")
                    {
                        kept.AddOrUpdate($"better {id}", 1, static (_, n) => n + 1);
                    }
                }
            }
        }

        if (odd.Count > 0)
        {
            Console.WriteLine($"!! {name} {string.Join(" | ", odd)} || {string.Join(',', group.Item.Select(static p => $"{p:x}"))}");
        }
    }
    finally
    {
        File.Delete(copy);
    }
});
Console.WriteLine($"== {name}: {pages.Length} pages, {groups.Length} groups, {watch.Elapsed.TotalSeconds:0} s, found {string.Join(' ', found)}; {string.Join(' ', outcomes.OrderBy(static o => o.Key).Select(static o => $"{o.Key} {o.Value}"))}");

if (old is not null)
{
    Console.WriteLine($"-- {name}: {string.Join("; ", kept.OrderBy(static o => o.Key).Select(static o => $"{o.Key} {o.Value}"))}");
}

// How many findings of the whole dump a copy still has, and how many it has that the whole dump does not, by what they are about.
void Count(string version, JsonElement? report, JsonElement all)
{
    Dictionary<string, string> truth = About(all), said = report is { } r ? About(r) : [];
    foreach (string about in truth.Keys)
    {
        kept.AddOrUpdate($"{version} {(said.ContainsKey(about) ? "right" : "gone")}", 1, static (_, n) => n + 1);
    }

    foreach ((string about, string confidence) in said.Where(f => !truth.ContainsKey(f.Key)))
    {
        kept.AddOrUpdate($"{version} FALSE {confidence}", 1, static (_, n) => n + 1);
        if (Environment.GetEnvironmentVariable("SHOW") is not null)
        {
            Console.WriteLine($"   {version} FALSE {confidence} {about}");
        }
    }
}

static Dictionary<string, string> About(JsonElement report)
{
    Dictionary<string, string> found = [];
    foreach (JsonElement f in report.GetProperty("findings").EnumerateArray())
    {
        found[$"{Text(f, "ruleId")} {string.Join(',', f.GetProperty("subjects").EnumerateArray().Where(static s => Text(s, "kind") is not "thread").Select(static s => Text(s, "id")))}"] = Text(f, "confidence")!;
    }

    return found;
}

(ulong, ulong)[] Holes(int count)
{
    using DataTarget target = DataTarget.LoadDump(dump);
    ClrInfo clr = target.ClrVersions[0];
    using ClrRuntime runtime = clr.CreateRuntime(Path.Combine(Path.GetDirectoryName(clr.ModuleInfo.FileName)!, "libmscordaccore.so"), ignoreMismatch: true);
    MemoryRange[] segments = [.. runtime.Heap.Segments.Select(static s => s.ObjectRange).Where(static r => r.Length > 0x1000)];
    var random = new Random(seed);
    return [.. Enumerable.Range(0, count).Select(_ =>
    {
        long at = random.NextInt64(segments.Sum(static r => (long)r.Length));
        MemoryRange segment = segments[0];
        foreach (MemoryRange r in segments)
        {
            segment = r;
            if (at < (long)r.Length)
            {
                break;
            }

            at -= (long)r.Length;
        }

        ulong start = (segment.Start + (ulong)at) & ~0xFFFUL, end = Math.Min(segment.End, start + (ulong)Math.Pow(2, 12 + (random.NextDouble() * 10)));
        return (Math.Max(start, segment.Start), end);
    })];
}

bool Differs(JsonElement? report) => holes > 0 ||  report is not { } r || b.GetProperty("rules").EnumerateArray().Any(rule =>
    (Text(rule, "outcome") == "found") != (Outcome(r, Text(rule, "ruleId")!) == "found") || !Of(r, Text(rule, "ruleId")!).SetEquals(Of(b, Text(rule, "ruleId")!)));

static string? Outcome(JsonElement? report, string id) => Rule(report, id) is { } rule ? Text(rule, "outcome") : null;

static string? Message(JsonElement? report, string id) => Rule(report, id) is { } rule ? Text(rule, "message") : null;

static JsonElement? Rule(JsonElement? report, string id) =>
    report is { } r ? r.GetProperty("rules").EnumerateArray().Where(x => Text(x, "ruleId") == id).Select(static x => (JsonElement?)x).FirstOrDefault() : null;

static HashSet<string> Of(JsonElement report, string id) => [.. Findings(report).Where(f => f.StartsWith(id, StringComparison.Ordinal))];

(int, JsonElement?, string) Analyze(string path, string? program = null)
{
    var start = new ProcessStartInfo(program ?? "dotnet", program is null ? [cli, "analyze", path, "--json"] : ["analyze", path, "--json"]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using Process process = Process.Start(start)!;
    Task<string> output = process.StandardOutput.ReadToEndAsync(), errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(200_000))
    {
        process.Kill(entireProcessTree: true);
        return (-1, null, "200 seconds");
    }

    try
    {
        return (process.ExitCode, JsonDocument.Parse(output.Result).RootElement, Cut(errors.Result));
    }
    catch (JsonException)
    {
        return (process.ExitCode, null, Cut(errors.Result));
    }
}

// The heaps of the runtime, and its records of the heap's segments and of the threads.
ulong[] Pages()
{
    using DataTarget target = DataTarget.LoadDump(dump);
    ClrInfo clr = target.ClrVersions[0];
    using ClrRuntime runtime = clr.CreateRuntime(Path.Combine(Path.GetDirectoryName(clr.ModuleInfo.FileName)!, "libmscordaccore.so"), ignoreMismatch: true);
    IEnumerable<MemoryRange> heaps = runtime.EnumerateClrNativeHeaps().Select(static h => h.MemoryRange).Where(static r => r.End - r.Start < 0x4000000);
    IEnumerable<ulong> records = runtime.Heap.Segments.Select(static s => s.Address).Concat(runtime.Threads.Select(static t => t.Address));
    byte[] word = new byte[8];
    if (args.Length > 5)
    {
        // What a page of zeros loses is nothing.
        MemoryRange[] known = [.. runtime.EnumerateClrNativeHeaps().Select(static h => h.MemoryRange), .. runtime.Heap.Segments.Select(static s => s.ReservedMemory.Length > 0 ? new MemoryRange(s.CommittedMemory.Start, s.ReservedMemory.End) : s.CommittedMemory),
            .. runtime.Threads.Where(static t => t.StackBase != 0).Select(static t => new MemoryRange(Math.Min(t.StackLimit, t.StackBase), Math.Max(t.StackLimit, t.StackBase))),
            .. target.EnumerateModules().Select(static m => new MemoryRange(m.ImageBase, m.ImageBase + (ulong)Math.Max(0, m.ImageSize)))];
        byte[] page = new byte[0x1000];
        return [.. Loads(dump).Where(static r => r.End - r.Start < 0x10000000).SelectMany(static r => Enumerable.Range(0, (int)((r.End - r.Start) >> 12)).Select(i => r.Start + ((ulong)i << 12)))
            .Where(p => !known.Any(k => p < k.End && p + 0x1000 > k.Start) && target.DataReader.Read(p, page) == page.Length && page.AsSpan().ContainsAnyExcept((byte)0))];
    }

    return [.. heaps.Concat(records.Select(static a => new MemoryRange(a, a + 1)))
        .SelectMany(static r => Enumerable.Range(0, (int)(((r.End + 0xFFF) >> 12) - (r.Start >> 12))).Select(i => ((r.Start >> 12) + (ulong)i) << 12))
        .Distinct().Where(p => target.DataReader.Read(p, word) == 8).Order()];
}

static IEnumerable<string> Findings(JsonElement report) =>
    report.GetProperty("findings").EnumerateArray().Select(static f => $"{Text(f, "ruleId")}: {Regex.Replace(Text(f.GetProperty("message"), "text") ?? "", "0x[0-9a-f]+", "#")}");

static IEnumerable<string> Errors(JsonElement element) => element.ValueKind switch
{
    JsonValueKind.Object => element.EnumerateObject().SelectMany(static p => p.Name is "error" or "openError" && p.Value.ValueKind == JsonValueKind.String ? [Regex.Replace(p.Value.GetString()!, "0x[0-9a-f]+", "#")] : Errors(p.Value)),
    JsonValueKind.Array => element.EnumerateArray().SelectMany(Errors),
    _ => [],
};

static string? Text(JsonElement element, string property) => element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

static string Cut(string? text) => text is null ? "" : text.ReplaceLineEndings(" ") is { Length: > 260 } line ? line[..260] : text.ReplaceLineEndings(" ");

// What a core holds of the process's memory.
static List<MemoryRange> Loads(string path)
{
    using var file = new BinaryReader(File.OpenRead(path));
    file.BaseStream.Position = 32;
    long headers = file.ReadInt64();
    file.BaseStream.Position = 56;
    int count = file.ReadUInt16();
    List<MemoryRange> loads = [];
    for (int i = 0; i < count; i++)
    {
        file.BaseStream.Position = headers + (i * 56L);
        uint type = file.ReadUInt32();
        file.BaseStream.Position += 12;
        ulong start = file.ReadUInt64();
        file.BaseStream.Position += 8;
        ulong size = file.ReadUInt64();
        if (type == 1 && size > 0)
        {
            loads.Add(new MemoryRange(start, start + size));
        }
    }

    return loads;
}
