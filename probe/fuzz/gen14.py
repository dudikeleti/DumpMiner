# gen14.py <seed> <count> <out> <keys>: the constructs that no other generator has: spans, references that methods return, LINQ and other
# collections, statics of generic types and threads, catch blocks, events and null delegates, static abstract and generic virtual methods,
# ref structs, records, interpolated text, and stores through null
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
src12 = open(os.path.join(here, 'gen12.py'), encoding='utf-8').read()
exec(src12[src12.index('seed, N'):src12.index('def program(')])
R.seed(seed * 8191)
head = head.replace('    public static string Pass(', '''    public static Exception Oops;
    public static ref T Slot<T>(T[] row, int at) => ref row[at];
    [MethodImpl(MethodImplOptions.NoInlining)] public static ref T FarSlot<T>(T[] row, int at) => ref row[at];
    public static string Show<TMaker, T>(T v) where TMaker : IMaker => TMaker.Make(v);
    public static T Through<TMaker, T>(T v) where TMaker : IMaker => TMaker.Pass(v);
    public static string Pass(''', 1).replace('using System.Runtime.CompilerServices;', 'using System.Collections.Concurrent;\nusing System.Collections.Immutable;\nusing System.Runtime.CompilerServices;', 1)
TYPES += '''public interface IMaker { static abstract string Make<T>(T v); static abstract T Pass<T>(T v); }
public sealed class Maker : IMaker { public static string Make<T>(T v) => "m" + v; public static T Pass<T>(T v) => v; }
public abstract class Vault { public abstract T Give<T>(T v); }
public sealed class Safe : Vault { public override T Give<T>(T v) => v; }
public static class Keep<T> { public static T One; [ThreadStatic] public static T Own; public static readonly AsyncLocal<T> Flow = new(); }
public ref struct Peek<T>(T value, Span<int> marks) { public T Value = value; public readonly Span<int> Marks = marks; public readonly T Got() => Value; }
public sealed record Slip<T>(T One, string Two, int Three);
public sealed class Bell { public event Func<int, string> Rung; public Func<int, string> Other = z => "o" + z; public string Ring(int k) => Rung(k); public string Both(int k) => Other(k) + Rung(k); }
'''
STORE = {'Node': ['.Count = k', '.Count += k', '.Count++', '.Prop = null', '.Name = "n"', '.Money = 2m', '.Rate = k', '.Next = G.N()'], 'Customer': ['.Level = k', '.Level |= k', '.Name = "n"', '.Limit += 2', '.Home = G.A()'], 'Order': ['.Quantity = k', '.Quantity++', '.Customer = G.C()', '.Lines = null'],
         'Address': ['.City = "c"', '.Street = "s"', '.Country = null'], 'Line': ['.Count += k', '.Note = "n"'], 'Product': ['.Stock = k', '.Stock -= 1', '.Title = "t"'], 'Country': ['.Code = "x"']}


