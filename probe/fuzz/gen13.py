# gen13.py <seed> <count> <out> <keys>: how values come to the method that fails: many parameters of every kind, structs by value and by
# reference, arrays of several dimensions, and methods of structs, generic types, bases, constructors, getters, operators and recursion
import json, os, random, re, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
g = {'R': random.Random(seed * 6007)}
exec(src[src.index("NS='"):src.index('def safe(')], g)
M, INT, CALL, NEW, chain, R = g['M'], g['INT'], g['CALL'], g['NEW'], g['chain'], g['R']
INT = {**INT, 'Address': ['.GetHashCode()'], 'Country': ['.GetHashCode()']}
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")]
TYPES = '''public struct Small { public Customer A; public int N; }
public struct Large { public double D; public Customer A; public Order O; public long L; public Node C; public string T; }
public readonly struct View(Order o, Customer c) { public Order O => o; public Customer C => c; }
public sealed class Grid<T> { public T[,] Cells; public T this[int i, int j] => Cells[i, j]; }
'''
# kind of parameter: its type, a whole value, and its references: access, type, label, the value with that one null
def whole_of(kind, null=None):
    n = lambda a, x: 'null' if null == a else x
    return {
        'Small': f'new Small {{ A = {n(".A", "G.C()")}, N = 3 }}',
        'Large': f'new Large {{ D = 1.5, A = {n(".A", "G.C()")}, O = {n(".O", "G.O()")}, L = 7, C = {n(".C", "G.N()")}, T = {n(".T", chr(34) + "t" + chr(34))} }}',
        'View': f'new View({n(".O", "G.O()")}, {n(".C", "G.C()")})',
        'Customer[,]': f'new Customer[,] {{ {{ G.C(), G.C() }}, {{ {n("[k, 0]", "G.C()")}, G.C() }} }}',
        'Order[][]': f'new Order[][] {{ [G.O()], [{n("[k][0]", "G.O()")}, G.O()] }}',
        'Grid<Node>': f'new Grid<Node> {{ Cells = new Node[,] {{ {{ G.N(), G.N() }}, {{ {n("[k, 0]", "G.N()")}, G.N() }} }} }}',
    }[kind]


STRUCTS = {'Small': [('.A', 'Customer', 'Small.A')], 'Large': [('.A', 'Customer', 'Large.A'), ('.O', 'Order', 'Large.O'), ('.C', 'Node', 'Large.C'), ('.T', 'string', 'Large.T')],
           'View': [('.O', 'Order', 'View.o'), ('.C', 'Customer', 'View.c')], 'Customer[,]': [('[k, 0]', 'Customer', None)], 'Order[][]': [('[k][0]', 'Order', None)], 'Grid<Node>': [('[k, 0]', 'Node', None)]}
PLAIN = {'int': ['4', 'k + 2'], 'double': ['2.5'], 'long': ['9L'], 'decimal': ['1.5m'], 'bool': ['true'], 'string': ['"st"'], 'byte': ['(byte)3'], 'float': ['1.5f'], 'int?': ['6'], 'DateTime': ['new DateTime(2020, 1, 2)'], 'Guid': ['Guid.Empty']}
REFS = ['Node', 'Order', 'Customer', 'Node', 'Order', 'Customer', 'Address', 'Line']


def use(e, t):
    strs = [m[0] for m in M.get(t, []) if m[1] == 'string']
    return e + R.choice(INT[t] * 2 + strs * 2 + CALL.get(t, []))


def nullify(o, path):
    s = []
    for j, (t, m) in enumerate(path):
        if j == len(path) - 1: s.append(m[3].format(o=o, v='null') + ';')
        else: s.append(f'var v{j} = {NEW[m[1]]}; ' + m[3].format(o=o, v=f'v{j}') + ';'); o = f'v{j}'
    return s


