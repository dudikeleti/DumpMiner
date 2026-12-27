# gen12.py <seed> <count> <out> <keys>: async methods, iterators, local functions, references, tuples, patterns and guarded blocks: values that
# the compiler moves to a state machine, a closure or a variable of its own before the statement needs them
import json, os, random, re, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
g = {'R': random.Random(seed * 7919)}
exec(src[src.index("NS='"):src.index('def safe(')], g)
M, INT, CALL, NEW, chain, R = g['M'], g['INT'], g['CALL'], g['NEW'], g['chain'], g['R']
INT = {**INT, 'Address': ['.GetHashCode()'], 'Country': ['.GetHashCode()']}
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")]
HELP = '''    public static async Task<T> Later<T>(T v) { await Task.Yield(); return v; }
    public static async ValueTask<T> Soon<T>(T v) { if (Total < 0) { await Task.Yield(); } return v; }
    public static Task<T> Done<T>(T v) => Task.FromResult(v);
    public static T Same<T>(T v) => v;
    [MethodImpl(MethodImplOptions.NoInlining)] public static T Far<T>(T v) => v;
    [MethodImpl(MethodImplOptions.NoInlining)] public static void Take<T>(T v, out T into) => into = v;
    public static void Give<T>(T v, ref T into) => into = v;
    public static Scope Open() => new();
    public static void Drain(IEnumerable<string> all) { foreach (string s in all) { Text = s; } }
    public static async Task DrainLater(IAsyncEnumerable<string> all) { await foreach (string s in all) { Text = s; } }
'''
head = head.replace('    public static string Pass(', HELP + '    public static string Pass(', 1)
# Each crash keeps its thread, also one of the pool.
head = head.replace('    static G() { ', '    static G() { ThreadPool.SetMinThreads(500, 500); ', 1)
TYPES = 'public sealed class Scope : IDisposable { public int Depth = 1; public void Dispose() => G.Total++; }\n'


def members(e, path):
    return e + ''.join(m[0] for _, m in path)


def nullify(o, path):
    s = []
    for j, (t, m) in enumerate(path):
        if j == len(path) - 1:
            s.append(m[3].format(o=o, v='null') + ';')
        else:
            s.append(f'var v{j} = {NEW[m[1]]}; ' + m[3].format(o=o, v=f'v{j}') + ';'); o = f'v{j}'
    return s


def use(e, t):
    """An expression that needs the value and gives something to append."""
    strs = [m[0] for m in M.get(t, []) if m[1] == 'string']
    return e + R.choice(INT[t] * 2 + strs * 2 + CALL.get(t, []))


