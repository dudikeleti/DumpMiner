# gen17.py <seed> <count> <out> <keys>: programs that change their state between reading an object and failing on it, or as a part of reading it:
# what the dump shows of a field, a variable, an index or a collection is then not what the failing code got. Each value has a member of
# its own, and the objects that the state holds afterwards often have a null there too
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")].replace('using System.Linq;', 'using System.Linq;\nusing System.Threading;', 1)
R = random.Random(seed * 17029)
NOINL = '[MethodImpl(MethodImplOptions.NoInlining)] '
COUNT = 6
USES = {'T': ['.Length', '.Trim()', '.Length.ToString()', '.ToUpperInvariant()', '[0]'], 'N': ['.Size', '.Plain()', '.Far()', '.Virtual()', '.Link.Size', '.ToString()', '.Shown'], 'V': ['.Length', '[0]']}
FULL = {'T': '"t"', 'N': 'new IT(9)', 'V': 'new int[3]'}
TYPE = {'T': 'string', 'N': 'IT', 'V': 'int[]'}


def program(i):
    it, st = f'It{i}', f'St{i}'
    row = [R.randrange(COUNT) for _ in range(16)]; few = R.sample(range(COUNT), R.randint(3, 4)); start = R.randint(0, 2)
    s = {'A': 0, 'B': 1, 'C': 2, 'V': R.randrange(COUNT), 'S': R.randrange(COUNT), 'p': R.randrange(COUNT), 'At': start, 'Q': R.sample(range(COUNT), COUNT), 'K': R.sample(range(COUNT), COUNT), 'L': R.sample(range(COUNT), COUNT)}
    first = {k: list(v) if isinstance(v, list) else v for k, v in s.items()}
    mode = R.choice(['plain'] * 8 + ['async', 'iterator']); count = R.randint(1, 4); void = R.randrange(count)
    pre, parts, members, reads, after, locs = [], [None] * count, [], {}, [], {}

    def change():
        """The program goes on: a statement, and what the state is then."""
        k = R.choice(['store', 'store', 'go', 'gofar', 'alias', 'static', 'param', 'index', 'struct', 'swap'])
        if k == 'store': a, b = R.sample('ABC', 2); s[a] = s[b]; return f's.{a} = s.{b};'
        if k == 'alias': a, b = R.sample('ABC', 2); s[a] = s[b]; return f'q.{a} = q.{b};'
        if k in ('go', 'gofar'): s['A'], s['B'], s['C'] = s['B'], s['C'], s['A']; return {'go': 's.Go();', 'gofar': 's.GoFar();'}[k]
        if k == 'static': s['S'] = s['B']; return f'{st}.S = s.B;'
        if k == 'param': s['p'] = (s['p'] + 1) % COUNT; return 'p = p.Link;'
        if k == 'index': s['At'] += 1; return R.choice(['s.At++;', 's.At += 1;'])
        if k == 'struct': s['V'] = (s['V'] + 1) % COUNT; return R.choice(['s.V.Go();', 's.V.A = s.V.A.Link;'])
        s['A'], s['B'] = s['B'], s['A']; return '(s.A, s.B) = (s.B, s.A);'

    def also(e, *all):
        """More of the same object, which has it: another member that is needed next to the one that can be null."""
        if R.random() > .4: return ''
        for o in all: reads[(o, 'E')] = True
        return R.choice([' + {}.E0x.Length', ' + {}.E0x.Trim()', ' + G.Pass({0}.E0x, {0}.E0x)', ' + {}.E0x.IndexOf("t")']).format(e)

    def held():
        """An object that the state holds now, by an expression that changes nothing."""
        k = R.choice(['A', 'A', 'B', 'C', 'V', 'S', 'p', 'Row', 'Shown', 'L'])
        return {'V': ('s.V.A', s['V']), 'S': (f'{st}.S', s['S']), 'p': ('p', s['p']), 'Row': ('s.Row[s.At]', row[s['At']]), 'Shown': ('s.Shown', s['A']), 'L': ('s.More[0]', s['L'][0])}.get(k) or (f's.{k}', s[k])

    def taken():
        """An object that the state gives and holds no more."""
        k = R.choice(['take', 'takefar', 'pick', 'pickfar', 'row', 'row', 'turn', 'exchange', 'struct', 'queue', 'stack', 'static', 'assign', 'shown'])
        if k in ('take', 'takefar', 'shown'): o = s['A']; s['A'], s['B'], s['C'] = s['B'], s['C'], o; return {'take': 's.Take()', 'takefar': 's.TakeFar()', 'shown': 's.Taken'}[k], o
        if k in ('pick', 'pickfar', 'row'): o = row[s['At']]; s['At'] += 1; return {'pick': 's.Pick()', 'pickfar': 's.PickFar()', 'row': 's.Row[s.At++]'}[k], o
        if k == 'turn': a, b = R.sample('ABC', 2); o = s[a]; s[a] = s[b]; return f'{st}.Turn(ref s.{a}, s.{b})', o
        if k == 'exchange': a, b = R.sample('ABC', 2); o = s[a]; s[a] = s[b]; return f'Interlocked.Exchange(ref s.{a}, s.{b})', o
        if k == 'struct': o = s['V']; s['V'] = (o + 1) % COUNT; return 's.V.Go()', o
        if k == 'queue' and len(s['Q']) > 1: return 's.Queue.Dequeue()', s['Q'].pop(0)
        if k == 'stack' and len(s['K']) > 1: return 's.Stack.Pop()', s['K'].pop()
        if k == 'static': o = s['S']; s['S'] = (o + 1) % COUNT; return f'{st}.Next()', o
        s['p'] = (s['p'] + 1) % COUNT; return '(p = p.Link)', s['p']

    def loop(j, m, use):
        """All objects of a collection, one after the other; the one with the null comes somewhere, and the ones after it can have it too."""
        order = few; bad = R.randrange(len(order)) if j == void else len(order)
        for n, o in enumerate(order):
            if n <= bad: reads[(o, j)] = n != bad
        x = f'"" + x.{m}{use}' + also('x', *order[:bad + 1]); k = R.choice(['select', 'select', 'list', 'where', 'any', 'foreach', 'foreachlist', 'for', 'each', 'while', 'given', 'chain'])
        a = NOINL if R.random() < .5 else ''
        def helper(params, body): members.append(f'{a}private static string S{i}_{j}({params}) {{ string t = ""; {body} return t; }}')
        if k == 'select': return f's.Few.Select({R.choice(["", "static "])}x => {x}).ToList()[^1]'
        if k == 'list': return f's.Many.Select(x => {x}).ToList().Count'
        if k == 'where': return f's.{R.choice(["Few", "Many"])}.Where(x => ({x}) != null).Count()'
        if k == 'any': return f's.{R.choice(["Few", "Many"])}.Any(x => ({x}) == null)'
        if k == 'chain': return f's.Few.Where(x => x.Size > 0).Select(x => {x}).Count(x => x != null)'
        if k == 'given': return f's.Each().Select(x => {x}).ToList()[^1]'
        if k == 'each': helper(f'{st} s', f'foreach ({it} x in s.Each()) {{ t += {x}; }}'); return f'S{i}_{j}(s)'
        if k == 'foreach': helper(f'{it}[] all', f'foreach ({it} x in all) {{ t += {x}; }}'); return f'S{i}_{j}(s.Few)'
        if k == 'foreachlist': helper(f'List<{it}> all', f'foreach ({it} x in all) {{ t += {x}; }}'); return f'S{i}_{j}(s.Many)'
        if k == 'for': helper(f'{it}[] all', f'for (int n = 0; n < all.Length; n++) {{ {it} x = all[n]; t += {x}; }}'); return f'S{i}_{j}(s.Few)'
        helper(f'{it}[] all', f'int n = 0; while (n < all.Length) {{ {it} x = all[n++]; t += {x}; }}'); return f'S{i}_{j}(s.Few)'

    kinds, late = [], []
    for j in range(count):
        kind = R.choice(['T', 'T', 'N', 'N', 'V']); m = f'{kind}{j}x'; use = R.choice(USES[kind]); kinds.append(kind)
        form = R.choice(['held', 'held', 'value', 'value', 'taken', 'taken', 'takenlocal', 'now', 'loop', 'closure', 'helper']); locs[j] = []
        if form in ('now', 'taken', 'loop', 'helper'): late.append((j, form, m, use)); continue
        on, o = taken() if form == 'takenlocal' or (form == 'closure' and R.random() < .3) else held()
        reads[(o, j)] = j != void
        if form == 'value':
            # The value itself is read before, and the field it was in gets another.
            pre.append(f'var m{j}x = {on}.{m};'); locs[j] = [f'm{j}x']; parts[j] = f'm{j}x{use}'
            if not on.startswith('s.Taken') and R.random() < .6: pre.append(f'{on}.{m} = {FULL[kind].replace("IT", it) if j == void else "null"};')
        elif form == 'closure':
            pre.append(f'var c{j}x = {on}; Func<string> d{j} = () => "" + c{j}x.{m}{use};'); parts[j] = f'd{j}()'
            if R.random() < .4:
                other, o2 = held(); reads.pop((o, j)); reads[(o2, j)] = j != void; pre.append(f'c{j}x = {other};')
        else: pre.append(f'var l{j}x = {on};'); parts[j] = f'l{j}x.{m}{use}' + also(f'l{j}x', o)
        for _ in range(R.choice([0, 1, 1, 2, 3])): pre.append(change())
    if mode == 'async': pre.insert(R.randint(0, len(pre)), 'await Task.Yield();')
    for j, form, m, use in late:
        if form == 'loop': parts[j] = loop(j, m, use); continue
        on, o = held() if form == 'now' else taken()
        if form == 'helper':
            # What a helper gets is read before the helper changes the state.
            c = R.choice(['s.At++;', 's.Go();', 's.A = s.B;', 's.GoFar();'])
            if c == 's.At++;': s['At'] += 1
            elif c == 's.A = s.B;': s['A'] = s['B']
            else: s['A'], s['B'], s['C'] = s['B'], s['C'], s['A']
            members.append(f'{NOINL if R.random() < .3 else ""}private static string S{i}_{j}({st} s, {it} x) {{ {c} return "" + x.{m}{use}{also("x", o)}; }}'); parts[j] = f'S{i}_{j}(s, {on})'
        else: parts[j] = f'{on}.{m}{use}'
        reads[(o, j)] = j != void

    # The parts whose objects are read as the statement runs come in the order that the state was followed in.
    order = sorted(range(count), key=lambda j: R.random()); spots = sorted(order.index(j) for j, *_ in late)
    for spot, (j, *_) in zip(spots, late): order[spot] = j
    used = [parts[j] for j in order]
    form = R.randrange(8)
    if form <= 3: text = 'return ' + ' + '.join(['""'] + used) + ';'
    elif form == 4: text = 'return $"{' + '} {'.join(f'({p})' for p in used) + '}";'
    elif form == 5: text = ' '.join(f'G.Use("" + {p}, k);' for p in used) + ' return G.Text;'
    elif form == 6: text = 'string s0 = ""; ' + ' '.join(f's0 += {p};' for p in used) + ' return s0;'
    else: text = 'var b = new System.Text.StringBuilder(); ' + ' '.join(f'b.Append({p});' for p in used) + ' return b.ToString();'
    if mode == 'iterator': text = text.replace('return ', 'yield return ')
    returns = {'plain': 'string', 'async': 'async Task<string>', 'iterator': 'IEnumerable<string>'}[mode]
    sets = [f'var o = new {it}[{COUNT}]; for (int n = 0; n < {COUNT}; n++) {{ o[n] = new {it}(n); }} for (int n = 0; n < {COUNT}; n++) {{ o[n].Link = o[(n + 1) % {COUNT}]; }}']
    for j, kind in enumerate(kinds):
        for n in range(COUNT):
            there = reads.get((n, j), R.random() < .4)
            if there: sets.append(f'o[{n}].{kind}{j}x = {FULL[kind].replace("IT", it)};' if kind != 'N' else f'o[{n}].N{j}x = new {it}(9) {{ Link = o[0] }};')
    for n in range(COUNT):
        if reads.get((n, 'E')) or R.random() < .4: sets.append(f'o[{n}].E0x = "e";')
    many = lambda all: ', '.join(f'o[{n}]' for n in all)
    sets.append(f'var s = new {st} {{ A = o[0], B = o[1], C = o[2], At = {start}, Row = [{many(row)}], Few = [{many(few)}], Many = [{many(few)}], More = [{many(first["L"])}], Queue = new([{many(first["Q"])}]), Stack = new([{many(first["K"])}]) }}; s.V.A = o[{first["V"]}]; {st}.S = o[{first["S"]}];')
    call = f'F{i}(s, s, 1, o[{first["p"]}])'
    run = {'plain': f'{call};', 'async': f'{call}.GetAwaiter().GetResult();', 'iterator': f'foreach (string e in {call}) {{ G.Text = e; }}'}[mode]
    key = f'{it}.{kinds[void]}{void}x'
    line = f'        Null(nameof(F{i}), () => {{ {" ".join(sets)} {run} }}, Field("{key}").AsKey()){" with { HeldAtThrow = true }" if mode == "async" else ""},'
    code = f'    [MethodImpl(OnTheStack)]\n    private static {returns} F{i}({st} s, {st} q, int k, {it} p)\n    {{\n        {" ".join(pre)} {text}\n    }}\n' + ''.join(f'    {m}\n' for m in members)
    fields = ' '.join(f'public {TYPE[k].replace("IT", it)} {k}{j}x;' for j, k in enumerate(kinds))
    aux = f'''public class {it}(int n)
{{
    public int Id = n, Size = 3; public {it} Link; public string E0x; {fields}
    public int Plain() => Size;
    public string Shown => "s" + Size;
    {NOINL}public string Far() => "f" + Size;
    public virtual int Virtual() => Size;
    public override string ToString() => "i" + Size;
}}
public struct Vs{i} {{ public {it} A; public {it} Go() {{ var o = A; A = A.Link; return o; }} }}
public sealed class {st}
{{
    public {it} A, B, C; public {it}[] Row, Few; public List<{it}> Many, More; public Queue<{it}> Queue; public Stack<{it}> Stack; public int At; public Vs{i} V; public static {it} S;
    public {it} Shown => A;
    public {it} Taken {{ get {{ var o = A; A = B; B = C; C = o; return o; }} }}
    public void Go() {{ var o = A; A = B; B = C; C = o; }}
    {NOINL}public void GoFar() => Go();
    public {it} Take() {{ var o = A; Go(); return o; }}
    {NOINL}public {it} TakeFar() => Take();
    public {it} Pick() => Row[At++];
    {NOINL}public {it} PickFar() => Row[At++];
    public IEnumerable<{it}> Each() {{ for (int n = 0; n < Few.Length; n++) {{ yield return Few[n]; }} }}
    public static {it} Turn(ref {it} to, {it} next) {{ var o = to; to = next; return o; }}
    public static {it} Next() {{ var o = S; S = S.Link; return o; }}
}}'''
    return line, code, aux, {'key': f'Field("{key}")', 'locals': locs[void], 'body': f'{mode}: {" ".join(pre)} {text} // {" ".join(members)} // {" ".join(sets)}', 'wrong': []}


rows, ms, ax, ks = [], [], [], {}
for i in range(N):
    a, b, c, k = program(i); rows.append(a); ms.append(b); ax.append(c); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n' + '\n'.join(ax) + '\n')
json.dump(ks, open(keys, 'w'))
