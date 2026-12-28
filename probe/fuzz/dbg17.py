# dbg17.py <root>: what a caller passed, for frames of a type whose name has DMDBG17

p='src/DumpMiner.Core/Code/CallSites.cs'; s=open(p).read()
a='''    private PassedValue? FindPassed(int frame, int argument)
    {
        int at = stack.CallerOf(frame);
'''
assert a in s
s=s.replace(a,'''    private static string Sh17(NativeValue? v, int d) => v is null ? "-" : d > 5 ? ".." : $"{v.Kind}({v.Now:x} r{v.Register} +{v.Displacement:x} {(v.Slot is null ? "" : "slot")} {v.Target?.Method?.Name} {(v.Base is null ? "" : Sh17(v.Base, d + 1))}{(v.Index is null ? "" : " idx")}{string.Join(" | ", v.Choices.Select(q => Sh17(q, d + 1)))})";

'''+a+'''        if (Environment.GetEnvironmentVariable("DMDBG17") is { } o17 && stack.Frames.Any(f => f.Method.Type.Name?.Contains(o17) == true))
        {
            var f17 = stack.Frames[frame]; var c17 = stack[at];
            Console.Error.WriteLine($"passed arg{argument} of frame {frame} {f17.Method.Name} by {at} {c17?.Method.Type.Name}.{c17?.Method.Name} now {expressions.IsNow} optimized {c17?.IsOptimized} lacks {c17?.LacksMap} statement {c17?.Statement} stopped {c17?.Stopped} at {c17?.Stop} of {c17?.Native?.Instructions.Count}");
            if (c17 is not null)
            {
                for (int i = Math.Max(0, c17.Stop - 12); c17.Native is not null && i < Math.Min(c17.Stop + 3, c17.Native.Instructions.Count); i++) Console.Error.WriteLine($"  {(i == c17.Stop ? ">" : " ")} {c17.Native.Instructions[i].IP:x} {c17.Native.Instructions[i]}");
                var m17 = Made(c17, f17, argument);
                Console.Error.WriteLine($"  made {(m17 is { } q17 ? $"{q17.Call.Method.Name}@{q17.Call.At}" : "none")} gone {IsGone(c17, f17)} called {origins.Called(c17)?.Name}");
                if (m17 is { } z17) Console.Error.WriteLine($"  match {Match(c17, f17, z17, argument)} another {MayRunAnother(c17, f17, z17)} hidden {MayComeFromHidden(c17, f17, z17.Operation)} native {Sh17(Native(c17, f17, z17, argument), 0)} read {(Expression(z17.Call, f17, argument) is { } e17 ? expressions.Read(z17.Operation.Place(e17)) : default)}");
            }
        }

''',1)
open(p,'w').write(s)
