# dbg18.py <root>: how a delegate that a caller ran is read, for callers whose method's name has DMDBG18
import sys
p='src/DumpMiner.Core/Code/ExpressionReader.cs'; s=open(p).read()
a='''    private ClrObject? Delegate(CodePlace place) => Read(place, place.Scope.Depth).Object is'''
assert a in s
s=s.replace(a,'''    private ClrObject? Delegate(CodePlace place)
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
            if (r18.Object is { } a18) { var y18 = TypeAt(a18); var l18 = y18 is null ? null : ClrDelegates.Layout(y18); Console.Error.WriteLine($"    type {y18?.Name} layout {l18 is not null} count {(l18 is { } z18 ? ClrDelegates.InvocationCount(runtime.Heap.GetObject(a18, y18), z18) : null)} method {ClrDelegates.Method(runtime.Heap.GetObject(a18, y18))?.Name}"); }
        }

        return Delegate18(place);
    }

    private ClrObject? Delegate18(CodePlace place) => Read(place, place.Scope.Depth).Object is''')
open(p,'w').write(s)
