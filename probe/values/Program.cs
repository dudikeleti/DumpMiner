using DumpMiner.Analysis; using DumpMiner.Code; using DumpMiner.Dumps; using DumpMiner.Native; using Microsoft.Diagnostics.Runtime;
static string V(NativeValue v) => v is null ? "-" : $"{v.Kind}(now={v.Now:x} reg={v.Register} at={v.At} disp={v.Displacement:x} base={V(v.Base)}{(v.Choices.IsDefaultOrEmpty ? "" : " choices=" + string.Join("|", v.Choices.Select(V)))})";
static string E(ILExpression e) => e switch { ILField f => $"{(f.Target is { } t ? E(t) : "static")}.{f.Field.Name}", ILCall c => $"{c.Method.Name}({string.Join(",", c.Arguments.Select(E))})", ILLocal l => $"loc{l.Index}", ILArgument a => $"arg{a.Index}", ILElement m => $"{E(m.Array)}[]", _ => e.GetType().Name };
foreach (string path in args)
{
    string mode = Path.GetFileName(Path.GetDirectoryName(path));
    using var s = DumpSession.Open(path, new DumpOpenOptions(), default);
    var rt = s.Runtime;
    using var sources = new SourceLines(s);
    var reader = new CodeReader(s, rt);
    foreach (var th in rt.Threads.Where(t => t.IsAlive))
    {
        if (th.CurrentException is not { } ex) continue;
        if (Environment.GetEnvironmentVariable("ONLY") is { } only && !(ex.StackTrace.Any(q => $"{q.Method?.Type.Name}.{q.Method?.Name}" is var full && (full.EndsWith(only) || full.Contains($"<{only}>"))))) continue;
        var fr = ThreadWalk.Frames(th, true).ToArray();
        string shape = fr.FirstOrDefault(f => f.Method?.Type.Name is { } t && t.Contains(".Shapes.") && t.Contains("Shapes+") )?.Method?.Name is { } l
            ? fr.TakeWhile(f => !(f.Method?.Type.Name is { } t && t.Contains("CrashHold"))|| f == fr[0]).LastOrDefault(f => f.Method?.Type.Name?.Contains(".Shapes.") == true)?.Method?.Name ?? l : "?";
        string names = string.Join("<", ex.StackTrace.Take(3).Select(f => f.Method?.Name));
        FaultingValueFinder finder = null; string error = null; string value = null;
        try { finder = FaultingValueFinder.Search(s, rt, reader, ex, th); value = finder?.Describe(sources)?.Value.Expression; } catch (Exception e) { error = e.GetType().Name + " " + e.Message; }
        Console.WriteLine($"## {mode}|{names}|{ex.Type.Name[7..]}|{value ?? "-"}");
        var st = finder?.Stack;
        ulong k = ex.StackTrace[0].InstructionPointer;
        Console.WriteLine($"   stop={st?.Stop} finder={(finder is null ? "none" : "yes")} error={error} kept={k:x} sp={ex.StackTrace[0].StackPointer:x}");
        int at = Array.FindIndex(fr, f => f.Kind == ClrStackFrameKind.ManagedMethod && f.StackPointer == ex.StackTrace[0].StackPointer);
        if (at > 0 && fr[at-1].FrameName == ThreadWalk.FaultFrameName) Console.WriteLine($"   faulted={ThreadWalk.Faulted(fr[at], s.Dac)}");
        Console.WriteLine("   " + string.Join(" / ", fr.Take(9).Select(f => f.Kind == ClrStackFrameKind.Runtime ? f.FrameName + ":" + f.Method?.Name : f.Method?.Name)));
        if (st is null) continue;
        for (int n = 0; n < Math.Min(2, st.Frames.Count); n++)
        {
            var f = st.Frames[n]; var nat = f.Native;
            Console.WriteLine($"   frame {n} {f.Method.Name} address={f.Address:x} faulted={f.Faulted} live={f.Live is not null} whole={nat?.IsWhole} start={nat?.HasStart} count={nat?.Instructions.Count} stop={f.Stop} statement={f.Statement} ops={f.Flow?.Method.Operations.Count} optimized={f.IsOptimized}");
            try { var om = StatementOperations.OfMethod(f, finder.Reader); if (f.LacksMap && om is not null) { Console.WriteLine($"   HIDES {n} {StatementOperations.MayHide(om, finder.Reader)} all={om.Count}: " + string.Join("; ", om.Where(o => o.Scope.Flow.CallAt(o.Index) is { ByObject: true, Method.IsVirtual: true } c && finder.Reader.Enter(o.Scope, c) is null).Select(o => o.Scope.Flow.CallAt(o.Index).Method.Type + "." + o.Scope.Flow.CallAt(o.Index).Method.Name).Distinct().Take(6))); } else Console.WriteLine($"   LACKS {f.LacksMap}"); } catch (Exception e) { Console.WriteLine("   HIDES " + e.Message); }
            if (nat is not null && f.Stop >= 0)
            {
                for (int i = Math.Max(0, f.Stop - 60); i < Math.Min(nat.Instructions.Count, f.Stop + 9); i++)
                {
                    var t = nat.IsCall(i) ? nat.Target(i) : null;
                    Console.WriteLine($"      {(i == f.Stop ? ">" : " ")} {nat.Instructions[i].IP:x} {nat.Instructions[i]} {(t is null ? "" : $"-> {t.Method?.Name}{t.Helper} {t.Address}")}");
                }
            }
            if (n == 0) foreach (var (kind, list) in new[] { ("arg", f.Live?.ReadArguments), ("loc", f.Live?.ReadLocals) }) Console.WriteLine($"      {kind} " + string.Join(" | ", (list ?? []).Select(v => v is null ? "null" : $"{v.Name} {v.Flags} {(v.Bytes is null ? "-" : Convert.ToHexString(v.Bytes[..Math.Min(8, v.Bytes.Length)]))} home={v.Home:x} reg={v.InRegister}")));
            if (f.Live?.Registers is { } g) Console.WriteLine("      " + string.Join(" ", Enumerable.Range(0, 16).Select(r => g.TryGet(r, out ulong v) ? $"{((Iced.Intel.Register)((int)Iced.Intel.Register.RAX + r)).ToString().ToLowerInvariant()}={v:x}" : "")));
            if (f.NativeFlow is { } nf && n == 0) { try { Console.WriteLine($"      near={(nf.NearNull() is var (p0, d0) ? V(p0) + "+" + d0 : "none")} zero={V(nf.ZeroDivisor())} passed={string.Join(",", nf.Passed.Select(p => $"{p.Key}:{p.Value:x}"))}"); } catch (Exception e) { Console.WriteLine("      flow " + e.Message); } }
        }
        foreach (var c in finder.Candidates.Take(8)) Console.WriteLine($"   candidate {E(c.Place.Expression)} by={c.By?.Index} frame={c.Frame} shape={c.Shape} origin={c.Origin} missing={c.Missing} by={c.By?.Code}");
    }
}
