# dbg18.py <root>: how a delegate that a caller ran is read, for callers whose method's name has DMDBG18
import sys
p='src/DumpMiner.Core/Code/ExpressionReader.cs'; s=open(p).read()
a='''    private ClrObject? Delegate(CodePlace place) => Read(place, place.Scope.Depth).Object is'''
assert a in s
s=s.replace(a,'''    private IEnumerable<ClrMethod> _frames18 => runtime.Threads.SelectMany(static t => t.EnumerateStackTrace()).Select(static f => f.Method).OfType<ClrMethod>().Where(static m => m.Type.Name?.Contains("RouteStopProgram") == true).DistinctBy(static m => m.MethodDesc);

    private ClrObject? Delegate(CodePlace place)
    {
        if (Environment.GetEnvironmentVariable("DMDBG18") is { } o18 && place.Scope.HasFrame && place.Scope.Frame.Method.Name?.Contains(o18) == true)
        {
            var r18 = Read(place, place.Scope.Depth);
            Console.Error.WriteLine($"  delegate {place.Expression.GetType().Name} read {r18.Kind} {r18.Bits:x} change {(place.Expression is ILField ? Changes.Since(place).ToString() : "-")} now {IsNow}");
            if (place.Expression is ILField { Target: { } t18 } f18)
            {
                var o = Read(place.With(t18), 0); var v = place.Scope.Frame.Variable(t18);
                Console.Error.WriteLine($"    of {t18.GetType().Name} read {o.Kind} {o.Bits:x} frame {v.Kind} {v.Bits:x} written {Changes.IsWritten(place.With(t18))} held {Held(place, 0).Kind} type {(o.Object is { } at18 ? TypeAt(at18)?.Name : "-")} field {(o.Object is { } at19 ? Field(TypeAt(at19), f18.Field)?.Name : "-")}");
            }
            if (r18.Object is { } a18) { var y18 = TypeAt(a18); var l18 = y18 is null ? null : ClrDelegates.Layout(y18); Console.Error.WriteLine($"    type {y18?.Name} layout {l18 is not null} count {(l18 is { } z18 ? ClrDelegates.InvocationCount(runtime.Heap.GetObject(a18, y18), z18) : null)} method {ClrDelegates.Method(runtime.Heap.GetObject(a18, y18))?.Name} at {string.Join(",", ClrDelegates.CodeAddresses(runtime.Heap.GetObject(a18, y18)).Select(x => x.ToString("x")))} heap {string.Join(",", ClrDelegates.CodeAddresses(runtime.Heap.GetObject(a18, y18)).Select(x => $"{session.Dac?.MethodDescAt(x, out _):x}/{ClrCode.InPrecodeHeap(runtime, x)}/{ClrCode.InStubHeap(runtime, x)}/{runtime.DataTarget.DataReader.ReadPointer(x):x}/{runtime.DataTarget.DataReader.ReadPointer(x + 0x4000):x}/{runtime.DataTarget.DataReader.ReadPointer(x + 0x4008):x}/{runtime.DataTarget.DataReader.ReadPointer(x + 0x4010):x}"))} frames {string.Join(" ", _frames18.Select(f => $"{f.Name}:{f.MethodDesc:x}[{string.Join(" ", Enumerable.Range(0, 5).Select(n => runtime.DataTarget.DataReader.ReadPointer(f.MethodDesc + (ulong)(8 * n)) is var w ? $"{w:x}>{runtime.DataTarget.DataReader.ReadPointer(w):x}" : ""))}]:{string.Join(",", EntriesOf(f).Select(x => x.ToString("x")))}"))} slots {(ClrDelegates.Target(runtime.Heap.GetObject(a18, y18))?.Type is { } t28 ? string.Join(",", (session.Dac?.SlotsOf(t28.MethodTable, t28.Methods.Length) ?? []).Select(z => $"{z.Name}:{z.Entry:x}:{z.MethodDesc:x}")) : "-")}"); }
        }

        return Delegate18(place);
    }

    private ClrObject? Delegate18(CodePlace place) => Read(place, place.Scope.Depth).Object is''')
open(p,'w').write(s)
p='src/DumpMiner.Core/Code/StatementOperations.cs'; s=open(p).read()
s=s.replace('outer {o.Outermost.Index}"); } }','outer {o.Outermost.Index} by {expressions.By18(o)}"); } }',1); open(p,'w').write(s)
p='src/DumpMiner.Core/Code/ExpressionReader.cs'; s=open(p).read()
s=s.replace('''    public bool IsByValueOfFramework(CodeScope scope, ILCall call)
''','''    public string By18(ScopedOperation o) { var a = o.Call?.Argument(0); var v = a is ILAddress { Of: var z } ? z : a is ILConversion { Value: var y } ? y : a; if (v is null) return "-"; var t = DeclaredTypeOf(new CodePlace(o.Scope, v)); var c = o.Scope.Caller?.Flow.CallAt(o.Scope.CalledAt)?.Method; return $"{a!.GetType().Name} {v.GetType().Name}@{v.At} type {t?.Kind} {t?.Parameter} guessed {IsGuessed(o.Scope, o.Call!)} may {MayGuess(o.Scope, o.Call!.Method)} lacks {o.Scope.Frame.LacksProfile} tier {code.Compiled.Tier(o.Scope.Frame.Method, o.Scope.Frame.Address).Tier} guesses {(o.Scope.Frame.NativeFlow?.Guesses is { } g ? string.Join(",", g.Select(x => x is { } y1 ? $"{y1:x}:{runtime.GetTypeByMethodTable(y1)?.Name}" : "?")) : "null")}"; }

    public bool IsByValueOfFramework(CodeScope scope, ILCall call)
''',1); open(p,'w').write(s)
