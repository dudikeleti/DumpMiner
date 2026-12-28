p='src/DumpMiner.Core/Code/ValueTracer.cs'; s=open(p).read()
a='''        List<CodePlace> possible = [.. places.OfType<CodePlace>()];
'''
assert a in s
s=s.replace(a,a+'''        if (Environment.GetEnvironmentVariable("DMDBG12") is { } o12 && possible.Any(p => p.Scope.Flow.Method.Member.Type.Contains(o12)))
        {
            static string Sh(NativeValue? v, int d) => v is null ? "-" : d > 5 ? ".." : $"{v.Kind}({v.Now:x} r{v.Register} +{v.Displacement:x} {(v.Slot is null ? "" : "slot")} {v.Target?.Method?.Name} {(v.Base is null ? "" : Sh(v.Base, d + 1))}{(v.Index is null ? "" : " idx")}{string.Join(" | ", v.Choices.Select(q => Sh(q, d + 1)))})";
            Console.Error.WriteLine($"pick native {Sh(native, 0)} came {Sh(native?.WhenMissing(), 0)}");
            foreach (var p in places) Console.Error.WriteLine($"  place {(p is { } q ? text.Of(q) : "none")} read {(p is { } r ? expressions.Read(r) : default)} origin {(p is { } t && native?.WhenMissing() is { } w ? origins.Match(t, w) : null)}");
        }

''')
open(p,'w').write(s)
