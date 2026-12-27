# gen11.py <seed> <count> <out> <keys>: values that are in no object of the heap: structs that methods return, and objects, arrays and
# delegates that nothing keeps, which the compiler may put on the stack
import json, os, random, re, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
ns = {}
exec(src[src.index("NS='"):src.index('def chain(')], ns)
M, INT, CALL, NEW = ns['M'], ns['INT'], ns['CALL'], ns['NEW']
INT = {**INT, 'Address': ['.GetHashCode()'], 'Country': ['.GetHashCode()']}
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")].replace('using System.Linq;', 'using System.Linq;\nusing System.Threading.Tasks;', 1)
R = random.Random(seed)
# struct: its declaration, and the references in it: path, type, label
S = {
    'S1': ('public struct S1 { public Customer A; }', [('.A', 'Customer', 'S1.A')]),
    'S2': ('public struct S2 { public Customer A; public int N; }', [('.A', 'Customer', 'S2.A')]),
    'S3': ('public struct S3 { public double D; public Customer A; }', [('.A', 'Customer', 'S3.A')]),
    'S4': ('public struct S4 { public Order O; public Customer A; }', [('.O', 'Order', 'S4.O'), ('.A', 'Customer', 'S4.A')]),
    'S5': ('public struct S5 { public Customer A; public Order O; public int N; }', [('.O', 'Order', 'S5.O'), ('.A', 'Customer', 'S5.A')]),
    'S6': ('public readonly record struct S6(Customer A, Order O);', [('.O', 'Order', 'S6.O'), ('.A', 'Customer', 'S6.A')]),
    'S7': ('public struct S7 { public int N; public S1 In; }', [('.In.A', 'Customer', 'S1.A')]),
    'S8': ('public struct S8 { public int N; public short M; public byte K; public string T; }', [('.T', 'string', 'S8.T')]),
    'S9': ('public struct S9 { public S1 In; public string T; }', [('.In.A', 'Customer', 'S1.A'), ('.T', 'string', 'S9.T')]),
}
KEPT = [f'f{s}' for s in S]


def full(s, null=None, inside=None):
    """An expression that makes a whole struct, one of its references null or replaced."""
    v = {'Customer': 'G.C()', 'Order': 'G.O()', 'string': '"abc"'}
    def of(path, t): return 'null' if path == null else inside[1] if inside and inside[0] == path else v[t]
    r = {p: of(p, t) for p, t, _ in S[s][1]}
    return {'S1': lambda: f'new S1 {{ A = {r[".A"]} }}', 'S2': lambda: f'new S2 {{ A = {r[".A"]}, N = 3 }}', 'S3': lambda: f'new S3 {{ D = 1.5, A = {r[".A"]} }}',
            'S4': lambda: f'new S4 {{ O = {r[".O"]}, A = {r[".A"]} }}', 'S5': lambda: f'new S5 {{ A = {r[".A"]}, O = {r[".O"]}, N = 2 }}', 'S6': lambda: f'new S6({r[".A"]}, {r[".O"]})',
            'S7': lambda: f'new S7 {{ N = 4, In = new S1 {{ A = {r[".In.A"]} }} }}', 'S8': lambda: f'new S8 {{ N = 1, M = 2, K = 3, T = {r[".T"]} }}',
            'S9': lambda: f'new S9 {{ In = new S1 {{ A = {r[".In.A"]} }}, T = {r[".T"]} }}'}[s]()


def members(s):
    return f'''    public {s} F{s}; public {s} P{s} {{ get; set; }} public List<{s}> L{s} {{ get; }} = []; public {s}[] R{s} = new {s}[2]; public Dictionary<string, {s}> D{s} = []; public Func<{s}> X{s}; public {s}? N{s} {{ get; set; }}
    public Task<{s}> T{s} {{ get; set; }} public Cell<{s}> C{s} {{ get; set; }} public IHub I{s} => this;
    [MethodImpl(MethodImplOptions.NoInlining)] public {s} Get{s}() => F{s};
    [MethodImpl(MethodImplOptions.NoInlining)] public {s} Pick{s}(int i) {{ if (i > 50) {{ return default; }} G.Total += i; return P{s}; }}
    public {s} Near{s}(int i) => i > 50 ? R{s}[0] : Get{s}();
    {s} IHub.Of{s}(int i) => L{s}[i];
    public void Put({s} v) {{ F{s} = v; P{s} = v; L{s}.Clear(); L{s}.Add(v); L{s}.Add(v); R{s}[0] = v; R{s}[1] = v; D{s}["a"] = v; X{s} = () => v; N{s} = v; T{s} = Task.FromResult(v); C{s} = new() {{ Held = v }}; }}
'''


