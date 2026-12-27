using DumpMiner.Analysis; using DumpMiner.Code; using DumpMiner.Dumps; using Microsoft.Diagnostics.Runtime;
using var s = DumpSession.Open(args[0], new DumpOpenOptions(), default);
var rt = s.Runtime; string[] shapes = args[1].Split(','); using var sources = new SourceLines(s); var code = new CodeReader(s, rt);
foreach (var t in rt.Threads.Where(t => t.IsAlive && t.CurrentException is not null))
{
    var ex = t.CurrentException; if (!ex.StackTrace.Take(2).Any(f => shapes.Contains(f.Method?.Name))) continue;
    var finder = FaultingValueFinder.Search(s, rt, code, ex, t);
    Console.WriteLine($"## {ex.StackTrace[0].Method?.Name} -> {finder?.Describe(sources)?.Value.Expression ?? "-"}");
    foreach (var f in s.Dac.Frames(t.OSThreadId).SkipWhile(f => !shapes.Contains(rt.GetMethodByInstructionPointer(f.InstructionPointer - 1)?.Name)).Take(5)) { var m = rt.GetMethodByInstructionPointer(f.InstructionPointer - 1); Console.WriteLine($"   live {f.InstructionPointer:x} {f.StackPointer:x} method={(m is null ? "none" : m.Name ?? "no name")} type={m?.Type?.Name ?? "none"} takes={(m is null ? null : s.AsyncMethods?.TakesContinuation(m.MethodDesc))} debugging={(m is null ? null : code.Compiled.BuiltForDebugging(m.Type?.Module))}"); }
    Console.WriteLine("   walk " + string.Join(" | ", ThreadWalk.Frames(t, true).SkipWhile(f => !shapes.Contains(f.Method?.Name)).Take(6).Select(f => $"{f.Kind} {f.Method?.Name ?? f.FrameName ?? "?"}")));
    if (finder?.Stack is { } st) foreach (var f in st.Frames.Take(2)) Console.WriteLine($"   frame {f.Method.Name} optimized={f.IsOptimized} statement={f.Statement} lacksMap={f.LacksMap} live={f.Live is not null}");
}