def program(i):
    n = R.randint(3, 10); ps = []
    for j in range(n):
        x = R.random()
        ps.append(R.choice(REFS) if x < .5 else R.choice(list(STRUCTS)) if x < .75 else R.choice(list(PLAIN)))
    f = R.randrange(n); ps[f] = R.choice(REFS + REFS + list(STRUCTS))
    names = R.sample(['one', 'two', 'red', 'blue', 'left', 'right', 'near', 'far', 'top', 'low', 'big', 'odd'], n)
    host = R.choice(['static'] * 3 + ['class', 'struct', 'generic', 'virtual', 'interface', 'ctor', 'getter', 'recursion', 'recursion', 'operator', 'index'])
    setup, locs, values = [], [], []
    for j, t in enumerate(ps):
        if t in STRUCTS: values.append(whole_of(t))
        elif t in PLAIN: values.append(R.choice(PLAIN[t]).replace('k', '1'))
        else: setup.append(f'var r{j} = {NEW[t]};'); values.append(f'r{j}')
    t = ps[f]
    if t in STRUCTS:
        a, end, label = R.choice(STRUCTS[t]); values[f] = whole_of(t, a); e = names[f] + a; key = f'Field("{label}")' if label else 'Element("Grid.Cells[1]")'
        if not label: locs.append('element ')
        else: locs.append(f'argument {label[-1]} of')
        first = a
    elif R.random() < .25 and t in ('Node', 'Customer', 'Order', 'Address'):
        holder, member = {'Node': ('Node', 'Prop'), 'Customer': ('Order', 'Customer'), 'Order': ('Node', 'Ord'), 'Address': ('Customer', 'Home')}[t]
        setup.append(f'var z = {NEW[holder]}; z.{member} = null;'); values[f] = f'z.{member}'; key = f'Field("{holder}.{member}")'; e, end, first = names[f], t, ''
        locs += [f'argument {names[f]} of', f'captured {names[f]}']
    else:
        path = chain(t, R.randint(1, 3)); setup += nullify(f'r{f}', path); m = path[-1][1]; key, end = m[2], m[1]; e = names[f] + ''.join(x[0] for _, x in path); first = path[0][1][0]
    fields = host in ('getter',)
    wrong = []

    def rest():
        j = R.randrange(n); t = ps[j]; q = names[j]
        if t in PLAIN: return q
        if t in STRUCTS:
            a, x, _ = R.choice(STRUCTS[t])
            if j == f and a == first: return 'k'
            q += a; t = x
        elif j == f and not first: return 'k'
        way = chain(t, R.randint(0, 2)) if t in M else []
        if j == f and way and way[0][1][0] == first: way = []
        o = q + ''.join(m[0] for _, m in way); t = way[-1][1][1] if way else t
        if o != names[j]: wrong.append(o)
        return use(o, t)

    b, z = [rest() for _ in range(R.randint(0, 2))], [rest() for _ in range(R.randint(0, 3))]
    body = ' + "" + '.join(['""'] + b + [use(e, end)] + z)
    st = R.choice([f'return {body};', f'return {body};', f'if (k > 90) {{ return "l"; }} return {body};', f'G.Use("" + {rest()}, k); return {body};', f'string u = ""; for (int i = 0; i < 2; i++) {{ u += {body}; }} return u;'])
    way = {q: R.choice(['', '', '', 'in ', 'ref ']) if t in ('Large', 'Small', 'View', 'Customer', 'Node') and host in ('static', 'class', 'struct', 'generic', 'virtual', 'interface') else '' for q, t in zip(names, ps)}
    order = R.randint(0, n)
    sig = [f'{way[q]}{t} {q}' for q, t in zip(names, ps)]; sig.insert(order, 'int k')
    args = []
    for j, (q, v) in enumerate(zip(names, values)):
        if way[q] == 'ref ': setup.append(f'{ps[j]} y{j} = {v};'); args.append(f'ref y{j}')
        else: args.append(v)
    args.insert(order, '1'); sig, args = ', '.join(sig), ', '.join(args)
    no = R.choice(['    [MethodImpl(MethodImplOptions.NoInlining)]\n', ''])
    X = f'X{i}'
    if host == 'static': run, decl = f'{X}.Go({args});', f'public static class {X}\n{{\n{no}    public static string Go({sig})\n    {{\n        {st}\n    }}\n}}\n'
    elif host == 'class': run, decl = f'new {X}().Go({args});', f'public sealed class {X}\n{{\n    public int Depth = 2;\n{no}    public string Go({sig})\n    {{\n        {st.replace("return ", "return Depth + ", 1)}\n    }}\n}}\n'
    elif host == 'struct': run, decl = f'var x = new {X} {{ Depth = 2 }}; x.Go({args});', f'public struct {X}\n{{\n    public int Depth;\n{no}    public string Go({sig})\n    {{\n        {st.replace("return ", "return Depth + ", 1)}\n    }}\n}}\n'
    elif host == 'generic': arg = R.choice(['Customer', 'int', 'string', 'Small']); run, decl = f'new {X}<{arg}>().Go({args});', f'public sealed class {X}<T>\n{{\n    public T Kept;\n{no}    public string Go({sig})\n    {{\n        {st.replace("return ", "return typeof(T).Name + ", 1)}\n    }}\n}}\n'
    elif host == 'virtual': run, decl = f'{X} x = new {X}B(); x.Go({args});', f'public abstract class {X} {{ public abstract string Go({sig}); }}\npublic sealed class {X}B : {X}\n{{\n    public override string Go({sig})\n    {{\n        {st}\n    }}\n}}\n'
    elif host == 'interface': run, decl = f'{X} x = new {X}B(); x.Go({args});', f'public interface {X}\n{{\n    string Go({sig})\n    {{\n        {st}\n    }}\n}}\npublic sealed class {X}B : {X}\n{{\n}}\n'
    elif host == 'ctor': run, decl = f'new {X}({args});', f'public sealed class {X}\n{{\n    public string Text;\n    public {X}({sig})\n    {{\n        Text = Of();\n        string Of() {{ {st} }}\n    }}\n}}\n' if R.random() < .3 else f'public sealed class {X}\n{{\n    public string Text;\n    public {X}({sig}) => Text = {body};\n}}\n'
    elif host == 'getter':
        up = lambda s: re.sub(r'\b(' + '|'.join(names) + r')\b(?!")', lambda m: m.group(1).capitalize(), s)
        kept = ' '.join(f'public {t} {q.capitalize()};' for q, t in zip(names, ps)); given = ', '.join(f'{q.capitalize()} = {v}' for q, v in zip(names, values))
        wrong = [up(w) for w in wrong]; locs += [f'{X}.{names[f].capitalize()}']
        run, decl = f'G.Use(new {X} {{ {given} }}.Text, 1);', f'public sealed class {X}\n{{\n    public int k = 1; {kept}\n    public string Text\n    {{\n        get\n        {{\n            {up(st)}\n        }}\n    }}\n}}\n'
    elif host == 'recursion':
        again = ', '.join(('k - 1' if s.endswith(' k') else re.sub(r'^\S*? ?(\w+)$', r'\1', s.split(' ')[-1])) for s in sig.split(', ') if s) if ',' not in ''.join(ps) else None
        if again is None: run, decl = f'{X}.Go({args});', f'public static class {X}\n{{\n    public static string Go({sig})\n    {{\n        {st}\n    }}\n}}\n'
        else: run, decl = f'{X}.Go({re.sub(r"(^|, )1(?=,|$)", r"@", args, count=0) if False else args});', f'public static class {X}\n{{\n    static int s_deep;\n{no}    public static string Go({sig})\n    {{\n        if (s_deep++ % 4 != 3) {{ return "" + s_deep + Go({again.replace("k - 1", "k")}); }}\n        {st}\n    }}\n}}\n'
    elif host == 'operator':
        kept = ' '.join(f'public {t} {q};' for q, t in zip(names, ps)); given = ', '.join(f'{q} = {v}' for q, v in zip(names, values)); locs += [f'{X}.{names[f]}']
        at = lambda s: re.sub(r'(?<![\w.])(' + '|'.join(names) + r')\b(?!")', r'on.\1', s); wrong = [at(w) for w in wrong]
        run, decl = f'G.Use(new {X} {{ {given} }} + 1, 1);', f'public sealed class {X}\n{{\n    {kept}\n    public static string operator +({X} on, int k)\n    {{\n        {at(st)}\n    }}\n}}\n'
    else:
        run, decl = f'G.Use(new {X}()[{args}], 1);', f'public sealed class {X}\n{{\n    public string this[{sig}]\n    {{\n        get\n        {{\n            {st}\n        }}\n    }}\n}}\n'
    own = e if host != 'getter' else None
    row = f'        Null("F{i}", () => {{ {" ".join(setup)} {run} }}, {key}.AsKey()),'
    return row, decl, {'key': key, 'locals': locs, 'body': f'{host}: ({sig}) {st}', 'wrong': [w for w in wrong if w != own]}


rows, ms, ks = [], [], {}
for i in range(N):
    a, b, k = program(i); rows.append(a); ms.append(b); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n}\n\n' + '\n'.join(ms) + TYPES)
json.dump(ks, open(keys, 'w'))