def sources(s, h):
    return [f'{h}.P{s}'] * 4 + [f'{h}.Get{s}()'] * 3 + [f'{h}.F{s}', f'{h}.Pick{s}(k)', f'{h}.Pick{s}(k)', f'{h}.Near{s}(k)', f'{h}.L{s}[1]', f'{h}.L{s}[k]', f'{h}.R{s}[1]', f'{h}.R{s}[k]', f'{h}.D{s}["a"]', f'{h}.X{s}()',
            f'{h}.N{s}.Value', f'{h}.N{s}.GetValueOrDefault()', f'{h}.T{s}.Result', f'{h}.C{s}.Held', f'{h}.C{s}.Take()', f'Kept.{s}', f'{h}.I{s}.Of{s}(k)', f'((IHub){h}).Of{s}(0)',
            f'(k > 5 ? {h}.F{s} : {h}.Get{s}())', f'G.Pass({h}.P{s})', f'G.Far({h}.F{s})']


def uses(e, t, null=True):
    """An expression that needs the value."""
    strs = [m[0] for m in M.get(t, []) if m[1] == 'string']
    return e + R.choice(INT[t] * 2 + strs * 2 + CALL.get(t, []))


def deeper(t):
    """A member of the value that is null instead: access, type, label, how to make it null."""
    return R.choice([m for m in M[t] if '[' not in m[0]])


TYPES = '\n'.join(d for d, _ in S.values()) + '''
public sealed class Cell<T> { public T Held; public T Take() => Held; }
public interface IHub { ''' + ' '.join(f'{s} Of{s}(int i);' for s in S) + ''' }
public sealed class Wrap(Customer who, string note)
{
    public Customer Who => who; public string Note = note;
    public int Level() => who.Level; public string Show() => who.Name.Trim() + Note;
}
public sealed class Hub : IHub
{
    public Hub() { ''' + ' '.join(f'Put({full(s)});' for s in S) + ''' }
''' + ''.join(members(s) for s in S) + '}\n'
HELP = '''    public static T Pass<T>(T v) => v;
    [MethodImpl(MethodImplOptions.NoInlining)] public static T Far<T>(T v) => v;
    public static Customer Plain() => new(); public static string Text2(object o, object p) => o + "" + p;
'''
head = head.replace('    public static string Pass(', HELP + '    public static string Pass(', 1)


def rest(wrong, params):
    """A part of the statement that is whole."""
    if R.random() < .55:
        s = R.choice(list(S)); p, t, _ = R.choice(S[s][1]); e = R.choice(sources(s, R.choice('hj'))) + p
    else:
        p, t = R.choice([('a', 'Order'), ('b', 'Customer'), ('c', 'Node')]); e = p
        for _ in range(R.randint(1, 2)):
            if t not in M: break
            m = R.choice(M[t]); e += m[0]; t = m[1]
    wrong.append(e)
    return uses(e, t)


