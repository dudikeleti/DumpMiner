using System.Reflection; using DumpMiner.Analysis; using DumpMiner.Dumps; using Microsoft.Diagnostics.Runtime;
using var s = DumpSession.Open(args[0], new DumpOpenOptions(), default); var rt = s.Runtime;
var state = new AnalysisState(s.Summary, rt, default) { Session = s };
const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
object Get(object o, string field) => o.GetType().GetField(field, All)!.GetValue(o);
var waits = (ThreadWaits)Get(state, "_waits").GetType().GetProperty("Value")!.GetValue(Get(state, "_waits"));
foreach (var w in waits.All) Console.WriteLine($"wait {w.Waiter.ManagedThreadId} on {w.On.ManagedThreadId} {w.Kind} good {w.ForGood} {w.Signal}");
var stacks = Get(state, "_stacks").GetType().GetProperty("Value")!.GetValue(Get(state, "_stacks"));
var activities = (IReadOnlyList<ThreadActivity>)stacks!.GetType().GetProperty("Activities", All)!.GetValue(stacks);
var code = new SignalCode(s, rt); var t = typeof(SignalCode);
foreach (var a in activities) Console.WriteLine($"thread {a.Thread.ManagedThreadId} {a.Blocking} task {a.WaitsForTask} caller {a.Caller?.Signature} index {a.CallerIndex} of {a.Frames.Count}");
var objects = (IReadOnlyDictionary<ulong, ClrObject>)Get(state, "_threadObjects").GetType().GetProperty("Value")!.GetValue(Get(state, "_threadObjects"));
var end = typeof(ThreadWaits).GetMethod("EndEvent", BindingFlags.NonPublic | BindingFlags.Static);
string Who(ulong value) => string.Join(",", objects.Where(o => o.Value.Address == value).Select(o => $"thread {activities.FirstOrDefault(a => a.Thread.Address == o.Key)?.Thread.ManagedThreadId}").Concat(objects.Where(o => (ulong?)end!.Invoke(null, [o.Value]) == value).Select(o => $"end of {activities.FirstOrDefault(a => a.Thread.Address == o.Key)?.Thread.ManagedThreadId}")));
foreach (var a in activities.Where(a => a.Blocking == Blocking.Join))
{
    Console.WriteLine($"join {a.Thread.ManagedThreadId} native {a.Thread.Address:x} caller index {a.CallerIndex}");
    foreach (var (o, index) in a.Roots().Where(r => r.Index <= a.CallerIndex)) Console.WriteLine($"  root {index} {o.Address:x} {o.Type?.Name} {Who(o.Address)}");
    a.ReadCallStack<object>(rt.DataTarget.DataReader, (bytes, at) => { for (int i = 0; i + 8 <= bytes.Length; i += 8) if (Who(ThreadActivity.Word(bytes[i..], 8)) is { Length: > 0 } who) Console.WriteLine($"  word {at + (ulong)i:x} {ThreadActivity.Word(bytes[i..], 8):x} {who}"); return null; });
    for (int i = 0; i < Math.Min(a.Frames.Count, a.CallerIndex + 2); i++) Console.WriteLine($"  frame {i} {a.Frames[i].StackPointer:x} {a.Frames[i].Method?.Signature ?? a.Frames[i].FrameName}");
}
foreach (var o in objects) Console.WriteLine($"object of {activities.FirstOrDefault(a => a.Thread.Address == o.Key)?.Thread.ManagedThreadId} native {o.Key:x} at {o.Value.Address:x} end {end!.Invoke(null, [o.Value]):x}");
foreach (var a in activities.Where(a => a.Caller?.Name == "Take"))
{
    Console.WriteLine($"missing {code.MissingFile(a.Caller)}"); var on = code.WaitedOn(a.Caller); Console.WriteLine($"waited on {on}");
    if (on is not var (field, _) || field.Definition is not (var module, var reader, _)) continue;
    var givers = (System.Collections.IEnumerable)t.GetMethod("Givers", All)!.Invoke(code, [module, reader, field]);
    foreach (object g in givers) Console.WriteLine($"giver {g.GetType().GetProperty("Member")!.GetValue(g)}");
    ILookup<int, int?> stopped = (ILookup<int, int?>)t.GetMethod("StoppedAt", All)!.Invoke(code, [module, activities.Where(x => x.Blocking == Blocking.Join || x == a)]);
    foreach (var g in stopped) Console.WriteLine($"stopped {g.Key:x} at {string.Join(",", g.Select(x => x?.ToString() ?? "null"))}");
    var close = activities.Single(x => x.Caller?.Name == "Close" && x.Blocking == Blocking.Join);
    Console.WriteLine($"by close alone: {code.GivenBy(field, a, [close], activities.Where(x => x != a && x != close))}");
    foreach (var o in activities.Where(x => x != a && x != close)) if (code.GivenBy(field, a, [close], [o]) is null) Console.WriteLine($"null because of thread {o.Thread.ManagedThreadId}: {string.Join(" < ", o.Frames.Select(f => f.Method?.Name ?? f.FrameName).Take(12))}");
}
