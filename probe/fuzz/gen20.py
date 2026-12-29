# gen20.py <seed> <count> <out> <keys>: a null that the code puts somewhere and reads back at once: in an array, a list, a struct or an object, alone and
# in one another, by an indexer, a getter, a factory or a method that gives it back. Optimized code goes on with the null from where it had it
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
src14 = open(os.path.join(here, 'gen14.py'), encoding='utf-8').read()
a, b, c = src14.index('import json'), src14.index("    row = f'new[]"), src14.index('    needed = use(v, end) if v else call')
FORMS = '''
    row = f'new[] {{ {other}, {e} }}'; form = R.randrange(51); v = 'x'; call = None; store = False; made = None
    if form == 0: pre.append(f'var s = new ArraySegment<{end}>({row});'); v = f's[1]'; locs += ['element ', 'get_Item']; wrong += ['s']
    elif form == 1: pre.append(f'var s = new ArraySegment<{end}>({row}).Slice(1);'); v = f's[0]'; locs += ['element ', 'get_Item']; wrong += ['s']
    elif form == 2: pre.append(f'var s = new ArraySegment<{end}>({row}, 1, 1);'); v = f's.Array[s.Offset]'; locs += ['element ']; wrong += ['s.Array']
    elif form == 3: pre.append(f'var s = ImmutableArray.Create({other}, {e});'); v = f's[1]'; locs += ['element ', 'get_Item']; wrong += ['s']
    elif form == 4: pre.append(f'var s = ImmutableArray.Create({row});'); v = R.choice([f's[1]', f's.ItemRef(1)']); locs += ['element ', 'get_Item', 'ItemRef']; wrong += ['s']
    elif form == 5: pre.append(f'var s = new Pack<{end}>({row});'); v = R.choice([f's[1]', f's.All[1]', f's.Last']); locs += ['element ', 'get_Item', 'Last']; wrong += ['s.All']
    elif form == 6: pre.append(f'var s = new Crate<{end}>({row});'); v = R.choice([f's[1]', f's.All[1]', f's.Last', f's.AsPack()[1]', f's.AsPack().Last']); locs += ['element ', 'get_Item', 'Last']; wrong += ['s.All', 's.AsPack()', 's']
    elif form == 7: v = R.choice([f'Wrap.Pack({other}, {e})[1]', f'Wrap.Pack({other}, {e}).All[1]', f'Wrap.Pack({other}, {e}).Last']); locs += ['element ', 'get_Item', 'Last']
    elif form == 8: v = R.choice([f'Wrap.Both({other}, {e})[1]', f'Wrap.Keep({row})[1]']); locs += ['element ']; wrong += ['Wrap.Both']
    elif form == 9: v = R.choice([f'Wrap.At({row}, 1)', f'Wrap.Second({other}, {e})', f'Wrap.Ref({row}, 1)', f'Wrap.Some({other}, {e})']); locs += ['element ', 'Wrap.At', 'Wrap.Second', 'Wrap.Ref', 'Wrap.Some', 'get_Item']
    elif form == 10: pre.append(f'var s = new List<{end}>(4) {{ {other}, {e} }};'); v = R.choice([f's[1]', f's[^1]']); locs += ['element ', 'get_Item']; wrong += ['s']
    elif form == 11: pre.append(f'var s = new List<{end}>(4); s.Add({other}); s.Add({e});'); v = R.choice([f's[1]', f's[s.Count - 1]']); locs += ['element ', 'get_Item']; wrong += ['s']
    elif form == 12: pre.append(f'List<{end}> s = [{other}, {e}];'); v = f's[1]'; locs += ['element ', 'get_Item']; wrong += ['s']
    elif form == 13: pre.append(f'var s = new {end}[2][]; s[0] = {row};'); v = f's[0][1]'; locs += ['element ']; wrong += ['s[0]', 's']
    elif form == 14: pre.append(f'var s = new[] {{ new[] {{ {other}, {other} }}, {row} }};'); v = R.choice([f's[1][1]', f's[^1][^1]']); locs += ['element ']; wrong += ['s[1]', 's[^1]', 's']
    elif form == 15: pre.append(f'var s = Duad<{end}>.Of({other}, {e});'); v = f's.Two'; locs += ['Two']; wrong += ['s']
    elif form == 16: pre.append(f'var s = new Nest<{end}>({other}, {e});'); v = R.choice([f's.In.Two', f's.Row[1]']); locs += ['element ', 'Two']; wrong += ['s.In', 's.Row', 's']
    elif form == 17: pre.append(f'var s = new Shelf<{end}> {{ Row = {row} }};'); v = R.choice([f's.Row[1]', f's.Second', f's.At(1)']); locs += ['element ', 'get_Second', '.At']; wrong += ['s.Row', 's']
    elif form == 18: v = R.choice([f'Shelf<{end}>.Of({other}, {e}).Row[1]', f'Shelf<{end}>.Of({other}, {e}).Second']); locs += ['element ', 'get_Second']
    elif form == 19: pre.append(f'var s = new Shelf<{end}>(); s.List.Add({other}); s.List.Add({e});'); v = f's.List[1]'; locs += ['element ', 'get_Item']; wrong += ['s.List', 's']
    elif form == 20: pre.append(f'var s = new Shelf<{end}> {{ Pack = new({row}) }};'); v = R.choice([f's.Pack[1]', f's.Pack.All[1]', f's.Pack.Last']); locs += ['element ', 'get_Item', 'Last']; wrong += ['s.Pack', 's.Pack.All', 's']
    elif form == 21: pre.append(f'var s = new Shelf<{end}>().Put({e});'); v = f's.One'; locs += ['One']; wrong += ['s']
    elif form == 22: pre.append(f'var s = new Shelf<{end}> {{ Nest = new({other}, {e}) }};'); v = R.choice([f's.Nest.In.Two', f's.Nest.Row[1]']); locs += ['element ', 'Two']; wrong += ['s.Nest', 's.Nest.In', 's.Nest.Row', 's']
    elif form == 23: pre.append(f'ReadOnlySpan<{end}> s = [{other}, {e}];'); v = f's[1]'; locs += ['element ', 'get_Item', 'InlineArray', 's[']; wrong += ['s']
    elif form == 24: pre.append(f'Span<{end}> s = {row};'); v = R.choice([f's[1]', f's.Slice(1)[0]', f's[1..][0]']); locs += ['element ', 'get_Item', 's[']; wrong += ['s']
    elif form == 25: pre.append(f'var s = new ReadOnlyMemory<{end}>({row});'); v = f's.Span[1]'; locs += ['element ', 'get_Item']; wrong += ['s']
    elif form == 26: pre.append(f'{end} x = {other}; foreach (var y in {row}) {{ x = y; }}'); v = f'x'; locs += ['variable x', 'local x', 'element ', 'variable y']; locs += seen
    elif form == 27: pre.append(f'var s = ({other}, {e});'); v = f's.Item2'; locs += ['Item2']; wrong += ['s']
    elif form == 28: pre.append(f'var s = new KeyValuePair<{end}, {end}>({other}, {e});'); v = f's.Value'; locs += ['get_Value', '.Value', 'KeyValuePair']; wrong += ['s', 's.Key']
    elif form == 29: pre.append(f'var s = k > 0 ? {row} : new[] {{ {other}, {other} }};'); v = R.choice([f's[1]', f's[k]']); locs += ['element ']; wrong += ['s']
    elif form == 30: pre.append(f'var s = new[] {{ {other}, {other} }}; s[1] = {e};'); v = R.choice([f's[1]', f's[^1]']); locs += ['element ']; wrong += ['s']
    elif form == 31: pre.append(f'var s = new {end}[3]; s[k] = {e};'); v = f's[k]'; locs += ['element ']; wrong += ['s']
    elif form == 32: pre.append(f'var s = new {end}[2, 2]; s[1, 1] = {e};'); v = f's[1, 1]'; locs += ['element ', '].Get']; wrong += ['s']
    elif form == 33: pre.append(f'var s = new ValueTuple<{end}[], int>({row}, 1);'); v = R.choice([f's.Item1[s.Item2]', f's.Item1[1]']); locs += ['element ']; wrong += ['s.Item1', 's']
    elif form == 34: v = R.choice([f'{row}.AsSpan(1)[0]', f'{row}.ToArray()[1]', f'((IList<{end}>){row})[1]', f'((IReadOnlyList<{end}>){row})[k]']); locs += ['element ', 'get_Item']
    elif form == 35: pre.append(f'var s = new StrongBox<{end}[]>({row});'); v = f's.Value[1]'; locs += ['element ']; wrong += ['s.Value', 's']
    elif form == 36: pre.append(f'var s = new StrongBox<{end}>({e});'); v = f's.Value'; locs += ['Value']; wrong += ['s']
    elif form == 37: pre.append(f'var s = new Duet<{end}>({other}, {e});'); v = R.choice([f's.Two', f'(s with {{ One = {other} }}).Two']); locs += ['Two']; wrong += ['s', 's.One']
    elif form == 38: pre.append(f'Duad<{end}>? s = Duad<{end}>.Of({other}, {e});'); v = R.choice([f's.Value.Two', f's.GetValueOrDefault().Two']); locs += ['Two']; wrong += ['s', 's.Value']
    elif form == 39: pre.append(f'var s = {row}; var t = s; var u0 = t;'); v = f'u0[1]'; locs += ['element ']; wrong += ['s', 't', 'u0']
    elif form == 40: pre.append(f'var s = new Shelf<{end}>(); var t = s; t.Row = {row};'); v = f's.Row[1]'; locs += ['element ']; wrong += ['s.Row', 's', 't']
    elif form == 41: pre.append(f'var s = new Shelf<{end}>(); var t = {row}; s.Row = t; t[1] = {e};'); v = R.choice([f's.Row[1]', f't[1]']); locs += ['element ']; wrong += ['s.Row', 's', 't']
    elif form == 42: pre.append(f'var s = new Shelf<{end}>(); s.Row = {row}; s.Row[0] = {other};'); v = f's.Row[1]'; locs += ['element ']; wrong += ['s.Row', 's']
    elif form == 43: pre.append(f'{end}[] s = {row}; Array.Reverse(s);'); v = f's[0]'; locs += ['element ']; wrong += ['s']
    elif form == 44: pre.append(f'var (x, y) = ({e}, {other});'); v = f'x'; locs += ['variable x', 'local x', 'captured x', 'Item1']; locs += seen; wrong += ['y']
    elif form == 45: pre.append(f'var s = new {end}[4]; s[0] = {other}; s[1] = {e}; s[2] = {other};'); v = f's[1]'; locs += ['element ']; wrong += ['s', 's[0]', 's[2]']
    elif form == 46: pre.append(f'var s = new Crate<{end}[]>([{row}, {row}]);'); v = R.choice([f's[1][1]', f's.Last[1]', f's.All[0][1]']); locs += ['element ', 'get_Item']; wrong += ['s[1]', 's.Last', 's.All[0]', 's.All', 's']
    elif form == 47: pre.append(f'var s = new Crate<Pack<{end}>>([new({row}), new({row})]);'); v = R.choice([f's[1][1]', f's.Last.Last', f's.All[0][1]']); locs += ['element ', 'get_Item', 'Last']; wrong += ['s[1]', 's.All[0]', 's.All', 's']
    else: v = e
'''
AFTER = '''
    if made: key = ('', '', made, '')
    # what the frame is like
    frame = R.randrange(9); long = R.random() < .06
    if frame == 0: pre.insert(0, 'Span<int> room = stackalloc int[k * 5]; room[k] = k; G.Total ^= room[k + 1];')
    elif frame == 1: pre.insert(0, 'int* room = stackalloc int[8]; room[k] = k; G.Total ^= room[k + 1];')
    elif frame == 2: st = f'using (new MemoryStream()) {{ {st} }}'
    elif frame == 3: st = f'lock (new object()) {{ {st} }}'
    elif frame == 4: st = f'checked {{ G.Total ^= k * 3; {st} }}'
    elif frame == 5: pre.insert(R.randint(0, len(pre)), 'var wide = Vector128.Create(k, 2, 3, 4) + Vector128.Create(k); G.Total ^= wide.GetElement(k); Int128 far = k; far *= 7; G.Total ^= (int)far;')
    elif frame == 6: pre.insert(0, 'double d = k; float h = k * 1.5f; d += h * 2; G.Total ^= (int)(d * h);')
    if long:
        turn = R.randrange(4)
        if turn == 0: pre.insert(R.randint(0, len(pre)), 'for (int turn = 0; turn < 120000; turn++) { G.Total ^= turn & k; }')
        elif turn == 1: st = f'for (int turn = 0; turn < 120000; turn++) {{ if (turn < 119990) {{ G.Total ^= turn & k; continue; }} {st.replace("goto done", "goto done") if "for (int i" not in st else st} }} return "z";'
        elif turn == 2: pre.insert(R.randint(0, len(pre)), f'string last = ""; foreach (int turn in Enumerable.Range(0, 120000)) {{ if (turn % 60000 == 5) {{ last += {whole()}; }} }} G.Use(last, k);')
        else: st = f'int turn = 0; while (true) {{ if (++turn < 120000) {{ G.Total ^= turn; if (turn % 50000 == 0) {{ G.Use("" + {whole()}, turn); }} continue; }} {st} }}'
'''
body = src14[a:b] + FORMS.strip('\n') + '\n' + src14[c:]
def sub(x, y):
    global body
    assert body.count(x) == 1, (x, body.count(x)); body = body.replace(x, y)
