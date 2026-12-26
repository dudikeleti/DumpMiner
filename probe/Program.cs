using DumpMiner.Analysis; using DumpMiner.Dumps; using Microsoft.Diagnostics.Runtime;
foreach (string path in args)
{
    Console.WriteLine($"=== {Path.GetFileName(Path.GetDirectoryName(path))}");
    using var s = DumpSession.Open(path, new DumpOpenOptions(), default);
    var rt = s.Runtime;
    Dictionary<string, List<string>> groups = [];
    Dictionary<string, string> stacks = [];
    foreach (var th in rt.Threads.Where(t => t.IsAlive))
    {
        if (th.CurrentException is not { StackTrace: [{ Method: { } m } kept, ..] } ex) continue;
        var fr = ThreadWalk.Frames(th, true).ToArray();
        ulong k = kept.InstructionPointer;
        int at = Array.FindIndex(fr, f => f.Kind == ClrStackFrameKind.ManagedMethod && f.StackPointer == kept.StackPointer && f.InstructionPointer - k <= 1);
        int same = Array.FindIndex(fr, f => f.Kind == ClrStackFrameKind.ManagedMethod && f.Method?.MethodDesc == m.MethodDesc);
        string rf = at > 0 ? fr[at - 1].FrameName ?? fr[at - 1].Method?.Name : "-";
        var nat = DumpMiner.Code.NativeCode.At(s, rt, m.Type.Module, k + 1, returns: true);
        int k0 = nat?.IndexOf(k) ?? -9, k1 = nat?.IndexOf(k + 1) ?? -9, b = nat?.IndexBefore(k + 1) ?? -9;
        string S(int i) => i < 0 ? "-" : nat.Instructions[i].ToString();
        uint fl = at >= 0 && fr[at].Context.Length > 0x34 ? BitConverter.ToUInt32(fr[at].Context.Slice(0x30, 4)) : 0;
        string of = same < 0 ? "none" : $"sp{(long)(fr[same].StackPointer - kept.StackPointer):+0;-0;0} ip{(long)(fr[same].InstructionPointer - k):+0;-0;0}";
        string key = $"{ex.Type.Name}|above={rf}|at={(at < 0 ? "none" : (fr[at].InstructionPointer - k).ToString())}|flags={fl:x}|same={(same >= 0 && same != at ? of : "=")}|whole={nat?.IsWhole}|K={k0 >= 0}|K1={k1 >= 0}|call={b >= 0 && nat.IsCall(b)}";
        if (!groups.TryGetValue(key, out var list)) { groups[key] = list = []; stacks[key] = string.Join("\n", fr.Take(14).Select(f => $"      {f.Kind} sp={f.StackPointer:x} ip={f.InstructionPointer:x} {f.FrameName} {f.Method?.Type.Name}.{f.Method?.Name}")); }
        list.Add($"{m.Type.Name}.{m.Name} kept={k:x} sp={kept.StackPointer:x} [{S(k0)}] [{S(k1)}]");
    }
    foreach (var (key, list) in groups.OrderByDescending(g => g.Value.Count).Take(25))
    {
        Console.WriteLine($"{list.Count} x {key}");
        foreach (string l in list.Take(3)) Console.WriteLine("    " + l);
        Console.WriteLine(stacks[key]);
    }
}
