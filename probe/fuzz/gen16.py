# gen16.py <seed> <count> <out> <keys>: calls of one method, one on what another returned, side by side, or within helpers and lambdas whose code
# the compiler can put into the statement. Only what each call passes, or the object it is on, tells which one returned the null
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")]
R = random.Random(seed * 16033)
NOINL = '[MethodImpl(MethodImplOptions.NoInlining)] '
ENDS = ['.Text', '.Text.Length', '.Size', '.Plain()', '.Far()', '.Virtual()', '.ToString()', '.Text.Trim()']
SIGNATURES = ['int', 'int', 'int', 'string', 'string', 'intstring', 'stringint', 'generic', 'params', 'two', 'item']


class Method:
    """A method of the class that gives an object of the class, or null for the one value that the program gave the object."""

    def __init__(self, name, step, j):
        self.name, self.step = name, step
        self.kind = R.choice(['call'] * 6 + ['static', 'extension', 'index', 'virtual', 'far', 'explicit'])
        self.sig = R.choice(SIGNATURES) if self.kind not in ('index',) else R.choice(['int', 'string', 'intstring'])
        self.far = R.random() < .6

    def declare(self):
        """The method in the class, and in a class next to it."""
        s, n = self.step, self.name
        params, test = {'int': ('int n', 'n'), 'string': ('string n', 'int.Parse(n)'), 'intstring': ('int n, string t', 'n'), 'stringint': ('string t, int n', 'n'), 'generic': ('T n', '(n is int m ? m : -1)'),
                        'params': ('int n, int more = 3', 'n'), 'two': ('int n, int more', 'n'), 'item': ('object n', '(n is int m ? m : -1)')}[self.sig]
        g = '<T>' if self.sig == 'generic' else ''
        made = R.choice(['this', f'new {s}(Bad) {{ Other = Other }}', 'Other', 'this'])
        of = {'this': 's', 'Other': 's.Other'}.get(made, f'new {s}(s.Bad) {{ Other = s.Other }}')
        a = NOINL if self.far else ''
        if self.kind == 'index': return f'{a and "public "}{"" if a else "public "}{s} this[{params}] {{ {a}get => {test} == Bad ? null : {made}; }}', ''
        if self.kind == 'static': return f'{a}public static {s} {n}{g}({s} s, {params}) => {test} == s.Bad ? null : {of};', ''
        if self.kind == 'extension': return '', f'public static class E{s}{n} {{ {a}public static {s} {n}{g}(this {s} s, {params}) => {test} == s.Bad ? null : {of}; }}'
        v = 'virtual ' if self.kind == 'virtual' else ''
        if self.kind == 'far': return f'{a}public {s} {n}{g}({params}) => {n}In{g}({", ".join(p.split("=")[0].split()[-1] for p in params.split(", "))}); private {s} {n}In{g}({params}) => {test} == Bad ? null : {made};', ''
        return f'{a}public {v}{s} {n}{g}({params}) => {test} == Bad ? null : {made};', ''

    def call(self, on, token, literal):
        """The call on an object; the token is a number, or the name of a variable that holds it."""
        t = f'"{token}"' if literal and self.sig in ('string',) else token
        a = {'intstring': f'{t}, "u"', 'stringint': f'"u", {t}', 'two': f'{t}, {R.randint(1, 3)}'}.get(self.sig, t)
        if self.kind == 'index': return f'{on}[{a}]'
        if self.kind == 'static': return f'{self.step}.{self.name}({on}, {a})'
        return f'{on}.{self.name}({a})'

    @property
    def type(self): return 'string' if self.sig == 'string' else 'int'


