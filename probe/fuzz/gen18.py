# gen18.py <seed> <count> <out> <keys>: methods that end with a call: optimized code jumps there, so that the method leaves the stack, and the
# frame below it called another method, or the same one by another object and with other arguments. What the frame below passed is then not
# what the failing code got. The objects on the way often have a null where the failing one has none
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")]
R = random.Random(seed * 18041)
NOINL = '[MethodImpl(MethodImplOptions.NoInlining)] '
COUNT = 6
USES = {'T': ['.Length', '.Trim()', '.Length.ToString()', '.ToUpperInvariant()', '[0]'], 'N': ['.Size', '.Plain()', '.Far()', '.Virtual()', '.Link.Size', '.ToString()', '.Shown'], 'V': ['.Length', '[0]']}
FULL = {'T': '"t"', 'N': 'new IT(9)', 'V': 'new int[3]'}
TYPE = {'T': 'string', 'N': 'IT', 'V': 'int[]'}


def program(i, want):
    it, jt, face, ext = f'It{i}', f'Jt{i}', f'IGo{i}', f'Ext{i}'
    count = R.randint(2, 4); void = R.randrange(count); kinds = [R.choice('TTNNV') for _ in range(count)]; reads = {}
    m = R.choice([1, 1, 2, 2, 3]); kind = [R.choice(['inst', 'inst', 'virt', 'virt', 'face', 'static', 'ext', 'deleg']) for _ in range(m)]
    steps = R.choice([None, R.randint(0, 5), R.randint(1, 5)]) if m > 1 else R.randint(0, 5)
    derived = [R.random() < .35 for _ in range(COUNT)]; way = {j: R.choice(['base', 'pass', 'turn']) for j in range(m)}
    broken = R.randrange(COUNT) if want and R.random() < .6 else None
    link = lambda o: None if o is None or o == broken else (o + 1) % COUNT

    def one(j, objects, t, p, q):
        """An object that a method has, as it names it, and which one that is."""
        me = 's.' if kind[j] in ('static', 'ext') else ''
        k = R.choice(objects)
        return {'this': (me[:-1] or 'this', t), 'p': ('p', p), 'q': ('q', q), 'link': (f'{me}Link', link(t)), 'plink': ('p.Link', link(p)), 'far': (f'{me}Link.Link', link(link(t)))}[k], k

    def call(j, by, n, p, q):
        args = f'{n}, {p}, {q}'
        return f'It{i}.Go{j}x({by}, {args})' if kind[j] == 'static' else f'{by}.Do{j}x({args})' if kind[j] == 'deleg' else f'(({face}){by}).Go{j}x({args})' if kind[j] == 'face' and by != 'base' and R.random() < .5 else f'{by}.Go{j}x({args})'

    # What each method passes on, the same at each of its runs.
    hop = [(R.choice(['this', 'p', 'q', 'link', 'link', 'plink', 'far']), R.choice(['this', 'p', 'q', 'q', 'link', 'plink']), R.choice(['this', 'p', 'p', 'q', 'link', 'plink']), R.random() < .35 and R.randrange(count)) for _ in range(m)]
    at = lambda k, t, p, q: {'this': t, 'p': p, 'q': q, 'link': link(t), 'plink': link(p), 'far': link(link(t))}[k]
    name = lambda k, j: (lambda me: {'this': me[:-1] or 'this', 'p': 'p', 'q': 'q', 'link': f'{me}Link', 'plink': 'p.Link', 'far': f'{me}Link.Link'}[k])('s.' if kind[j] in ('static', 'ext') else '')
    start = [R.randrange(COUNT) for _ in range(3)]; j, n = 0, steps if steps is not None else m - 1
    if want and R.random() < .6: start[R.randint(1, 2)] = None
    # Where an argument that is null got that: from the program's first method, or from a method on the way.
    t, p, q = start; pa, qa = 'b', 'c'; ph, qh = [], [] # the parameters that the value of each argument came through
    into = lambda own, h, v: [f'argument {v} of DumpMiner.CrashPrograms.Shapes.{own}'] + h
    while True:
        own = f'It{i}.Go{j}x' if kind[j] != 'ext' else f'Ext{i}.Go{j}x'
        if kind[j] == 'virt' and derived[t]:
            ph, qh = into(f'Jt{i}.Go{j}x', ph, 'p'), into(f'Jt{i}.Go{j}x', qh, 'q')
            if way[j] == 'pass': t, p, q, pa, qa, ph, qh = link(t), q, p, qa, pa, qh, ph
            elif way[j] == 'turn': t, p, pa, ph = p, t, 'way', []
            if way[j] != 'base': own = f'It{i}.On{j}x'
            if t is None: return None
        ph, qh = into(own, ph, 'p'), into(own, qh, 'q')
        if n == 0: break
        to, a, b, own = hop[j]
        if own is not False: reads[(t, own)] = True
        if p is None and 'plink' in (to, a, b) or link(t) is None and 'far' in (to, a, b): return None
        pa, qa = [{'p': pa, 'q': qa}.get(x, 'way') for x in (a, b)]; ph, qh = [{'p': ph, 'q': qh}.get(x, []) for x in (a, b)]; t, p, q = at(to, t, p, q), at(a, t, p, q), at(b, t, p, q); j = (j + 1) % m; n -= 1
        if t is None: return None
    last = j; parts = []; lost = None
    if want: void = None; at_null = R.randrange(count)
    for x in range(count):
        for _ in range(9):
            k = R.choice(['this', 'this', 'p', 'p', 'q', 'link', 'plink'])
            if k == 'plink' and p is None: k = 'p'
            o = at(k, t, p, q)
            if (o is None) == (want and x == at_null): break
        on = name(k, last)
        if o is None:
            if void is not None or lost: return None
            lost = k
        if x == void and reads.get((o, x)): return None
        reads[(o, x)] = x != void
        parts.append((f'{on}.' if on != 'this' or R.random() < .2 else '') + f'{kinds[x]}{x}x{R.choice(USES[kinds[x]])}')
    if void is None and not lost: return None
    R.shuffle(parts)

    def final(own):
        form = R.randrange(4)
        if form <= 1: return '{ return ' + ' + '.join(['""'] + own) + '; }'
        if form == 2: return '{ return $"{' + '} {'.join(f'({p})' for p in own) + '}"; }'
        return '{ string s0 = ""; ' + ' '.join(f's0 += {p};' for p in own) + ' return s0; }'

    methods, overrides, statics = [], [], []
    for j in range(m):
        to, a, b, own = hop[j]; by = name(to, j); me = 's.' if kind[j] in ('static', 'ext') else ''
        read = f'G.Use("" + {me}{kinds[own]}{own}x{R.choice(USES[kinds[own]])}, n); ' if own is not False else ''
        on = f'{read}return {call((j + 1) % m, by, "n - 1", name(a, j), name(b, j))};'
        others = [f'{R.choice(["p.", "q.", me])}{kinds[x]}{x}x{R.choice(USES[kinds[x]])}' for x in range(count)]
        body = f'if (n > 0) {{ {on} }} {final(parts if j == last else others)}' if steps is not None else final(parts) if j == last else f'{{ {on} }}'
        how = R.choice([NOINL, NOINL, '', '']); args = f'int n, {it} p, {it} q'
        if kind[j] == 'ext': statics.append(f'{how}public static string Go{j}x(this {it} s, {args}) {{ {body} }}')
        elif kind[j] == 'static': methods.append(f'{how}public static string Go{j}x({it} s, {args}) {{ {body} }}')
        elif kind[j] == 'virt':
            methods.append(f'{how}public virtual string Go{j}x({args}) {{ {body} }}')
            # An override passes on to the base's method of itself or, once, of another object.
            pas = {'base': f'base.Go{j}x(n, p, q)', 'pass': f'Link.On{j}x(n, q, p)', 'turn': f'p.On{j}x(n, this, q)'}[way[j]]
            overrides.append(f'{R.choice([NOINL, ""])}public override string Go{j}x({args}) => {pas};')
            methods.append(f'{how}public string On{j}x({args}) {{ {body} }}')
        else: methods.append(f'{how}public string Go{j}x({args}) {{ {body} }}')
        if kind[j] == 'deleg': methods.append(f'public Func<int, {it}, {it}, string> Do{j}x;')
    entry = R.choice(['direct', 'direct', 'tail', 'delegate', 'lambda', 'field']); n0 = 'k'
    first = call(0, 'a', n0, 'b', 'c')
    if entry == 'delegate' and kind[0] in ('inst', 'virt', 'face', 'ext'): text = f'Func<int, {it}, {it}, string> d = a.Go0x; return "" + d(k, b, c);'
    elif entry == 'lambda': text = f'Func<{it}, string> d = x => {call(0, "x", n0, "b", "c")}; return "" + d(a);'
    elif entry == 'field': text = f'var x = a; var y = b; return "" + {call(0, "x", n0, "y", "c")};'
    else: text = f'return {first};' if entry == 'tail' else f'return "" + {first};'
    sets = [f'var o = new {it}[{COUNT}];'] + [f'o[{n}] = new {jt if derived[n] else it}({n});' for n in range(COUNT)] + [f'for (int n = 0; n < {COUNT}; n++) {{ o[n].Link = o[(n + 1) % {COUNT}]; }}']
    for j, k in enumerate(kind):
        if k == 'deleg': sets.append(f'foreach (var x in o) {{ x.Do{j}x = x.Go{j}x; }}')
    for j, k in enumerate(kinds):
        for n in range(COUNT):
            if reads.get((n, j), R.random() < .4): sets.append(f'o[{n}].{k}{j}x = {FULL[k].replace("IT", it)};' if k != 'N' else f'o[{n}].N{j}x = new {it}(9) {{ Link = o[0] }};')
    if broken is not None: sets.append(f'o[{broken}].Link = null;')
    key = f'{it}.Link' if void is None else f'{it}.{kinds[void]}{void}x'; came = {'p': pa, 'q': qa, 'link': 'way', 'plink': 'way'}[lost] if void is None else None
    # What must not be named: an argument of the first method when a method on the way gave the null, and a link when the first one did.
    bad = [] if came is None else [r'argument [abc] of', r'variable [xy]\b'] if came == 'way' else [r'\.Link\b', f'argument [a{"c" if came == "b" else "b"}] of']
    locs = [f'argument {lost}'] if void is None and lost in ('p', 'q') else []
    if came in ('b', 'c'): locs += [f'argument {came} of'] + ['variable y'] * (came == 'b')
    held = {'p': ph, 'q': qh}.get(lost, []) if void is None else []
    if came in ('b', 'c'): held = held + [f'argument {came} of DumpMiner.CrashPrograms.Shapes.FuzzShapes.F{i}']
    line = f'        Null(nameof(F{i}), () => {{ {" ".join(sets)} F{i}({", ".join("null" if o is None else f"o[{o}]" for o in start)}, {steps or 0}); }}, Field("{key}").AsKey()),'
    code = f'    [MethodImpl(OnTheStack)]\n    private static string F{i}({it} a, {it} b, {it} c, int k)\n    {{\n        {text}\n    }}\n'
    fields = ' '.join(f'public {TYPE[k].replace("IT", it)} {k}{j}x;' for j, k in enumerate(kinds))
    faces = ' '.join(f'string Go{j}x(int n, {it} p, {it} q);' for j in range(m) if kind[j] == 'face')
    aux = f'''public interface {face} {{ {faces} }}
public class {it}(int n) : {face}
{{
    public int Id = n, Size = 3; public {it} Link; {fields}
    public int Plain() => Size;
    public string Shown => "s" + Size;
    {NOINL}public string Far() => "f" + Size;
    public virtual int Virtual() => Size;
    public override string ToString() => "i" + Size;
    {chr(10).join('    ' + x for x in methods).strip()}
}}
public {R.choice(["sealed ", ""])}class {jt}(int n) : {it}(n) {{ {" ".join(overrides)} }}
public static class {ext} {{ {" ".join(statics)} }}'''
    return line, code, aux, {'key': f'Field("{key}")', 'locals': locs, 'held': held, 'bad': bad, 'body': f'{text} // {" ".join(methods + overrides + statics)} // {" ".join(sets)} F(o{start}, {steps})', 'wrong': []}


rows, ms, ax, ks = [], [], [], {}
for i in range(N):
    want = R.random() < .4
    while (made := program(i, want)) is None: pass
    a, b, c, k = made; rows.append(a); ms.append(b); ax.append(c); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n' + '\n'.join(ax) + '\n')
json.dump(ks, open(keys, 'w'))