def struct_program(i):
    """A reference in a struct is null, or a member of what it refers to."""
    s = R.choice(list(S)); p, t, label = R.choice(S[s][1]); h = R.choice('hj'); q = 'r0' if h == 'h' else 'r1'
    source = R.choice(sources(s, h)); locs, helpers = [], []
    if t == 'string' or R.random() < .6:
        setup = [f'{q}.Put({full(s, null=p)});']; e, key = p, label
        end = t
    else:
        m = deeper(t); setup = [f'var v = {NEW[t]};', m[3].format(o='v', v='null') + ';', f'{q}.Put({full(s, inside=(p, "v"))});']
        e, key, end = p + m[0], re.search('"(.*)"', m[2]).group(1), m[1]
    form = R.randrange(8); pre, aux = '', ''
    if form <= 3:
        fail = source + e
    elif form == 4:
        pre = f'var s = {source}; '; fail = 's' + e
    elif form == 5:
        pre = f'var x = {source}{e}; '; fail = 'x'; locs.append('variable x')
    elif form == 6:
        aux = f'    private static string H{i}({R.choice(["", "in "])}{s} s) => "" + {uses("s" + e, end)};\n'
        if R.random() < .5: aux = '    [MethodImpl(MethodImplOptions.NoInlining)]\n' + aux
        return dict(use=f'H{i}({source})', key=key, setup=setup, pre='', aux=aux, locs=locs, fail='s' + e)
    else:
        pre = f'object s = {source}; '; fail = f'(({s})s){e}'
    return dict(use=uses(fail, end), key=key, setup=setup, pre=pre, aux=aux, locs=locs, fail=fail)


def stack_program(i):
    """An object that nothing keeps holds the null, or leads to it."""
    form = R.randrange(13); aux, pre, locs = '', '', []
    noname, nolevel = ['var v = G.C();', 'v.Name = null;', 'r2.Customer = v;'], ['r2.Customer = null;']
    if form == 0:
        setup = R.choice([['r2.Customer = null;'], noname]); return dict(use=uses('(a.Customer ?? new Customer()).Name', 'string'), key='Customer.Name', setup=setup, pre='', aux='', locs=[], fail='')
    if form == 1:
        return dict(use=uses('new Line { Note = a.Customer.Name, Count = k }.Note', 'string'), key='Line.Note', setup=noname, pre='', aux='', locs=['Customer.Name'], fail='')
    if form == 2:
        at = R.choice(['0', 'k - 1']); return dict(use=uses(f'new[] {{ a.Customer, b }}[{at}]', 'Customer'), key='Order.Customer', setup=nolevel, pre='', aux='', locs=['element '], fail='')
    if form == 3:
        at = R.choice(['0', 'k - 1']); return dict(use=uses(f'new[] {{ a.Customer, b }}[{at}].Name', 'string'), key='Customer.Name', setup=noname, pre='', aux='', locs=[], fail='')
    if form == 4:
        return dict(use='f(k)', key='Order.Customer', setup=nolevel, pre=f'var held = a.Customer; Func<int, string> f = z => z + "" + {uses("held", "Customer")}; ', aux='', locs=['captured held', 'held'], fail='')
    if form == 5:
        return dict(use=uses('p.Item1', 'Customer'), key='Order.Customer', setup=nolevel, pre='var p = (a.Customer, b); ', aux='', locs=['Item1'], fail='')
    if form == 6:
        c = R.choice(['k > 5 ? b : new Customer { Level = k }', 'new Customer { Level = k, Name = "z" }', 'k < 5 ? new Customer() : b']); return dict(use=uses('o.Home', 'Address'), key='Customer.Home', setup=[], pre=f'var o = {c}; ', aux='', locs=[], fail='')
    if form == 7:
        return dict(use=uses('n.Next', 'Node'), key='Node.Next', setup=['r4.Prop = null;'], pre='var n = new Node(); n.Next = c.Prop; n.Count = k; ', aux='', locs=['Node.Prop'], fail='')
    if form == 8:
        pre = f'string t = ""; foreach (var z in new[] {{ b, a.Customer }}) {{ t += {uses("z", "Customer")}; }} '
        return dict(use='t', key='Order.Customer', setup=nolevel, pre=pre, aux='', locs=['local z', 'variable z', 'element '], fail='')
    if form == 9:
        return dict(use=uses('G.Plain().' + R.choice(['Name']), 'string'), key='Customer.Name', setup=[], pre='', aux='', locs=[], fail='')
    if form == 10:
        return dict(use=R.choice(['new Wrap(a.Customer, "n").Level()', 'new Wrap(a.Customer, "n").Show()', uses('new Wrap(a.Customer, "n").Who', 'Customer')]), key='Wrap.who', setup=nolevel, pre='', aux='', locs=['Order.Customer', 'argument who'], fail='')
    if form == 11:
        return dict(use=uses('w.Note', 'string'), key='Wrap.Note', setup=noname, pre='var w = new Wrap(b, a.Customer.Name); ', aux='', locs=['Customer.Name', 'argument note'], fail='')
    return dict(use=uses('m[k][0]', 'Customer'), key='Order.Customer', setup=nolevel, pre='var m = new[] { new[] { b }, new[] { a.Customer } }; ', aux='', locs=['element '], fail='')