def program(i):
    step, host = f'Step{i}', f'Host{i}'
    methods = [Method(n, step, j) for j, n in enumerate(R.sample(['Or', 'And', 'Find', 'Next'], R.choice([1, 1, 2])))]
    if sum(m.kind == 'index' for m in methods) > 1: methods = methods[:1]
    objects = ['h.A', 'h.A', 'h.B', 'h.Shown', 'p', 'G16.' + step] if R.random() < .5 else ['h.A']
    count = R.randint(1, 4); parts, pre, members, hosted, calls = [], [], [], [], []
    params, args = [f'{step} p'], ['o']
    number = 100

    def token():
        nonlocal number
        number += R.randint(1, 9); return number

    def chain(on, length, j, named):
        """Calls one on the other; each passes a number of its own, or a variable that holds it."""
        for c in range(length):
            m = R.choice(methods); t = token(); said = [str(t)]
            if named and R.random() < .3:
                # The caller of a helper passes the number.
                name = f'n{t}x'; said.append(name); given.append((name, m.type, f'"{t}"' if m.type == 'string' else str(t))); on = m.call(on, name, False)
            else: on = m.call(on, str(t), True)
            calls.append((m, said, t))
        return on

    for j in range(count):
        kind = R.choice(['plain'] * 5 + ['local', 'static', 'static', 'static', 'instance', 'function', 'lambda', 'given', 'property', 'variable'])
        on, length, end = R.choice(objects), R.choice([1, 1, 2, 2, 3, 4]), R.choice(ENDS); given = []
        first = len(calls); a = NOINL if R.random() < .15 else ''
        if kind == 'plain': parts.append(chain(on, length, j, False) + end)
        elif kind == 'variable':
            text = chain(on, length, j, True); pre += [f'{t} {n} = G.Total < 0 ? default : {v};' for n, t, v in given]; parts.append(text + end)
        elif kind == 'local':
            pre.append(f'var l{j}x = {chain(on, length, j, False)};'); calls[-1][1].append(f'l{j}x'); parts.append(f'l{j}x{end}')
            if R.random() < .4: more = R.randint(1, 2); parts.append(chain(f'l{j}x', more, j, False) + R.choice(ENDS))
        elif kind in ('static', 'function', 'instance', 'given'):
            text = chain('s', length, j, True); ps = ''.join(f', {t} {n}' for n, t, _ in given); vs = ''.join(f', {v}' for _, _, v in given); body = f'"" + {text}{end}'
            if kind == 'static': members.append(f'{a}private static string S{i}_{j}({step} s{ps}) => {body};'); parts.append(f'S{i}_{j}({on}{vs})')
            elif kind == 'function': pre.append(f'static string L{j}({step} s{ps}) => {body};'); parts.append(f'L{j}({on}{vs})')
            elif kind == 'instance': hosted.append(f'{a}public string M{j}({step} s{ps}) => {body};'); parts.append(f'h.M{j}({on}{vs})')
            else: types = ', '.join([step] + [t for _, t, _ in given]); pre.append(f'Func<{types}, string> d{j} = static (s{"".join(", " + n for n, _, _ in given)}) => {body};'); parts.append(f'd{j}({on}{vs})')
        elif kind == 'lambda': pre.append(f'Func<string> d{j} = () => "" + {chain(on, length, j, False)}{end};'); parts.append(f'd{j}()')
        else:
            text = chain(R.choice(['A', 'B']), length, j, False); hosted.append(f'public string W{j} => "" + {text}{end};'); parts.append(f'h.W{j}')
    void = R.randrange(len(calls)); method, said, bad = calls[void]
    form = R.randrange(8); mode = R.choice(['plain'] * 8 + ['async', 'iterator'])
    if form <= 3: st = 'return ' + ' + '.join(['""'] + parts) + ';'
    elif form == 4: st = 'return $"{' + '} {'.join(f'({p})' for p in parts) + '}";'
    elif form == 5: st = ' '.join(f'G.Use("" + {p}, k);' for p in parts) + ' return G.Text;'
    elif form == 6: st = 'string s0 = ""; ' + ' '.join(f's0 += {p};' for p in parts) + ' return s0;'
    else: st = 'var b = new System.Text.StringBuilder(); ' + ' '.join(f'b.Append({p});' for p in parts) + ' return b.ToString();'
    if R.random() < .3: st = 'if (k > 90) { return "l"; } ' + st
    if mode == 'iterator': st = st.replace('return ', 'yield return ') if 'if' not in st else st; mode = mode if 'yield' in st else 'plain'
    if mode == 'async': pre.insert(R.randint(0, len(pre)), 'await Task.Yield();')
    returns = {'plain': 'string', 'async': 'async Task<string>', 'iterator': 'IEnumerable<string>'}[mode]
    inside, beside = zip(*(m.declare() for m in methods))
    aux = [f'''public class {step}(int bad)
{{
    public int Bad = bad, Size = 3; public string Text = "t"; public {step} Other;
    public int Plain() => Size;
    {NOINL}public string Far() => "f" + Size;
    public virtual int Virtual() => Size;
    public override string ToString() => "i" + Size;
    {" ".join(inside)}
}}''', *(b for b in beside if b), f'public sealed class {host} {{ public {step} A, B; public {step} Shown => B; {" ".join(hosted)} }}', f'public static partial class G16 {{ public static {step} {step}; }}']
    sets = f'var o = new {step}({bad}); o.Other = new {step}({bad}) {{ Other = o }}; G16.{step} = o; var r = new {host} {{ A = o, B = new {step}({bad}) {{ Other = o }} }};'
    call = f'F{i}(r, 1, {", ".join(args)})'
    run = {'plain': f'{call};', 'async': f'{call}.GetAwaiter().GetResult();', 'iterator': f'foreach (string e in {call}) {{ G.Text = e; }}'}[mode]
    name = {'index': f'{step}.get_Item', 'extension': f'E{step}{method.name}.{method.name}'}.get(method.kind, f'{step}.{method.name}')
    row = f'        Null(nameof(F{i}), () => {{ {sets} {run} }}, Return("{name}").AsKey()){" with { HeldAtThrow = true }" if mode == "async" else ""},'
    code = f'    [MethodImpl(OnTheStack)]\n    private static {returns} F{i}({host} h, int k, {", ".join(params)})\n    {{\n        {" ".join(pre)} {st}\n    }}\n' + ''.join(f'    {m}\n' for m in members)
    return row, code, '\n'.join(aux), {'key': f'Return("{name}")', 'locals': [t for t in said if t[0] in 'ln'] + ([f'{step}.{method.name}In'] if method.kind == 'far' else []), 'last': said, 'body': f'{mode}: {" ".join(pre)} {st} // {" ".join(hosted)} {" ".join(members)} {" ".join(inside)}', 'wrong': [], 'helpers': True}


rows, ms, ax, ks = [], [], [], {}
for i in range(N):
    a, b, c, k = program(i); rows.append(a); ms.append(b); ax.append(c); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n' + '\n'.join(ax) + '\n')
json.dump(ks, open(keys, 'w'))
