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
(int _, JsonElement? whole, string error) = Analyze(dump);
if (whole is not { } b)
{
    Console.WriteLine($"{name}: the whole dump has no report: {error}");
    return;
}

string[] found = [.. b.GetProperty("rules").EnumerateArray().Where(r => Text(r, "outcome") == "found").Select(r => Text(r, "ruleId")!)];
ulong[] pages = Pages();
new Random(seed).Shuffle(pages);
ulong[][] groups = [.. pages.Chunk(size)];
var outcomes = new ConcurrentDictionary<string, int>();
var watch = Stopwatch.StartNew();
Parallel.ForEach(groups.Index(), new ParallelOptions { MaxDegreeOfParallelism = atOnce }, group =>
{
    string copy = Path.Combine(Path.GetTempPath(), $"sweep-{name}-{group.Index}.dmp");
    try
    {
        File.Copy(dump, copy, overwrite: true);
        DumpMemory.Hide(copy, group.Item.Select(static p => (p, p + 0x1000)));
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

(int, JsonElement?, string) Analyze(string path)
{
    var start = new ProcessStartInfo("dotnet", [cli, "analyze", path, "--json"]) { RedirectStandardOutput = true, RedirectStandardError = true };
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