rows, ms, ks = [], [], {}
for i in range(N):
    d = (struct_program if R.random() < .65 else stack_program)(i); wrong = []

    def other():
        """A part that is whole: none that leads to the null of this program."""
        while True:
            seen = []; u = rest(seen, None)
            hub = 'j' if 'r1.Put(' in ' '.join(d['setup']) else 'h'
            struct = re.search(r'new (S\d)[ (]', ' '.join(x for x in d['setup'] if '.Put(' in x))
            if (struct and (f'{hub}.' in u or 'Kept' in u) and struct.group(1) in u) or (not struct and re.search(r'\ba\.Customer|\bc\.Prop', u)): continue
            wrong.extend(seen); return u

    b, a = [other() for _ in range(R.randint(0, 2))], [other() for _ in range(R.randint(0, 2))]
    wrong = [w for w in wrong if not d['fail'] or w != d['fail']]
    # What reads the same in two places can be the null in one of them.
    if not d['fail']: wrong = [w for w in wrong if not w.startswith('a.Customer')]
    wrong = [w for w in wrong if not (d['fail'] and w[:2] == d['fail'][:2]) and not (d['key'].split('.')[0] in w and w[0] != d['fail'][:1])]
    shape = R.randrange(5)
    body = ' + '.join(['""'] + b + [d['use']] + a)
    if shape <= 1: st = f'{d["pre"]}return {body};'
    elif shape == 2: st = f'{d["pre"]}string u = {" + ".join([chr(34) * 2] + b)}; G.Use(u, k); return "" + {" + ".join([d["use"]] + a)};'
    elif shape == 3: st = f'string u = "s"; for (int i = 0; i < 2; i++) {{ {d["pre"]}u += {body}; }} return u;'
    else: st = f'if (k > 90) {{ return "l"; }} {d["pre"]}return G.Text2({d["use"]}, {" + ".join([chr(34) * 2] + b + a)});'
    run = ' '.join(['var r0 = new Hub(); var r1 = new Hub(); var r2 = G.O(); var r3 = G.C(); var r4 = G.N();'] + d['setup']) + f' F{i}(r0, r1, r2, r3, r4, 1);'
    # A static that only this program sets: one that all share has the value of the last.
    if kept := sorted(set(re.findall(r'Kept\.(S\d)', st + d['aux']))):
        null_in = 'r1' if 'r1.Put(' in ' '.join(d['setup']) else 'r0'
        d['aux'] += f'    private static class Kept{i} {{ ' + ' '.join(f'public static {s} {s} {{ get; set; }}' for s in kept) + ' }\n'
        run = run.replace(f' F{i}(', ' ' + ' '.join(f'Kept{i}.{s} = {null_in}.F{s};' for s in kept) + f' F{i}(')
        st, d['aux'], wrong = st.replace('Kept.', f'Kept{i}.'), d['aux'].replace('Kept.', f'Kept{i}.'), [w.replace('Kept.', f'Kept{i}.') for w in wrong]
    key = f'Field("{d["key"]}")'
    rows.append(f'        Null(nameof(F{i}), () => {{ {run} }}, {key}.AsKey()),')
    ms.append(d['aux'] + f'    [MethodImpl(OnTheStack)]\n    private static string F{i}(Hub h, Hub j, Order a, Customer b, Node c, int k)\n    {{\n        {st}\n    }}\n')
    ks[f'F{i}'] = {'key': key, 'locals': d['locs'], 'body': d['aux'] + st, 'wrong': wrong}
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n' + TYPES)
json.dump(ks, open(keys, 'w'))
