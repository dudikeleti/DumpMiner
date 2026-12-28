# gen15.py <seed> <count> <out> <keys>: values that a method uses which the statement only calls: by a class or an interface, a delegate, a local
# function or a helper, whose code the compiler can put into the statement, next to values that the statement uses in the same way itself
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")]
R = random.Random(seed * 15013)
# What a use of a value of each type looks like; an Item's methods are of its own class, a string's of .NET.
USES = {'string': ['.Trim()', '.Length', '.Substring(1)', '.ToUpperInvariant()', '.Replace("a", "b")', '[0]', '.ToString()'],
        'int[]': ['[0]', '.Length', '[k]', '.GetLength(0)'], 'Item': ['.Size', '.Plain()', '.Far()', '.Text.Length', '.Next()', '.Virtual()', '.ToString()', '.Shown']}
THERE = {'string': '"abc"', 'int[]': 'new[] { 1, 2 }', 'Item': 'new Item()'}
KINDS = ['class'] * 4 + ['interface'] * 4 + ['explicit', 'generic', 'delegate', 'delegate', 'given', 'given', 'local', 'local', 'lambda', 'static', 'static', 'extension', 'property', 'constrained', 'struct', 'second', 'second', 'method']


def program(i):
    """Parts of a statement, each with a value of its own; one of the values is null."""
    count = R.randint(2, 5); types = R.choices(['string', 'Item', 'int[]'], [5, 4, 1], k=R.randint(1, 2))
    uses = {t: R.sample(USES[t], R.randint(1, 2)) for t in types}
    fields, setup, declared, params, args, members, pre, parts, aux = [], [], [], [], [], [], [], [], []
    void = R.randrange(count); tokens = []
    host = f'Host{i}'; members_of = {'Own': [], 'Two': []}; faces = []
    hidden = R.random() < .7

    def value(j, t):
        """A field of the holder, by its name, with what the program sets it to."""
        setup.append((f'f{j}x', t, 'null' if j == void else THERE[t]))

    for j in range(count):
        t = R.choice(types); u = R.choice(uses[t]); value(j, t); u2 = R.choice(uses[t])
        fields.append(f'public {t} f{j}x;')
        direct = f'h.f{j}x'
        kind = R.choice(KINDS) if (j == void and hidden) or (j != void and R.random() < .35) else 'direct'
        said = [f'f{j}x']
        way = R.randrange(3) if kind != 'direct' else 0
        body = f'"" + %s{u}' if R.random() < .5 else (f'%s{u} + ""' if u not in ('[0]', '[k]') or t != 'string' else f'"" + %s{u}')
        if kind == 'direct':
            form = R.randrange(6)
            if form == 0: pre.append(f'var l{j}x = {direct};'); said.append(f'l{j}x'); parts.append(f'l{j}x{u}')
            elif form == 1: fields.append(f'public {t} P{j}x => f{j}x;'); said.append(f'P{j}x'); parts.append(f'h.P{j}x{u}')
            elif form == 2: fields.append(f'{R.choice(["", "[MethodImpl(MethodImplOptions.NoInlining)] "])}public {t} R{j}x(int k) => k > 90 ? {THERE[t]} : f{j}x;'); said.append(f'R{j}x'); parts.append(f'h.R{j}x(k){u}')
            else: parts.append(direct + u)
        elif kind in ('class', 'interface', 'explicit', 'generic', 'constrained'):
            # The value is the called object's own, or the statement passes it.
            passes = R.random() < .4; given = f', {t} a{j}x' if passes else ''; arg = f', {direct}' if passes else ''
            inner = f'a{j}x' if passes else f'f{j}x'
            if passes: said.append(f'a{j}x')
            else: members_of['Own'].append(f'public {t} f{j}x;'); setup[-1] = ('o.' + setup[-1][0],) + setup[-1][1:]; fields.pop()
            code = f'public %sstring H{j}x(int k{given}) => {body % inner};'; other = f'public %sstring H{j}x(int k{given}) => "" + k;'
            if kind == 'class':
                members_of['Base'] = members_of.get('Base', []) + [f'public abstract string H{j}x(int k{given});']
                members_of['Own'].append(code % 'override '); members_of['Two'].append(other % 'override '); parts.append(f'h.Own.H{j}x(k{arg})')
            else:
                face = f'IFace{i}_{j}' + ('<T>' if kind == 'generic' else ''); of = face.replace('<T>', '<Item>')
                aux.append(f'public interface {face} {{ string H{j}x(int k{given}); }}'); faces.append(of)
                if kind == 'explicit':
                    members_of['Own'].append(f'string {of}.H{j}x(int k{given}) => {body % inner};'); members_of['Two'].append(f'string {of}.H{j}x(int k{given}) => "" + k;')
                else: members_of['Own'].append(code % ''); members_of['Two'].append(other % '')
                if kind == 'constrained':
                    members.append(f'private static string C{i}_{j}<T>(T c{j}, int k{given}) where T : {of} => c{j}.H{j}x(k{", a%dx" % j if passes else ""});'); parts.append(f'C{i}_{j}({R.choice(["(%s)h.Own" % of, "(Own%d)h.Own" % i])}, k{arg})')
                else: parts.append(f'(({of})h.Own).H{j}x(k{arg})')
        elif kind == 'delegate':
            said.append(f'a{j}x'); lam = R.choice([f'static (a{j}x, k) => {body % f"a{j}x"}'])
            fields.append(f'public Func<{t}, int, string> D{j}x = {lam};'); parts.append(f'h.D{j}x({direct}, k)')
        elif kind == 'given':
            if way == 0: params.append(f'Func<int, string> d{j}'); args.append(f'k => {body % f"r.f{j}x"}'); parts.append(f'd{j}(k)')
            else: said.append(f'a{j}x'); params.append(f'Func<{t}, int, string> d{j}'); args.append(f'static (a{j}x, k) => {body % f"a{j}x"}'); parts.append(f'd{j}({direct}, k)')
        elif kind == 'local':
            if way == 0: said.append(f'a{j}x'); pre.append(f'static string L{j}({t} a{j}x, int k) => {body % f"a{j}x"};'); parts.append(f'L{j}({direct}, k)')
            elif way == 1: said.append(f'l{j}x'); pre.append(f'var l{j}x = {direct}; string L{j}() => {body % f"l{j}x"};'); parts.append(f'L{j}()')
            else: pre.append(f'string L{j}() => {body % direct};'); parts.append(f'L{j}()')
        elif kind == 'lambda':
            if way == 0: said.append(f'l{j}x'); pre.append(f'var l{j}x = {direct}; Func<string> d{j} = () => {body % f"l{j}x"};')
            else: pre.append(f'Func<string> d{j} = () => {body % direct};')
            parts.append(f'd{j}()')
        elif kind in ('static', 'extension'):
            said.append(f'a{j}x')
            if kind == 'static': members.append(f'private static string S{i}_{j}({t} a{j}x, int k) => {body % f"a{j}x"};'); parts.append(f'S{i}_{j}({direct}, k)')
            else: aux.append(f'public static class Ext{i}_{j} {{ public static string E{i}_{j}(this {t} a{j}x, int k) => {body % f"a{j}x"}; }}'); parts.append(f'{direct}.E{i}_{j}(k)')
        elif kind == 'property': fields.append(f'public string W{j}x {{ get {{ int k = 1; return {body % f"f{j}x"}; }} }}'); parts.append(f'h.W{j}x')
        elif kind == 'struct':
            said.append(f'a{j}x'); aux.append(f'public readonly struct Val{i}_{j}({t} a{j}x) {{ public string H(int k) => {body % f"a{j}x"}; }}'); parts.append(f'new Val{i}_{j}({direct}).H(k)')
        elif kind == 'second':
            # The method called gives back what it made of its value, and the statement uses that in the same way.
            t2 = 'string'; mine = R.choice(['.Trim()', '.Substring(1)', '.ToUpperInvariant()', '.Replace("a", "b")'])
            setup[-1] = ('o.' + setup[-1][0], 'string', 'null' if j == void else '"abc"'); fields.pop(); members_of['Own'].append(f'public string f{j}x;')
            members_of['Base'] = members_of.get('Base', []) + [f'public abstract string H{j}x(int k);']
            members_of['Own'].append(f'public override string H{j}x(int k) => f{j}x{mine};'); members_of['Two'].append(f'public override string H{j}x(int k) => "" + k;')
            parts.append(f'h.Own.H{j}x(k){R.choice([mine, ".Length", ".Trim()"])}')
        else:
            deep = f'private string M{j}y(int k) => {body % f"f{j}x"}; public string M{j}x(int k) => M{j}y(k) + k;' if R.random() < .5 else f'public string M{j}x(int k) => {body % f"f{j}x"};'
            fields.append(deep); parts.append(f'h.M{j}x(k)')
        if j == void: tokens = said
    where = 'Own' if setup[void][0].startswith('o.') else 'Host'; key = f'{where}{i}.f{void}x'
    form = R.randrange(9); mode = R.choice(['plain'] * 7 + ['async', 'iterator'])
    if form <= 3: st = 'return ' + ' + '.join(['""'] + parts) + ';'
    elif form == 4: st = 'return $"{' + '} {'.join(p.replace('"', '\\"') if False else f'({p})' for p in parts) + '}";'
    elif form == 5: st = ' '.join(f'G.Use("" + {p}, k);' for p in parts) + ' return G.Text;'
    elif form == 6: st = 'string s = ""; ' + ' '.join(f's += {p};' for p in parts) + ' return s;'
    elif form == 7: st = 'var b = new System.Text.StringBuilder(); ' + ' '.join(f'b.Append({p});' for p in parts) + ' return b.ToString();'
    else: st = 'try { return ' + ' + '.join(['""'] + parts) + '; } finally { G.Total++; }'
    if R.random() < .3: st = f'if (k > 90) {{ return "l"; }} ' + st
    if mode == 'iterator': st = st.replace('return ', 'yield return ') if 'try' not in st and 'if' not in st else st; mode = mode if 'yield' in st else 'plain'
    if mode == 'async': pre.insert(R.randint(0, len(pre)), 'await Task.Yield();')
    returns = {'plain': 'string', 'async': 'async Task<string>', 'iterator': 'IEnumerable<string>'}[mode]
    base = f'Base{i}'; all_faces = ''.join(', ' + f for f in faces)
    aux.append(f'public abstract class {base}{all_faces.replace(", ", " : ", 1) if False else ""} {{ {" ".join(members_of.get("Base", []))} }}')
    aux.append(f'public sealed class Own{i} : {base}{all_faces} {{ {" ".join(members_of["Own"])} }}')
    aux.append(f'public sealed class Two{i} : {base}{all_faces} {{ {" ".join(members_of["Two"])} }}')
    aux.append(f'public sealed class {host} {{ public {base} Own; {" ".join(fields)} }}')
    sets = f'var o = new Own{i}(); var r = new {host} {{ Own = k9 > 9 ? new Two{i}() : o }}; ' + ' '.join(f'{"" if n.startswith("o.") else "r."}{n} = {v};' for n, _, v in setup)
    call = f'F{i}(r, 1{"".join(", " + a for a in args)})'
    run = {'plain': f'{call};', 'async': f'{call}.GetAwaiter().GetResult();', 'iterator': f'foreach (string e in {call}) {{ G.Text = e; }}'}[mode]
    row = f'        Null(nameof(F{i}), () => {{ int k9 = G.Total < 0 ? 10 : 1; {sets} {run} }}, Field("{key}").AsKey()){" with { HeldAtThrow = true }" if mode == "async" else ""},'
    method = f'    [MethodImpl(OnTheStack)]\n    private static {returns} F{i}({host} h, int k{"".join(", " + p for p in params)})\n    {{\n        {" ".join(pre)} {st}\n    }}\n' + ''.join(f'    {m}\n' for m in members)
    return row, method, '\n'.join(aux), {'key': f'Field("{key}")', 'locals': tokens, 'body': f'{mode}: {" ".join(pre)} {st} // {" ".join(members_of["Own"])} {" ".join(fields)} {" ".join(members)} {args}', 'wrong': []}


ITEM = '''public class Item
{
    public int Size = 3; public string Text = "t";
    public int Plain() => Size;
    [MethodImpl(MethodImplOptions.NoInlining)] public string Far() => "f" + Size;
    public Item Next() => this;
    public virtual int Virtual() => Size;
    public string Shown => Text;
    public override string ToString() => "i" + Size;
}
'''
rows, ms, ax, ks = [], [], [ITEM], {}
for i in range(N):
    a, b, c, k = program(i); rows.append(a); ms.append(b); ax.append(c); ks[f'F{i}'] = k
with open(out, 'w', encoding='utf-8') as f:
    f.write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n' + '\n'.join(ax) + '\n')
json.dump(ks, open(keys, 'w'))
