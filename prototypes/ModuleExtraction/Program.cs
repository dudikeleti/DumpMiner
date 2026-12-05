using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DumpMiner.ModuleExtraction;
using Microsoft.Diagnostics.Runtime;

// modx bench   <dump> --out <dir> [--engines new,legacy,sos] [--truth-dir <d>]... [--decompile none|app|all]
//              [--max-types N] [--export <substring>] [--cdb <cdb.exe>] [--sos <sos.dll>|clr] [--show-names] [--timeout-sec N]
// modx extract <dump> --out <dir>
// modx legacy-child <dump> <outdir> <json>   (internal: runs the old DumpMiner.Reader.dll in an isolated process)

var json = new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };

if (args.Length >= 1 && args[0] == "legacy-child") return LegacyChild(args[1], args[2], args[3]);
if (args.Length < 2) { Console.Error.WriteLine("usage: modx bench|extract <dump> --out <dir> ..."); return 2; }

var cmd = args[0];
var dumpPath = Path.GetFullPath(args[1]);
var opts = ParseOpts(args.Skip(2).ToArray());
string outDir = Path.GetFullPath(Get("out") ?? "modx-out");
Directory.CreateDirectory(outDir);

var engines = (Get("engines") ?? (cmd == "extract" ? "new" : "new,legacy,sos")).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
var truthDirs = GetAll("truth-dir");
var decompileMode = Get("decompile") ?? "app";
int maxTypes = int.Parse(Get("max-types") ?? "100000");
string? exportFilter = Get("export");
bool showNames = opts.ContainsKey("show-names");
int timeoutSec = int.Parse(Get("timeout-sec") ?? "1800");

var dumpInfo = new FileInfo(dumpPath);
Console.WriteLine($"dump: {dumpInfo.Length / (1024.0 * 1024):F0} MB, engines: {string.Join(",", engines)}");

// ---------- candidates + new engine ----------
var sw = Stopwatch.StartNew();
using var dt = DataTarget.LoadDump(dumpPath, new DataTargetOptions { VerifyDacOnWindows = !opts.ContainsKey("no-verify-dac") });
var extractor = new ModuleExtractor(dt, Get("dac"));
var candidates = extractor.EnumerateCandidates();
var enumMs = sw.ElapsedMilliseconds;
Console.WriteLine($"candidates: {candidates.Count} PE modules ({candidates.Count(c => c.InNativeModuleList)} OS list, {candidates.Count(c => c.InClrModuleList)} CLR list, {candidates.Count(c => c.InClrModuleList && !c.InNativeModuleList)} CLR-only) in {enumMs} ms");

var warnings = new List<string>();
if (extractor.DynamicModules.Count > 0)
    warnings.Add($"{extractor.DynamicModules.Count} dynamic module(s) (AssemblyBuilder / Reflection.Emit / compiled Regex) have no PE image and are not extractable.");
