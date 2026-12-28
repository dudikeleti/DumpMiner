# puts the debugging prints into w9 (scratch only): the whole method's uses, and each Decide, for the method in DMDBG4; the rivals for all when DMDBG5 is set
p='src/DumpMiner.Core/Code/FaultingValueFinder.cs'; s=open(p).read()
if 'DMDBG4' not in s:
    a="    private void Decide(List<FaultingCandidate> candidates, int at, bool proven, bool named = false)\n    {\n"
    assert a in s
    s=s.replace(a,a+'''        if (Environment.GetEnvironmentVariable("DMDBG4") is { } o4 && _stack.Frames.Any(q => $"{q.Method.Type.Name}.{q.Method.Name}".EndsWith(o4))) { var f4 = _stack.Frames[at]; Console.Error.WriteLine($"at {at} of {string.Join(" < ", _stack.Frames.Select(q => q.Method.Name))} stop {_stack.Stop} proven {proven} lacks {f4.LacksMap} shared {_calls.IsShared(at)} statement {f4.Statement} stopped {f4.Stopped} native {f4.NativeFlow is not null} at {f4.Stop} of {f4.Native?.Instructions.Count} value {Sh(Native, 0)}"); static string Sh(NativeValue? v, int d) => v is null ? "-" : d > 5 ? ".." : $"{v.Kind}({v.Now:x} r{v.Register} +{v.Displacement:x} {(v.Slot is null ? "" : "slot")} {v.Target?.Method?.Name} {(v.Base is null ? "" : Sh(v.Base, d + 1))}{(v.Index is null ? "" : " idx")}{string.Join(" | ", v.Choices.Select(q => Sh(q, d + 1)))})"; Extra(f4); for (int i = Math.Max(0, f4.Stop - 45); f4.Native is not null && i < Math.Min(f4.Stop + 4, f4.Native.Instructions.Count); i++) Console.Error.WriteLine($"  {(i == f4.Stop ? ">" : " ")} {f4.Native.Instructions[i].IP:x} {f4.Native.Instructions[i]}"); foreach (var c in candidates) Console.Error.WriteLine($"  cand {Say(c)} misplaced {(c.By?.IsMisplaced)}"); }
''',1)
    a="            (uses, told) = Uses(method);\n"
    assert a in s
    s=s.replace(a,a+'''            if (Environment.GetEnvironmentVariable("DMDBG4") is { } o5 && $"{failing.Method.Type.Name}.{failing.Method.Name}".EndsWith(o5)) { Console.Error.WriteLine($"whole told {told} fits {(fits is null ? "null" : Say(fits))} native {Show(native?.Pointer)} disp {native?.Displacement} size {size}"); foreach (var c in uses) Console.Error.WriteLine($"  use {Say(c)} misplaced {(c.By?.IsMisplaced)}"); }
            static string Show(NativeValue? v) => v is null ? "null" : $"{v.Kind}(now {v.Now:x} reg {v.Register} disp {v.Displacement:x} base {Show(v.Base)} choices [{string.Join(" ; ", v.Choices.Select(Show))}])";
''',1)
    a="    // Whether a method needs another value that can"
    assert a in s
    s=s.replace(a,'''    private void Extra(CrashFrame f)
    {
        if (f.Live is not { } live) { return; }
        foreach (var v in live.ReadArguments ?? []) Console.Error.WriteLine($"  var {v?.Name} {v?.Flags} {(v?.Bytes is { } b ? Convert.ToHexString(b) : "-")} home {v?.Home:x} reg {v?.InRegister} type {(v?.Bytes is { Length: 8 } q ? _runtime.Heap.GetObject(BitConverter.ToUInt64(q)).Type?.Name : null)}");
        for (int r = 0; r < 16; r++) { if (live.Registers.TryGet(r, out ulong now)) Console.Error.WriteLine($"  reg {r} {now:x} {_runtime.Heap.GetObject(now).Type?.Name} gen {_runtime.Heap.GetSegmentByAddress(now)?.GetGeneration(now)}"); }
        foreach (var t in _runtime.Threads.Where(t => live.StackPointer >= Math.Min(t.StackLimit, t.StackBase) && live.StackPointer <= Math.Max(t.StackBase, t.StackLimit))) Console.Error.WriteLine($"  thread {t.OSThreadId:x} alloc {t.AllocationContext.Start:x} {t.AllocationContext.End:x} exception {t.CurrentException?.Address:x} gen {(t.CurrentException is { } e ? _runtime.Heap.GetSegmentByAddress(e.Address)?.GetGeneration(e.Address) : null)}");
        foreach (var g in _runtime.Heap.Segments.Where(g => g.Kind is not Microsoft.Diagnostics.Runtime.GCSegmentKind.Frozen)) Console.Error.WriteLine($"  segment {g.Start:x} {g.End:x} {g.Kind}");
    }

    private string Say(FaultingCandidate c) { string text; try { text = ExpressionWriterText(c); } catch (Exception e) { text = e.GetType().Name; } return $"{text} {c.Place.Expression.GetType().Name}@{c.Place.Expression.At} by {c.By?.Index} {c.By?.Code} in {c.By?.Scope.Flow.Method.Member.Name} outer {c.By?.Outermost.Index} shape {c.Shape} origin {c.Origin} missing {c.Missing} read {_expressions.Read(c.Place)}"; }
    private string ExpressionWriterText(FaultingCandidate c) => _expressions.Simplify(c.Place) is var p ? TextOfPlace(p.Expression, 0) : "";
    private static string TextOfPlace(ILExpression e, int d) => d > 6 ? ".." : e switch { ILField f => (f.Target is null ? "" : TextOfPlace(f.Target, d + 1) + ".") + f.Field.Name, ILCall c => c.Method.Name + "(" + string.Join(",", c.Arguments.Select(a => TextOfPlace(a, d + 1))) + ")", ILArgument a => "arg" + a.Index, ILLocal l => "loc" + l.Index, ILConstant k => "const", ILConversion v => TextOfPlace(v.Value, d + 1), ILCast v => TextOfPlace(v.Value, d + 1), _ => e.GetType().Name };

'''+a,1)
    open(p,'w').write(s)
