# gen10.py <seed> <count> <out> <keys>: statements in which more than one value is null: some that the code allows to be, then the
# one that throws, then some that it would have thrown for later
import json, os, random, re, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
ns = {}
exec(src[src.index("NS='"):src.index('def chain(')], ns)  # the model: members, how to use them, and how to make them
M, INT, CALL, NEW = ns['M'], ns['INT'], ns['CALL'], ns['NEW']
# Elsewhere these read a member that is always there; here it can be null.
INT = {**INT, 'Address': ['.GetHashCode()'], 'Country': ['.GetHashCode()']}
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")]
R = random.Random(seed)
HELP = '''    public static string Allow(string s) => s ?? "none";
    public static string Same(string s) => s;
    [MethodImpl(MethodImplOptions.NoInlining)] public static string Far(string s) => s ?? "none";
    public static int Some(object o) => o == null ? 0 : 1;
    [MethodImpl(MethodImplOptions.NoInlining)] public static bool Has(object o) => o is not null;
    public static string Need(string s) { ArgumentNullException.ThrowIfNull(s); return s; }
    public static T Must<T>(T o) where T : class => o ?? throw new ArgumentNullException(nameof(o));
    public static string Three(object o, object p, object q) => o + "" + p + q;
    public static int Len(string s) => s?.Length ?? -1;
'''
head = head.replace('    public static string Pass(', HELP + '    public static string Pass(', 1)
STR_BCL = [('string.Concat("p", {e}.Trim(), "s")', 0), ('int.Parse({e})', 1), ('new Uri({e})', 1), ('System.Text.Encoding.UTF8.GetBytes({e}).Length', 1), ('G.Dict.ContainsKey({e})', 1),
           ('"abc".Contains({e})', 1), ('"abc".IndexOf({e})', 1), ('{e}.Split(\' \').Length', 0), ('{e}.EndsWith("a")', 0), ('G.Need({e})', 1), ('G.Must({e})', 1)]


class Data:
    """What the parameters hold: objects made on the way to a null, and full ones everywhere else."""

    def __init__(self, params):
        self.made = {p: f'r{i}' for i, (p, _) in enumerate(params)}
        self.null = {}
        self.kept = set()
        self.setup = [f'var r{i} = {NEW[t]};' for i, (_, t) in enumerate(params)]

    def steps(self, path):
        at = path[0]
        for m in path[1]:
            at += m[0]
            yield at, m

    def is_null(self, path):
        """Whether the value is null (True), there (False), or behind a null (None)."""
        end = path[0] + ''.join(m[0] for m in path[1])
        for at, _ in self.steps(path):
            if at in self.null:
                return True if at == end else None
        return False

    def keep(self, path):
        """Whether the value is there, which it then stays."""
        if self.is_null(path) is not False:
            return False
        self.kept.update(at for at, _ in self.steps(path))
        return True

    def make_null(self, path, same=False):
        if self.is_null(path) is not False or not path[1] or any(at in self.kept for at, _ in list(self.steps(path))[-1:]):
            return False
        end = path[0] + ''.join(m[0] for m in path[1])
        if any(o == end or o.startswith(end + '.') for o in self.made) or (not same and any(m[2] == path[1][-1][2] for m in self.null.values())):
            return False
        holder = self.made[path[0]]
        steps = list(self.steps(path))
        for at, m in steps[:-1]:
            if at not in self.made:
                v = f'v{len(self.setup)}'
                self.setup += [f'var {v} = {NEW[m[1]]};', m[3].format(o=holder, v=v) + ';']
                self.made[at] = v
            holder = self.made[at]
        self.setup.append(steps[-1][1][3].format(o=holder, v='null') + ';')
        self.null[end] = steps[-1][1]
        return True


def text(path): return path[0] + ''.join(m[0] for m in path[1])


def pick(params, least, most, end=None):
    for _ in range(60):
        p, t = R.choice(params)
        path = []
        for _ in range(R.randint(least, most)):
            if t not in M:
                break
            m = R.choice(M[t]); path.append(m); t = m[1]
        if len(path) >= least and (end is None or (t == 'string') == (end == 'string')):
            return (p, path), t
    raise SystemExit('no path')


def allowed(e, t, data, params):
    """An expression that takes the value whether it is null or not, and gives an int, a string or a bool."""
    if t == 'string':
        return R.choice([e, f'({e} ?? "z")', f'{e}?.Length', f'string.IsNullOrEmpty({e})', f'G.Allow({e})', f'G.Far({e})', f'string.Concat({e}, "x")', f'({e} == null)', f'({e} == "q")',
                         f'string.Equals({e}, "s")', f'string.Join("-", {e}, "k")', f'$"<{{{e}}}>"', f'G.Same({e})', f'G.Len({e})', f'({e} is {{ Length: > 3 }})', f'G.Three({e}, "u", 1)'])
    ints, strs = INT[t], [m[0] for m in M[t] if m[1] == 'string']
    objs = [m[0] for m in M[t] if m[1] in M and '[' not in m[0] and '.' not in m[0][1:]]
    forms = [f'({e} == null)', f'({e} is null ? 1 : 2)', f'({e} is {{ }} ? "y" : "n")', f'G.Some({e})', f'G.Has({e})', f'ReferenceEquals({e}, null)', f'{e}?{R.choice(ints)}', f'G.Three({e} == null, 1, "v")']
    if strs:
        forms += [f'{e}?{R.choice(strs)}', f'({e}?{R.choice(strs)} ?? "w")', f'({e} == null ? "o" : {e}{R.choice(strs)})']
    if objs:
        forms.append(f'({e}?{R.choice(objs)} == null)')
    for _ in range(10):
        other, u = pick(params, 0, 2, 'object')
        if u == t and text(other) != e and strs and data.keep(other):
            forms += [f'({e} ?? {text(other)}){R.choice(ints)}'] * 3
            break
    return R.choice(forms)