def program(i):
    ts = ['Node', 'Order', 'Customer']; R.shuffle(ts)
    params = [('a', ts[0]), ('b', R.choice(ts)), ('c', ts[2])]
    kind = R.choice(['async'] * 5 + ['iterator'] * 2 + ['stream'] + ['plain'] * 4)
    vi = R.randrange(3); p, t = params[vi]
    path = chain(t, R.randint(1, 3)); key = path[-1][1]; end = key[1]; e = members(p, path)
    setup = [f'var r{j} = {NEW[x]};' for j, (_, x) in enumerate(params)] + nullify(f'r{vi}', path)
    wrong, locs, pre, aux = [], [], [], ''
    waits = kind in ('async', 'stream')

    def pause():
        if kind == 'iterator': return R.choice(['yield return "p";', 'yield return "" + k;'])
        if kind == 'stream' and R.random() < .5: return 'yield return "p";'
        return R.choice(['await Task.Yield();', 'await Task.CompletedTask;', 'k = await G.Later(k);', 'await Task.Yield();', 'await G.Later(k).ConfigureAwait(false);']) if waits else R.choice(['G.Total++;', 'G.Use("p", k);'])

    def whole():
        """A part of the statement that is whole."""
        q, x = R.choice(params); way = chain(x, R.randint(0, 2))
        if way and q == p and way[0][1][0] == path[0][1][0]: way = []
        o = members(q, way); x = way[-1][1][1] if way else x
        if o != q: wrong.append(o)
        if waits and R.random() < .3: o = f'(await G.{R.choice(["Later", "Soon", "Done"])}({o}))'; wrong.append(o)
        elif R.random() < .15: o = f'G.{R.choice(["Same", "Far"])}({o})'; wrong.append(o)
        return use(o, x)

    form = R.randrange(17); v = 'x'; seen = [f'variable x', 'local x', 'captured x']; other = NEW.get(end, '"z"')
    typed = end if end != 'string' else 'string'
    cut = R.randint(0, len(path) - 1); mid = path[cut - 1][1][1] if cut else t; front, back = members(p, path[:cut]), ''.join(m[0] for _, m in path[cut:])
    if form <= 1: v = e
    elif form <= 3: pre.append(f'var x = {e};'); locs += seen; pre += [pause()] * R.randint(0, 2)
    elif form == 4 and waits:
        pre.append(f'var x = await G.{R.choice(["Later", "Later", "Soon", "Done"])}({e});'); locs += seen + ['G.Later', 'G.Soon', 'G.Done', 'argument v']
    elif form == 5 and waits: v = f'(await G.{R.choice(["Later", "Soon", "Done"])}({e}))'; locs += ['G.Later', 'G.Soon', 'G.Done', 'argument v']
    elif form in (6, 7) and waits: pre.append(f'var h = await G.{R.choice(["Later", "Soon"])}({front});'); v = 'h' + back; pre += [pause()] * R.randint(0, 1)
    elif form in (4, 5): pre.append(f'var h = {front};'); pre.append(pause()); v = 'h' + back
    elif form in (6, 8): pre.append(f'var x = {e}; Func<int, string> f = z => z + "" + {use("x", end)};'); locs += seen; v = None; call = 'f(k)'
    elif form in (7, 9): pre.append(f'var x = {e}; string L(int z) => z + "" + {use("x", end)};'); locs += seen; v = None; call = 'L(k)'
    elif form == 10: pre.append(f'G.Take({e}, out var x);'); locs += seen + ['argument into', 'argument v', 'G.Take']
    elif form == 11: pre.append(f'{typed} x = {other}; G.Give({e}, ref x);'); locs += seen + ['argument into', 'argument v']
    elif form == 12: pre.append(f'var (x, w) = ({e}, {R.choice([q for q, _ in params])});'); locs += seen; wrong.append('w'); pre.append('G.Use("" + w, k);')
    elif form == 13: pre.append(f'var x = (One: {other}, Two: {e});'); v = 'x.Two'; locs += ['Item2', 'Two'] + seen; wrong += ['x.One', 'x.Item1']
    elif form == 14: pre.append(f'var x = k switch {{ > 90 => {other}, 1 => {e}, _ => {other} }};'); locs += seen
    elif form == 15: v = f'G.{R.choice(["Same", "Far"])}({e})'; locs += ['G.Same', 'G.Far', 'argument v']
    else: pre.append(f'var x = k > 90 ? {other} : {e};'); locs += seen; pre += [pause()] * R.randint(0, 1)
    needed = use(v, end) if v else call
    if R.random() < .5: pre.insert(R.randint(0, len(pre)), f'G.Use("" + {whole()}, k);')
    if R.random() < .4: pre.insert(R.randint(0, len(pre)), pause())
    b, z = [whole() for _ in range(R.randint(0, 2))], [whole() for _ in range(R.randint(0, 2))]
    body = ' + '.join(['""'] + b + [needed] + z)
    given = lambda what: f'yield return {what};' if kind in ('iterator', 'stream') else f'return {what};'
    shape = R.randrange(8)
    if shape <= 2: st = given(body)
    elif shape == 3: st = f'string u = {body}; {pause()} ' + given('u')
    elif shape == 4: st = f'string u = ""; for (int i = 0; i < 2; i++) {{ {pause()} u += {body}; }} ' + given('u')
    elif shape == 5 and kind in ('async', 'plain'): st = f'try {{ {pause()} return {body}; }} finally {{ G.Total++; }}'
    elif shape == 6 and kind in ('async', 'plain'): st = f'using var open = G.Open(); {given(body + " + open.Depth")}'
    elif shape == 7 and 'await' not in body: st = f'string u; lock ({R.choice('abc')}) {{ u = {body}; }} ' + given('u')
    else: st = f'if (k > 90) {{ {given(chr(34) + "l" + chr(34))} }} ' + given(f'G.Pass({body}, G.Key)')
    text = ' '.join(pre + [st])
    returns = {'async': 'async Task<string>', 'iterator': 'IEnumerable<string>', 'stream': 'async IAsyncEnumerable<string>', 'plain': 'string'}[kind]
    if waits and 'await' not in text: text = 'await Task.Yield(); ' + text
    if kind in ('iterator', 'stream') and 'yield' not in text: text += ' yield return "e";'
    args = f'F{i}(r0, r1, r2, 1)'
    run = {'async': f'{args}.GetAwaiter().GetResult();', 'iterator': f'G.Drain({args});', 'stream': f'G.DrainLater({args}).GetAwaiter().GetResult();', 'plain': f'{args};'}[kind]
    held = ' with { HeldAtThrow = true }' if waits else ''
    name = ', '.join(f'{x} {q}' for q, x in params)
    row = f'        Null(nameof(F{i}), () => {{ {" ".join(setup)} {run} }}, {key[2]}.AsKey()){held},'
    method = f'    [MethodImpl(OnTheStack)]\n    private static {returns} F{i}({name}, int k)\n    {{\n        {text}\n    }}\n'
    wrong = [w for w in wrong if w != e and not (key[0].startswith('.') and w == members(p, path))]
    return row, method, {'key': key[2], 'locals': locs, 'body': f'{kind}: {text}', 'wrong': wrong}


rows, ms, ks = [], [], {}
for i in range(N):
    a, b, k = program(i); rows.append(a); ms.append(b); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n' + TYPES)
json.dump(ks, open(keys, 'w'))
