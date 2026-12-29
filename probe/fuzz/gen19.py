# gen19.py <seed> <count> <out> <keys>: what no other generator has: loops that run so long that the runtime replaces the method's code while it
# runs, frames with memory of a size known only as they run, and the rarer constructs of C#: conversions, Deconstruct, function pointers, inline
# arrays, extension members, fields of a ref struct that are references, null references, objects so large that a check comes before the read
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
src14 = open(os.path.join(here, 'gen14.py'), encoding='utf-8').read()
a, b, c = src14.index('import json'), src14.index("    row = f'new[]"), src14.index('    needed = use(v, end) if v else call')
FORMS = '''
    row = f'new[] {{ {other}, {e} }}'; form = R.randrange(44); v = 'x'; call = None; store = False; made = None
    if form == 0: pre.append(f'var s = new Held<{end}>({e}); {end} x = s;'); locs += seen + ['op_Implicit', 'v']
    elif form == 1: pre.append(f'var s = new Held<{end}>({e});'); v = f'(({end})s)'; locs += ['op_Implicit', 'Held']
    elif form == 2: pre.append(f'var (x, y) = new Duo<{end}, int>({e}, k);'); locs += seen + ['Deconstruct', 'argument a of', 'one']
    elif form == 3: pre.append(f'delegate*<{end}, {end}> f = &G.Alike<{end}>;'); v = f'f({e})'; locs += ["Alike", "argument v", "pointer"]
    elif form == 4: pre.append(f'var s = new Row4<{end}>(); s[0] = {other}; s[1] = {e};'); v = R.choice(['s[k]', 's[1]']); locs += ['element ', 's[', '_first', 'Row4', 'InlineArray', 'Span<T>.get_Item']
    elif form == 5: v = f'{e}.Echo'; locs += ['Echo', 'argument v']
    elif form == 6: pre.append(f'var s = new Tidy<{end}> {{ Value = {e} }};'); v = R.choice(['s.Value', 's.Once']); locs += ['Value', 'Once', 'Tidy']
    elif form == 7: pre.append(f'Memory<{end}> s = {row};'); v = 's.Span[k]'; locs += ['element ', 'Item', 'Span']
    elif form == 8: pre.append(f'var s = {row}.AsMemory(1);'); v = 's.Span[0]'; locs += ['element ', 'Item', 'Span']
    elif form == 9: v = f'Unsafe.As<{end}>({e})'; locs += ['Unsafe']
    elif form == 10: pre.append(f'var s = {row};'); v = 'Unsafe.Add(ref s[0], k)'; locs += ['element ', 'Add', 's[']
    elif form == 11: pre.append(f'var t = {row}; var s = new Cursor<{end}>(ref t[k]);'); v = 's.Now'; locs += ['Now', 'element ', 'Cursor', 'now']
    elif form == 12: pre.append(f'var s = new Dictionary<int, {end}> {{ [k] = {e} }}; ref var x = ref CollectionsMarshal.GetValueRefOrNullRef(s, k);'); locs += seen + ['Item', 'element ', 'GetValueRefOrNullRef', 'value']
    elif form == 13: made = 'Return("CollectionsMarshal.GetValueRefOrNullRef")'; pre.append(f'var s = new Dictionary<int, {end}> {{ [k] = {other} }}; ref var x = ref CollectionsMarshal.GetValueRefOrNullRef(s, k + 5);'); locs += seen + ['GetValueRefOrNullRef']
    elif form == 14: pre.append(f'var s = new Live<{end}> {{ Now = {e} }};'); v = 's.Now'; locs += ['Now']
    elif form == 15: pre.append(f'var s = new Live<{end}> {{ Then = {e} }};'); v = f'Interlocked.CompareExchange(ref s.Then, {other}, null)'; locs += ['CompareExchange', 'Then']
    elif form == 16: made = 'Return("Slip<string>.X")'; pre.append(f'Tale s = k > 90 ? new Tale("x", 2) : null;'); v = None; call = '(s with { Two = k }).One'; locs += ['variable s', 'local s']
    elif form == 17: v = None; call = f'new Func<string>({e}.ToString)()'; locs += ['captured']
    elif form == 18: pre.append(f'var s = new Vast<{end}> {{ Far = {e} }};'); v = 's.Far'; locs += ['Far']
    elif form == 19: made = 'Return("Vast.X")'; pre.append(f'Vast<{end}> s = k > 90 ? new() : null;'); v = None; call = R.choice(['s.Count', 's.Far', 's.Fill[k]']); locs += ['variable s', 'local s']
    elif form == 20: v = f'G.PickOf(k, {other}, {e})'; locs += ['PickOf', 'element ', 'all[', 'Item']
    elif form == 21: pre.append(f'List<{end}> s = [{other}, .. {row}];'); v = 's[2]'; locs += ['element ', 'Item', 's[']
    elif form == 22: pre.append(f'{end}[] s = [.. {row}, {other}];'); v = 's[k]'; locs += ['element ', 's[']
    elif form == 23: pre.append(f'var s = (1, 2, "c", 4L, 5, 6.5, 7, {e});'); v = 's.Item8'; locs += ['Item8', 'Item1', 'Rest']
    elif form == 24: v = f'G.Taken<Taker<{end}>, {end}>({e})'; locs += ['Take', 'argument v']
    elif form == 25: pre.append(f'IProduce<object> s = new Producer<{end}>({e});'); v = f'(({end})s.Get())'; locs += ['Get', 'Producer']
    elif form == 26: pre.append(f'object[] s = {row};'); v = f'(({end})s[k])'; locs += ['element ', 's[']
    elif form == 27: pre.append(f'IReadOnlyList<object> s = new List<{end}>({row});'); v = f'(({end})s[k])'; locs += ['element ', 'Item']
    elif form == 28: pre.append(f'var s = new Dictionary<string, {end}> {{ ["q"] = {other}, ["w"] = {e} }}.ToFrozenDictionary();'); v = 's["w"]'; locs += ['element ', 'Item']
    elif form == 29: pre.append(f'var s = new ConcurrentQueue<{end}>({row}); s.TryDequeue(out _); s.TryDequeue(out var x);'); locs += seen + ['TryDequeue', 'argument result']
    elif form == 30: pre.append(f'var s = new Lazy<{end}>(() => {e});'); v = 's.Value'; locs += ['Value', 'Lazy']
    elif form == 31: pre.append(f'var s = new PriorityQueue<{end}, int>(); s.Enqueue({e}, 1); s.Enqueue({other}, 2);'); v = R.choice(['s.Dequeue()', 's.Peek()']); locs += ['Dequeue', 'Peek']
    elif form == 32: pre.append(f'var s = Task.FromResult({e});'); v = R.choice(['s.Result', 's.GetAwaiter().GetResult()']); locs += ['Result']
    elif form == 33: pre.append(f'var s = new ArraySegment<{end}>({row}, 1, 1);'); v = 's[0]'; locs += ['element ', 'Item']
    elif form == 34: pre.append(f'var s = new Deed<{end}>(k, {e});'); v = R.choice(['s.Now', 's.Read()']); locs += ['Read', 'Now', 'Deed', 'it']
    elif form == 35: pre.append(f'var s = {row}; {end} x; fixed (int* p = new[] {{ k, 2 }}) {{ x = s[*p]; }}'); locs += seen + ['element ', 's[']
    elif form < 40: v = e
    else: pre.append(f'var x = {e};'); locs += seen
    if made: setup = [f'var r{j} = {NEW[x]};' for j, (_, x) in enumerate(params)]
'''
AFTER = '''
    if made: key = ('', '', made, '')
    # what the frame is like
    frame = R.randrange(9); long = R.random() < .5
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
sub("R.seed(seed * 8191)", "R.seed(seed * 9973)")
sub("'Peek<', 'stackalloc'))", "'Peek<', 'stackalloc', 'Cursor<', 'delegate*', 'ref s[', 'int*', '.Span[', 'lock (', 'Row4<'))")
sub("    if form in (32, 33): key = ('', '', 'Field(\"Bell.Rung\")', '')\n", '')
sub("    private static {\"async Task<string>\" if waits else \"string\"} F{i}", "    private static {\"async Task<string>\" if waits else \"unsafe string\"} F{i}")
sub("    [MethodImpl(OnTheStack)]", "    [MethodImpl(OnTheStack{R.choice([\"\"] * 6 + [\" | MethodImplOptions.AggressiveOptimization\"])})]")
sub("def program(i):\n", '''TYPES += """public sealed class Held<T>(T v) { private readonly T _v = v; public static implicit operator T(Held<T> h) => h._v; }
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
exec(compile(body, 'gen19', 'exec'))