def needed(e, t):
    """An expression that throws when the value is null, and whether it does so for an argument."""
    if t == 'string':
        if R.random() < .5:
            f, arg = R.choice(STR_BCL); return f.format(e=e), arg
        return e + R.choice(INT[t] + CALL[t]), 0
    strs = [m[0] for m in M[t] if m[1] == 'string']
    if R.random() < .12:
        return f'G.Must({e}){R.choice(INT[t])}', 1
    return e + R.choice(INT[t] + INT[t] + strs + strs + CALL[t]), 0


def method(i):
    types = ['Node', 'Order', 'Customer', R.choice(['Address', 'Line', 'Node', 'Customer'])]; R.shuffle(types)
    params = list(zip('abcd', types))
    while True:
        data = Data(params)
        fail, ft = pick(params, 1, 3)
        if data.make_null(fail):
            break
    key = fail[1][-1][2]
    # Of the nulls of the same member, only the expression tells which one was named.
    same, wrong = R.random() < .5, []

    holder = fail[1][-2][1] if len(fail[1]) > 1 else dict(params)[fail[0]]

    def other(null):
        twin = same and null and R.random() < .6
        for _ in range(80):
            path, t = pick(params, 0, 2) if twin else pick(params, 1, 3) if null else pick(params, 0, 3)
            if twin:
                if t != holder: continue
                path, t = (path[0], path[1] + [fail[1][-1]]), ft
            if path[1] and path[1][-1][2] == key and not (same and null):
                continue
            if null and data.make_null(path, same) or not null and data.keep(path):
                if null: wrong.append(text(path))
                return text(path), t
        return None

    use, arg = needed(text(fail), ft)
    before, after = [], []
    helper = 's' if use.startswith('G.Need(') else 'o' if use.startswith('G.Must(') else None
    for _ in range(R.randint(1, 3)):
        o = other(R.random() < .75)
        if o: before.append((allowed(*o, data, params), o))
    for _ in range(R.randint(0, 2)):
        null = R.random() < .7
        o = other(null)
        if o: after.append((needed(*o)[0], o))
    if R.random() < .5:
        o = other(False)
        if o: before.insert(R.randrange(len(before) + 1), (o[0] + R.choice(INT[o[1]]) if o[1] in INT else o[0], o))
    b, a = [x for x, _ in before], [x for x, _ in after]
    locs = [f'argument {helper}'] if helper else []
    form = R.randrange(9)
    body = ' + '.join(['""'] + b + [use] + a)
    if form <= 2:
        st = f'return {body};'
    elif form == 3:
        st = f'return G.Three({", ".join((b + [use] + a + ["1", "2"])[:3])}) + {" + ".join((b + [use] + a + ["1", "2"])[3:] or ["1"])};'
        if len(b) > 2: st = f'return {body};'
    elif form == 4:
        st = f'string t = {" + ".join(["k"] + [chr(34) * 2] + b)}; G.Use(t, k); return "" + {" + ".join([use] + a)};'
    elif form == 5:
        locs.append('variable x'); st = f'var x = {text(fail)}; string t = "" + {" + ".join(b)}; G.Use(t, k); return t + {" + ".join([use.replace(text(fail), "x", 1)] + a)} + (x == null);'
    elif form == 6 and before:
        e, (p, t) = before[0]
        if p in wrong: wrong.append('y')
        st = f'var y = {p}; string t = {" + ".join([chr(34) * 2] + b[1:] + [re.sub(r'(?<![\w."])' + re.escape(p) + r'(?![\w"])', 'y', e)])}; string u = "" + {" + ".join([use] + a)}; return t + u + (y == null);'
    elif form == 7:
        st = f'string t = "s"; for (int i = 0; i < 2; i++) {{ t += {body}; }} return t;'
    else:
        c = R.choice(b) if b else '1'
        st = f'if (("" + {c}).Length > 900 + k) {{ return "l"; }} return {body};'
    sig = ', '.join(f'{t} {p}' for p, t in params) + ', int k'
    run = ' '.join(data.setup) + f' F{i}(r0, r1, r2, r3, 1);'
    return (f'        {"NullArgument" if arg else "Null"}(nameof(F{i}), () => {{ {run} }}, {key}.AsKey()),',
            f'    [MethodImpl(OnTheStack)]\n    private static string F{i}({sig})\n    {{\n        {st}\n    }}\n', {'key': key, 'locals': locs, 'body': st, 'wrong': wrong})


rows, ms, ks = [], [], {}
for i in range(N):
    a, b, k = method(i); rows.append(a); ms.append(b); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n')
json.dump(ks, open(keys, 'w'))