sub("    text = ' '.join(pre + [st])\n", AFTER.strip('\n') + "\n    text = ' '.join(pre + [st])\n")
sub("R.seed(seed * 8191)", "R.seed(seed * 10007)")
sub("'Peek<', 'stackalloc'))", "'Peek<', 'stackalloc', 'Cursor<', 'delegate*', 'ref s[', 'int*', '.Span[', 'lock (', 'Row4<'))")
sub("    if form in (32, 33): key = ('', '', 'Field(\"Bell.Rung\")', '')\n", '')
sub("    private static {\"async Task<string>\" if waits else \"string\"} F{i}", "    private static {\"async Task<string>\" if waits else \"unsafe string\"} F{i}")
sub("    [MethodImpl(OnTheStack)]", "    [MethodImpl(OnTheStack{R.choice([\"\"] * 6 + [\" | MethodImplOptions.AggressiveOptimization\"])})]")
sub("def program(i):\n", '''TYPES += """public readonly struct Pack<T>(T[] all) { private readonly T[] _all = all; public T this[int i] => _all[i]; public T[] All => _all; public T Last => _all[^1]; public int Count => _all.Length; }
public sealed class Crate<T>(T[] all) { private readonly T[] _all = all; public T this[int i] => _all[i]; public T[] All => _all; public T Last => _all[_all.Length - 1]; public Pack<T> AsPack() => new(_all); }
public struct Duad<T> { public T One, Two; public static Duad<T> Of(T a, T b) => new() { One = a, Two = b }; }
public struct Nest<T> { public Duad<T> In; public T[] Row; public Nest(T a, T b) { In = Duad<T>.Of(a, b); Row = [a, b]; } }
public sealed class Shelf<T> { public T[] Row; public List<T> List = new(4); public Pack<T> Pack; public Nest<T> Nest; public T One; public T Second => Row[1]; public T At(int i) => Row[i]; public Shelf<T> Put(T v) { One = v; return this; } public static Shelf<T> Of(params T[] all) => new() { Row = all }; }
public static class Wrap { public static Pack<T> Pack<T>(params T[] all) => new(all); public static T[] Both<T>(T a, T b) => [a, b]; public static T At<T>(T[] all, int i) => all[i]; public static T[] Keep<T>(T[] all) => all; public static T Second<T>(params T[] all) => all[1]; public static T Some<T>(params ReadOnlySpan<T> all) => all[1]; public static ref T Ref<T>(T[] all, int i) => ref all[i]; }
public readonly record struct Duet<T>(T One, T Two);
public sealed class Held<T>(T v) { private readonly T _v = v; public static implicit operator T(Held<T> h) => h._v; }
public sealed class Duo<TA, TB>(TA one, TB two) { public void Deconstruct(out TA a, out TB b) { a = one; b = two; } }
[InlineArray(4)] public struct Row4<T> { private T _first; }
public static class Extras { extension<T>(T v) { public T Echo => v; } }
public sealed class Tidy<T> where T : class { public T Value { get => field; set => field = value; } public T Once => Value ?? null; }
public ref struct Cursor<T>(ref T now) { public ref T Now = ref now; }
public sealed class Live<T> where T : class { public volatile T Now; public T Then; }
public sealed record Tale(string One, int Two);
[InlineArray(5000)] public struct Fill { private long _first; }
public sealed class Vast<T> { public Fill Fill; public T Far; public int Count; }
public interface ITake<T> { static virtual T Take(T v) => v; }
public sealed class Taker<T> : ITake<T>;
public interface IProduce<out T> { T Get(); }
public sealed class Producer<T>(T v) : IProduce<T> { public T Get() => v; }
public class Deal<T>(T it) { public T Now => it; }
public sealed class Deed<T>(int n, T it) : Deal<T>(it) { public T Read() => n > 90 ? default : Now; }
"""
head = head.replace('    public static string Pass(', """    public static T Alike<T>(T v) => v;
    public static T PickOf<T>(int at, params ReadOnlySpan<T> all) => all[at];
    public static T Taken<TTake, T>(T v) where TTake : ITake<T> => TTake.Take(v);
    public static string Pass(""", 1).replace('using System.Runtime.CompilerServices;', 'using System.Collections.Frozen;\\nusing System.Runtime.CompilerServices;\\nusing System.Runtime.InteropServices;\\nusing System.Runtime.Intrinsics;', 1)


def program(i):
''')
exec(compile(body, 'gen20', 'exec'))