def program(i):
    ts = ['Node', 'Order', 'Customer']; R.shuffle(ts)
    params = [('a', ts[0]), ('b', R.choice(ts)), ('c', ts[2])]
    waits = R.random() < .15
    vi = R.randrange(3); p, t = params[vi]
    path = chain(t, R.randint(1, 3)); key = path[-1][1]; end = key[1]; e = members(p, path)
    setup = [f'var r{j} = {NEW[x]};' for j, (_, x) in enumerate(params)] + nullify(f'r{vi}', path)
    wrong, locs, pre = [], [], []
    seen = ['variable x', 'local x', 'captured x']; other = NEW.get(end, '"z"')

    def whole():
        """A part of the statement that is whole."""
        q, x = R.choice(params); way = chain(x, R.randint(0, 2))
        if way and q == p and way[0][1][0] == path[0][1][0]: way = []
        o = members(q, way); x = way[-1][1][1] if way else x
        if o != q: wrong.append(o)
        y = R.random(); n = use(o, x)
        if y < .06: return f'Math.Max(k, {o}{R.choice(INT[x])})'
        if y < .12: return f'new[] {{ {o}, {o} }}.Count(z => z != null)'
        if y < .17: return f'G.Slot(new[] {{ {o} }}, 0){R.choice(INT[x])}'
        if y < .22: return f'((Status)(k - 1)).ToString()'
        if y < .27: return f'({o} as {x})?{R.choice(INT[x])}'
        if y < .32: return f'G.Show<Maker, {x}>({o})'
        if y < .36: return f'string.IsNullOrEmpty({n} + "")'
        return n

    row = f'new[] {{ {other}, {e} }}'; form = R.randrange(36); v = 'x'; call = None; store = False
    if form == 0: pre.append(f'Span<{end}> s = {row};'); v = 's[k]'; locs += ['element ', 's[', 'Span<T>.get_Item']
    elif form == 1: pre.append(f'ReadOnlySpan<{end}> s = {row}; var x = s[^1];'); locs += seen + ['element ', 's[', 'Span<T>.get_Item']
    elif form == 2: pre.append(f'{end} x = null; foreach (var z in {row}.AsSpan()) {{ x = z; }}'); locs += seen
    elif form == 3: pre.append(f'var s = {row}; ref var x = ref s[k];'); locs += seen + ['element ']
    elif form == 4: pre.append(f'var s = {row}; ref var x = ref G.{R.choice(["Slot", "FarSlot"])}(s, k);'); locs += seen + ['element ', 'Slot']
    elif form == 5: v = f'G.{R.choice(["Slot", "FarSlot"])}({row}, k)'; locs += ['element ', 'Slot']
    elif form == 6: v = f'{row}[^1]'; locs += ['element ']
    elif form == 7: v = f'{row}[1..][0]'; locs += ['element ', 'GetSubArray']
    elif form == 8: w = R.choice(['Last()', 'ToList()[1]', 'Reverse().First()', 'Skip(1).First()', 'ElementAt(k)', 'Select(z => z).Last()', 'FirstOrDefault(z => z == null)', 'Where(z => z == null).Single()']); v = f'{row}.AsEnumerable().{w}'; locs += ['Enumerable', 'get_Item', 'element ', 'Item']
    elif form == 9: pre.append(f'var s = new Queue<{end}>({row}); s.Dequeue();'); v = R.choice(['s.Dequeue()', 's.Peek()']); locs += ['Dequeue', 'Peek', 'Queue']
    elif form == 10: pre.append(f'var s = new Stack<{end}>({row});'); v = R.choice(['s.Pop()', 's.Peek()']); locs += ['Pop', 'Peek', 'Stack']
    elif form == 11: pre.append(f'var s = ImmutableArray.Create({row});'); v = 's[k]'; locs += ['element ', 'Immutable', 'Item']
    elif form == 12: pre.append(f'var s = new ConcurrentDictionary<int, {end}>(); s[k] = {e};'); v = 's[k]'; locs += ['Item', 'element ']
    elif form == 13: pre.append(f'var s = new SortedDictionary<string, {end}> {{ ["q"] = {other}, ["w"] = {e} }}; s.TryGetValue("w", out var x);'); locs += seen + ['argument value', 'TryGetValue']
    elif form == 14: pre.append(f'var s = new LinkedList<{end}>({row});'); v = R.choice(['s.Last.Value', 's.First.Next.Value']); locs += ['Value', 'LinkedListNode', 'item']
    elif form == 15: pre.append(f'Keep<{end}>.One = {e};'); v = f'Keep<{end}>.One'; locs += ['One']
    elif form == 16: pre.append(f'Keep<{end}>.Own = {e};'); v = f'Keep<{end}>.Own'; locs += ['Own']
    elif form == 17: pre.append(f'Keep<{end}>.Flow.Value = {e};'); v = f'Keep<{end}>.Flow.Value'; locs += ['Value', 'AsyncLocal']
    elif form == 18: pre.append(f'{end} x = {e}; x = Interlocked.Exchange(ref x, {other});'); locs += seen + ['Exchange']
    elif form == 19: pre.append(f'{end} x = {e};'); v = 'Volatile.Read(ref x)'; locs += seen + ['Read']
    elif form == 20: pre.append(f'{end} x = null; x ??= {e};'); locs += seen
    elif form == 21: pre.append(f'{end} x = {other}; try {{ x = {e}; G.Total++; }} catch (InvalidOperationException) {{ x = {other}; }}'); locs += seen
    elif form == 22: pre.append(f'{end} x = {other}; try {{ throw new InvalidOperationException("i"); }} catch (InvalidOperationException z) when (z.Message == "i") {{ x = {e}; }}'); locs += seen
    elif form == 23: v = f'new Safe().Give({e})'; locs += ['Give', 'argument v']
    elif form == 24: pre.append('Vault s = new Safe();'); v = f's.Give({e})'; locs += ['Give', 'argument v']
    elif form == 25: v = f'G.Through<Maker, {end}>({e})'; locs += ['Pass', 'Through', 'argument v']
    elif form == 26: pre.append(f'var s = new Peek<{end}>({e}, stackalloc int[4]);'); v = R.choice(['s.Value', 's.Got()']); locs += ['Value', 'Got', 'Peek', 'argument value']
    elif form == 27: pre.append(f'var s = new Slip<{end}>({other}, "w", 3) with {{ One = {e} }};'); v = 's.One'; locs += ['One']
    elif form == 28: pre.append(f'{end} x = {other}; Action set = () => x = {e}; set();'); locs += seen
    elif form == 29: pre.append(f'object s = ({e}, k);'); v = f'((ValueTuple<{end}, int>)s).Item1'; locs += ['Item1']
    elif form == 30: pre.append(f'({end} One, int Two)? s = ({e}, k);'); v = 's.Value.One'; locs += ['Item1', 'One']
    elif form == 31: pre.append(f'{end} x = {e}; for (int z = 0; z < 2; z++) {{ switch (z) {{ case 0: G.Total++; break; default: goto done; }} }} done: G.Total--;'); locs += seen
    elif form == 32:
        setup = [f'var r{j} = {NEW[x]};' for j, (_, x) in enumerate(params)]; pre.append(R.choice(['Func<int, string> x = k > 90 ? z => "f" + z : null;', 'Func<int, string> x = null; if (k > 90) { x = z => "f" + z; }'])); locs += seen; v = None; call = 'x(k)'
    elif form == 33:
        setup = [f'var r{j} = {NEW[x]};' for j, (_, x) in enumerate(params)]; pre.append('var s = new Bell();'); locs += ['Rung']; v = None; call = R.choice(['s.Ring(k)', 's.Both(k)'])
    elif form == 34 and end in STORE: v = e; store = True
    else: pre.append(f'var x = {e};'); locs += seen; store = end in STORE
    needed = use(v, end) if v else call
    if v and end != 'string' and R.random() < .1: needed = f'{v}.GetHashCode()'
    if R.random() < .4: pre.insert(R.randint(0, len(pre)), f'G.Use("" + {whole()}, k);')
    b, z = [whole() for _ in range(R.randint(0, 2))], [whole() for _ in range(R.randint(0, 2))]
    parts = b + [needed] + z; shape = R.randrange(8)
    body = ' + '.join(['""'] + parts)
    if shape == 0: body = '$"' + ' '.join('{' + q.replace('"', '"') + '}' for q in parts) + '"' if not any('?' in q or ':' in q for q in parts) else body
    elif shape == 1: body = f'string.Join(",", new object[] {{ {", ".join(parts)} }})'
    elif shape == 2: body = 'new System.Text.StringBuilder()' + ''.join(f'.Append({q})' for q in parts) + '.ToString()'
    elif shape == 3 and len(parts) > 1: body = f'string.Concat({", ".join("" + q + " + " + chr(34) + chr(34) for q in parts[:4])})' if len(parts) <= 4 else body
    if store:
        part = b + z; st = f'{v}{R.choice(STORE[end])}; return {" + ".join([chr(34) * 2] + part)};'
        if 'k' and R.random() < .4 and part:
            field = {'Node': '.Name', 'Customer': '.Name', 'Address': '.City', 'Line': '.Note', 'Product': '.Title', 'Country': '.Code'}.get(end)
            if field: st = f'{v}{field} = "" + {" + ".join(part)}; return "s";'
    elif shape == 4: st = f'string u = ""; for (int i = 0; i < 2; i++) {{ u += {body}; }} return u;'
    elif shape == 5: st = f'string u; try {{ u = {body}; }} catch (InvalidOperationException) {{ u = "c"; }} return u;'
    elif shape == 6: st = f'if (k > 90) {{ return "l"; }} return G.Pass({body}, G.Key);'
    elif shape == 7: st = f'object u = {body}; return u switch {{ string {{ Length: > 2 }} n => n, _ => "" }};'
    else: st = f'return {body};'
    text = ' '.join(pre + [st])
    refs = any(q in text for q in ('Span<', 'AsSpan', 'ref var', 'Peek<', 'stackalloc'))
    waits = waits and not refs
    if waits: text = 'await Task.Yield(); ' + text
    if form in (32, 33): key = ('', '', 'Field("Bell.Rung")', '')
    args = f'F{i}(r0, r1, r2, 1)'
    row = f'        Null(nameof(F{i}), () => {{ {" ".join(setup)} {args}{".GetAwaiter().GetResult()" if waits else ""}; }}, {key[2]}.AsKey()){" with { HeldAtThrow = true }" if waits else ""},'
    method = f'    [MethodImpl(OnTheStack)]\n    private static {"async Task<string>" if waits else "string"} F{i}({", ".join(f"{x} {q}" for q, x in params)}, int k)\n    {{\n        {text}\n    }}\n'
    wrong = [w for w in wrong if w != e and not (key[0].startswith('.') and w == members(p, path))]
    return row, method, {'key': key[2], 'locals': locs, 'body': text, 'wrong': wrong}


rows, ms, ks = [], [], {}
for i in range(N):
    a, b, k = program(i); rows.append(a); ms.append(b); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n' + TYPES)
json.dump(ks, open(keys, 'w'))