if (dt.DataReader.Architecture == System.Runtime.InteropServices.Architecture.X64 &&
    dt.EnumerateModules().Any(m => m.FileName.Contains("SysWOW64", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(m.FileName).Equals("wow64.dll", StringComparison.OrdinalIgnoreCase)))
    warnings.Add("64-bit view of a 32-bit (WOW64) process: the dump was taken with a 64-bit tool. The CLR can't be inspected, so CLR-only modules (e.g. Assembly.Load(byte[])) are missing. Retake the dump with a 32-bit tool.");
if (!dt.ClrVersions.Any()) warnings.Add("No CLR found in this dump.");
foreach (var w in warnings) Console.WriteLine("[warn] " + w);

var rows = candidates.ToDictionary(c => c.ImageBase, c => new Row { Base = c.ImageBase, Name = c.Name, Path = c.Path, InOsList = c.InNativeModuleList, InClrList = c.InClrModuleList, ClrLayout = c.ClrLayout.ToString(), ClrModuleAddress = c.ClrModuleAddress });
var timings = new Dictionary<string, object>();

if (engines.Contains("new"))
{
    var dir = Path.Combine(outDir, "new"); Directory.CreateDirectory(dir);
    sw.Restart();
    foreach (var c in candidates)
    {
        var r = extractor.Extract(c);
        var row = rows[c.ImageBase];
        row.NewLayout = r.LayoutUsed.ToString(); row.NewLayoutEvidence = r.LayoutEvidence;
        row.NewMissingPages = r.PagesMissing; row.NewTotalPages = r.PagesTotal;
        row.HeaderSaysManaged = r.IsManaged; row.NewRelocsReverted = r.RelocationsReverted;
        if (r.Ok && r.IsManaged)
        {
            var f = Path.Combine(dir, FileNameFor(c.ImageBase, c.Name));
            File.WriteAllBytes(f, r.FileBytes!);
            row.Engines["new"] = new EngineResult { Produced = true, File = f };
        }
        else row.Engines["new"] = new EngineResult { Produced = false, Error = r.Error ?? (r.IsManaged ? null : "native (skipped)") };
    }
    timings["new_ms"] = sw.ElapsedMilliseconds + enumMs;
    Console.WriteLine($"new: {timings["new_ms"]} ms");
}

if (engines.Contains("legacy"))
{
    if (!OperatingSystem.IsWindows()) Console.WriteLine("legacy: skipped (the old reader uses named memory maps: Windows only)");
    else RunLegacy();
}

if (engines.Contains("sos"))
{
    var cdb = Get("cdb"); var sos = Get("sos");
    if (cdb == null || sos == null || !OperatingSystem.IsWindows()) Console.WriteLine("sos: skipped (needs Windows, --cdb and --sos)");
    else RunSos(cdb, sos);
}

// ---------- validate everything ----------
var managedRows = rows.Values.Where(r => r.InClrList || r.HeaderSaysManaged == true || r.Engines.Values.Any(e => e.Produced)).ToList();
foreach (var row in managedRows)
{
    string? truth = FindTruth(row);
    bool isApp = !IsFrameworkName(row.Name);
    foreach (var (engine, er) in row.Engines)
    {
        if (!er.Produced || er.File == null || !File.Exists(er.File)) continue;
        var bytes = File.ReadAllBytes(er.File);
        var v = Validator.Validate(bytes);
        Validator.CompareWithTruth(v, bytes, truth);
        bool doDecompile = decompileMode == "all" || (decompileMode == "app" && isApp);
        if (doDecompile && v.MetadataValid)
        {
            string? proj = exportFilter != null && row.Name.Contains(exportFilter, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(outDir, "projects", engine, Path.GetFileNameWithoutExtension(row.Name)) : null;
            Validator.Decompile(v, row.Name, bytes, truthDirs.Append(Path.GetDirectoryName(er.File)!), proj, maxTypes);
        }
        er.Validation = v;
    }
}

// ---------- report ----------
var report = new { warnings, dynamicModules = extractor.DynamicModules, dump = new { sizeMB = dumpInfo.Length / (1024 * 1024), clr = dt.ClrVersions.Select(c => $"{c.Flavor} {c.Version}").ToArray(), dt.DataReader.TargetPlatform, dt.DataReader.Architecture }, timings, modules = managedRows.OrderBy(r => r.Base), otherCandidates = rows.Values.Except(managedRows).OrderBy(r => r.Base) };
File.WriteAllText(Path.Combine(outDir, "report.json"), JsonSerializer.Serialize(report, json));
var md = Summary(report.dump, managedRows, engines);
File.WriteAllText(Path.Combine(outDir, "summary.md"), md);
Console.WriteLine(md);
return 0;

// =====================================================================

void RunLegacy()
{
    var dir = Path.Combine(outDir, "legacy"); Directory.CreateDirectory(dir);
    var resultJson = Path.Combine(outDir, "legacy-child.json");
    var self = Get("legacy-exe") ?? Environment.ProcessPath!; // x86 modx needs an x64 child: Reader.dll is x64-only
    var psi = new ProcessStartInfo(self) { RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in new[] { "legacy-child", dumpPath, dir, resultJson }) psi.ArgumentList.Add(a);
    sw.Restart();
    using var p = Process.Start(psi)!;
    var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
    long peak = 0;
    while (!p.WaitForExit(200)) { try { p.Refresh(); peak = Math.Max(peak, p.PeakWorkingSet64); } catch { } if (sw.Elapsed.TotalSeconds > timeoutSec) { p.Kill(true); break; } }
    File.WriteAllText(Path.Combine(outDir, "legacy-child.log"), so.Result + "\n--- stderr ---\n" + se.Result);
    timings["legacy_ms"] = sw.ElapsedMilliseconds; timings["legacy_exit"] = p.HasExited ? p.ExitCode : -999; timings["legacy_peak_ws_mb"] = peak / (1024 * 1024);
    Console.WriteLine($"legacy: {timings["legacy_ms"]} ms, exit {timings["legacy_exit"]}");
    if (!File.Exists(resultJson)) { timings["legacy_error"] = "child produced no result (crash/timeout); see legacy-child.log"; return; }
    var items = JsonSerializer.Deserialize<List<LegacyItem>>(File.ReadAllText(resultJson), json)!;
    timings["legacy_modules_in_its_list"] = items.Count;
    foreach (var it in items)
    {
        if (!rows.TryGetValue(it.Base, out var row)) rows[it.Base] = row = new Row { Base = it.Base, Name = it.Name, InOsList = true };
        string? f = it.File != null && File.Exists(it.File) ? it.File : null;
        row.Engines["legacy"] = new EngineResult { Produced = it.Returned && f != null, File = f, Error = it.Exception ?? (it.Returned ? null : "returned false") , Ms = it.Ms };
    }
}

void RunSos(string cdb, string sos)
{
    var dir = Path.Combine(outDir, "sos"); Directory.CreateDirectory(dir);
    var targets = rows.Values.Where(r => r.InClrList || r.HeaderSaysManaged == true).ToList();
    var script = new StringBuilder();
    script.AppendLine(sos == "clr" ? ".loadby sos clr" : $".load {sos}");
    foreach (var r in targets) script.AppendLine($"!SaveModule {(r.InClrList && !r.InOsList && r.ClrModuleAddress != 0 ? r.ClrModuleAddress : r.Base):x} {Path.Combine(dir, FileNameFor(r.Base, r.Name))}");
    script.AppendLine("q");
    var scriptPath = Path.Combine(outDir, "sos-script.txt"); File.WriteAllText(scriptPath, script.ToString());
    var log = Path.Combine(outDir, "sos-cdb.log");
    var psi = new ProcessStartInfo(cdb) { RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in new[] { "-z", dumpPath, "-logo", log, "-cf", scriptPath }) psi.ArgumentList.Add(a);
    sw.Restart();
    using var p = Process.Start(psi)!;
    _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
    if (!p.WaitForExit(timeoutSec * 1000)) p.Kill(true);
    timings["sos_ms"] = sw.ElapsedMilliseconds;
    Console.WriteLine($"sos: {timings["sos_ms"]} ms");
    foreach (var r in targets)
    {
        var f = Path.Combine(dir, FileNameFor(r.Base, r.Name));
        r.Engines["sos"] = File.Exists(f) && new FileInfo(f).Length > 0 ? new EngineResult { Produced = true, File = f } : new EngineResult { Produced = false, Error = "no file (see sos-cdb.log)" };
    }
}

static int LegacyChild(string dump, string dir, string resultJson)
{
    var items = new List<LegacyItem>();
    void Flush() => File.WriteAllText(resultJson, JsonSerializer.Serialize(items));
    var d = new DumpMiner.Reader.Dump(dump);
    foreach (var m in d.ModuleList.Modules)
    {
        var it = new LegacyItem { Base = m.BaseAddress, Name = m.Name };
        items.Add(it);
        var w = Stopwatch.StartNew();
        try
        {
            it.Returned = d.SaveModule(dir, m);
            var src = Path.Combine(dir, m.Name);
            if (it.Returned && File.Exists(src))
            {
                var dst = Path.Combine(dir, FileNameFor(m.BaseAddress, m.Name));
                File.Move(src, dst, true); it.File = dst;
            }
        }
        catch (Exception ex) { it.Exception = $"{ex.GetType().Name}: {ex.Message}"; }
        it.Ms = w.ElapsedMilliseconds;
        Flush(); // flush per module: a native crash later still leaves partial results
    }
    Flush();
    return 0;
}

string? FindTruth(Row row)
{
    // Pick a truth file of the same build (TimeDateStamp + SizeOfImage) as the image in the dump, not just the same name.
    (int, int)? stamp = null;
    try
    {
        var hdr = new byte[0x1000];
        if (dt.DataReader.Read(row.Base, hdr) == hdr.Length)
        {
            var ph = new System.Reflection.PortableExecutable.PEHeaders(new MemoryStream(hdr));
            stamp = (ph.CoffHeader.TimeDateStamp, ph.PEHeader!.SizeOfImage);
        }
    }
    catch { }
    if (row.Path != null && Path.IsPathRooted(row.Path) && File.Exists(row.Path) && (stamp == null || SameStamp(row.Path, stamp.Value))) return row.Path;
    foreach (var d in truthDirs)
    {
        foreach (var hit in Directory.EnumerateFiles(d, row.Name, SearchOption.AllDirectories))
            if (stamp == null || SameStamp(hit, stamp.Value)) return hit;
    }
    return null;
}

string Summary(object dump, List<Row> mrows, HashSet<string> engs)
{
    var sb = new StringBuilder();
    sb.AppendLine($"# Module extraction benchmark\n\n```\n{JsonSerializer.Serialize(dump, json)}\n```\n");
    foreach (var w in warnings) sb.AppendLine($"> warning: {w}\n");
    sb.AppendLine($"Managed modules in dump (union of OS list, CLR list, header check): **{mrows.Count}** (CLR-only, i.e. absent from OS module list: {mrows.Count(r => r.InClrList && !r.InOsList)})\n");
    sb.AppendLine("| engine | produced | PE valid | metadata valid | all IL bodies readable | truth available | metadata identical | IL identical | read-only sections identical | file identical | decompiled types ok/failed | time |");
    sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
    foreach (var e in new[] { "new", "legacy", "sos" }.Where(engs.Contains))
    {
        var rs = mrows.Select(r => r.Engines.GetValueOrDefault(e)).ToList();
        var vs = rs.Where(r => r?.Validation != null).Select(r => r!.Validation!).ToList();
        var tv = vs.Where(v => v.TruthStatus == "match").ToList();
        sb.AppendLine($"| {e} | {rs.Count(r => r?.Produced == true)}/{mrows.Count} | {vs.Count(v => v.PeValid)} | {vs.Count(v => v.MetadataValid)} | {vs.Count(v => v.MetadataValid && v.MethodBodiesOk == v.MethodsWithBody)} | {tv.Count} | {tv.Count(v => v.MetadataIdentical == true)} | {tv.Count(v => v.ILIdentical == true)} | {tv.Count(v => v.ReadOnlyIdentical == true)} | {tv.Count(v => v.FileIdentical == true)} | {vs.Sum(v => v.DecompiledTypesOk ?? 0)}/{vs.Sum(v => v.DecompiledTypesFailed ?? 0)} | {timings.GetValueOrDefault(e + "_ms")} ms |");
    }
    sb.AppendLine("\n## Per-module (only rows where engines disagree or something failed)\n");
    sb.AppendLine("| module | lists | layout | missing pages | " + string.Join(" | ", engs) + " |");
    sb.AppendLine("|---|---|---|---|" + string.Concat(engs.Select(_ => "---|")));
    foreach (var r in mrows.OrderBy(r => r.Base))
    {
        var cells = engs.Select(e => Cell(r.Engines.GetValueOrDefault(e))).ToList();
        if (cells.All(c => c == "ok" || c == "ok, =truth")) continue;
        var name = showNames || IsFrameworkName(r.Name) ? r.Name : "app:" + Validator.Sha(Encoding.UTF8.GetBytes(r.Name))[..8];
        sb.AppendLine($"| {name} | {(r.InOsList ? "os" : "")}{(r.InClrList ? "+clr" : "")} | {r.ClrLayout}/{r.NewLayout} | {r.NewMissingPages}/{r.NewTotalPages} | {string.Join(" | ", cells)} |");
    }
    return sb.ToString();
}

static string Cell(EngineResult? e)
{
    if (e == null) return "-";
    if (!e.Produced) return "FAIL: " + (e.Error ?? "?").Replace("|", "/");
    var v = e.Validation;
    if (v == null) return "produced, not validated";
    if (!v.MetadataValid) return "BAD: " + (v.Error ?? "metadata").Replace("|", "/");
    var s = v.MethodBodiesOk == v.MethodsWithBody ? "ok" : $"bodies {v.MethodBodiesOk}/{v.MethodsWithBody}";
    if (v.TruthStatus == "match") s += v.MetadataIdentical == true && v.ILIdentical == true ? ", =truth" : $", DIFF md={v.MetadataIdentical} il={v.ILIdentical}";
    if (v.DecompiledTypesFailed > 0) s += $", decomp fail {v.DecompiledTypesFailed}";
    return s;
}

static bool IsFrameworkName(string n) => n.EndsWith(".ni.dll", StringComparison.OrdinalIgnoreCase) ||
    n.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
    n is "mscorlib.dll" or "System.dll" or "netstandard.dll" or "System.Private.CoreLib.dll" || n.StartsWith("WindowsBase", StringComparison.OrdinalIgnoreCase) ||
    n.StartsWith("PresentationCore", StringComparison.OrdinalIgnoreCase) || n.StartsWith("PresentationFramework", StringComparison.OrdinalIgnoreCase);

static bool SameStamp(string file, (int ts, int size) want)
{
    try
    {
        using var fs = File.OpenRead(file);
        var h = new System.Reflection.PortableExecutable.PEHeaders(fs);
        return h.CoffHeader.TimeDateStamp == want.ts && h.PEHeader!.SizeOfImage == want.size;
    }
    catch { return false; }
}

static string FileNameFor(ulong b, string name) => $"{b:x16}_{Path.GetFileName(name)}";

Dictionary<string, List<string>> ParseOpts(string[] a)
{
    var d = new Dictionary<string, List<string>>();
    for (int i = 0; i < a.Length; i++)
    {
        if (!a[i].StartsWith("--")) continue;
        var k = a[i][2..];
        var v = i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[++i] : "true";
        (d.TryGetValue(k, out var l) ? l : d[k] = new()).Add(v);
    }
    return d;
}
string? Get(string k) => opts.TryGetValue(k, out var l) ? l[^1] : null;
List<string> GetAll(string k) => opts.TryGetValue(k, out var l) ? l : new();

sealed class Row
{
    public ulong Base { get; set; }
    public string Name { get; set; } = "";
    public string? Path { get; set; }
    public bool InOsList { get; set; }
    public bool InClrList { get; set; }
    public string? ClrLayout { get; set; }
    public ulong ClrModuleAddress { get; set; }
    public string? NewLayout { get; set; }
    public string? NewLayoutEvidence { get; set; }
    public int NewMissingPages { get; set; }
    public int NewTotalPages { get; set; }
    public bool? HeaderSaysManaged { get; set; }
    public int NewRelocsReverted { get; set; }
    public Dictionary<string, EngineResult> Engines { get; } = new();
}

sealed class EngineResult
{
    public bool Produced { get; set; }
    public string? File { get; set; }
    public string? Error { get; set; }
    public long? Ms { get; set; }
    public Validation? Validation { get; set; }
}

sealed class LegacyItem
{
    public ulong Base { get; set; }
    public string Name { get; set; } = "";
    public bool Returned { get; set; }
    public string? File { get; set; }
    public string? Exception { get; set; }
    public long Ms { get; set; }
}
