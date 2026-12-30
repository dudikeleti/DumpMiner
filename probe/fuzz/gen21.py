# gen21.py <seed> <count> <out> <keys>: methods that hand on their own object, or something that holds it: `this`, another object or null by a condition,
# after a check, a loop or a store, through a base type, in a struct, an array, an enumerator or a delegate, one after another, called on a null. Once such
# a method is inlined, the code finds the null only where it uses what the method gave
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
src14 = open(os.path.join(here, 'gen14.py'), encoding='utf-8').read()
src20 = open(os.path.join(here, 'gen20.py'), encoding='utf-8').read()
a, b, c = src14.index('import json'), src14.index("    row = f'new[]"), src14.index('    needed = use(v, end) if v else call')
OWN = {'Link': [('.Next', 'Link', 'Field("Link.Next")', '{o}.Next = {v}'), ('.Prop', 'Link', 'Field("Link.Prop")', '{o}.Prop = {v}'), ('.Row[1]', 'Link', 'Element("Link.Row[1]")', '{o}.Row[1] = {v}'),
                ('.List[1]', 'Link', 'Element("Link.List[1]")', '{o}.List[1] = {v}'), ('.Pair.Left', 'Link', 'Field("Twin.Left")', '{o}.Pair.Left = {v}'), ('.Pair.Right', 'Knot', 'Field("Twin.Right")', '{o}.Pair.Right = {v}'),
                ('.Name', 'string', 'Field("Link.Name")', '{o}.Name = {v}'), ('.Side', 'Knot', 'Field("Link.Side")', '{o}.Side = {v}'), ('.Stem', 'Stem', 'Field("Link.Stem")', '{o}.Stem = {v}')],
       'Knot': [('.Name', 'string', 'Field("Knot.Name")', '{o}.Name = {v}'), ('.Next', 'Knot', 'Field("Knot.Next")', '{o}.Next = {v}'), ('.Up', 'Link', 'Field("Knot.Up")', '{o}.Up = {v}'), ('.Ups[0]', 'Link', 'Element("Knot.Ups[0]")', '{o}.Ups[0] = {v}')],
       'Stem': [('.Name', 'string', 'Field("Stem.Name")', '{o}.Name = {v}'), ('.Next', 'Stem', 'Field("Stem.Next")', '{o}.Next = {v}'), ('.Link', 'Link', 'Field("Stem.Link")', '{o}.Link = {v}')]}
HANDS = ['.Own()', '.Me', '.Root', '.Pick(k)', '.Pick(k)', '.Check(k)', '.Check(k)', '.Guard(k)', '.Found(k)', '.Found(k)', '.Late(k)', '.Into(k)', '.Tagged("t")', '.Read(k)', '.Told(k)', '.Shown(k)', '.Far(k)', '.Virt(k)', '[k]', '.Twice(k)', '.Tried(k)',
         '.Of(k switch { 1 => 2, _ => 3 })', '.Sure(k > 0)', '.Local(k)']
HOLDS = ['.Held(k).One', '.Held(k).Mine', '.Held(k).Step(k).One', '.Held(k).Step(k).Mine', '.Paired(k).Item1', '.Rowed(k)[0]', '.Rowed(k)[^1]', '.Boxed(k).Value', '.Maybe(k).Value.One', '.Maybe(k).GetValueOrDefault().One', '.Lazy(k)()', '.Packed(k).In.One',
         '.Seen(k)[0]', '.Listed(k)[0]', '.Kept(k).One']
FORMS = '''
    form = R.randrange(40); v = 'x'; call = None; store = False; made = None; aw = False; H, B = R.choice(HANDS), R.choice(HOLDS)
    more = ''.join(R.choice(HANDS) for _ in range(R.choice([0, 0, 0, 1, 1, 2]))); q, y = R.choice(params); full = members(q, []) if q != p or path[0][1][0] != '.Row[1]' else q
    if form < 8: v = e + H + more
    elif form < 13: v = e + B; wrong.append(e + H)
    elif form < 15: v = e + B + H + more
    elif form == 15: pre.append(f'var x = {e}{H}{more};'); wrong += ['x']
    elif form == 16: pre.append(f'var x = {e};'); v = 'x' + H + more; locs += seen
    elif form == 17: pre.append(f'var s = {e}{B[:B.index(")") + 1]};'); v = 's' + B[B.index(")") + 1:]; wrong += ['s', v]
    elif form == 18: pre.append(f'{end} x = {other}; foreach (var y in {e}.Each(k)) {{ x = y; }}'); wrong += ['x', 'y']
    elif form == 19: pre.append(f'string u1 = ""; foreach (var y in {e}.Each(k)) {{ u1 += {use("y", end)}; }}'); v = None; call = 'u1'; wrong += ['y']
    elif form == 20: pre.append(f'{e}.Give(out var x);'); wrong += ['x']
    elif form == 21: pre.append(f'if (!{e}.Try(k, out var x)) {{ return "n"; }}'); wrong += ['x']
    elif form == 22: v = f'Ext.Keep({e}, k)' + R.choice(['', H]); locs += ['Ext.Keep', 'argument v']
    elif form == 23: v = f'{e}.Kin(k)' + R.choice(['', H]); locs += ['Ext.Kin', 'argument v']
    elif form == 24: v = f'(k > 0 ? {e} : {other}){H}'
    elif form == 25: v = f'{other}.Or({e}, k)' + R.choice(['', H]); locs += ['.Or', 'argument v']
    elif form in (26, 27): made = f'Return("{"Flow<T>" if y == "Stem" else y}.Drop")'; v = None; call = use(f'{full}.Drop(k)' + R.choice(['', H, H + more]), y); setup = [f'var r{j} = {NEW[x]};' for j, (_, x) in enumerate(params)]
    elif form == 28: made = f'Return("{"Flow<T>" if y == "Stem" else y}.FarDrop")'; v = None; call = use(f'{full}{R.choice(HANDS)}.FarDrop(k)' + R.choice(['', H, H + more]), y); setup = [f'var r{j} = {NEW[x]};' for j, (_, x) in enumerate(params)]
    elif form == 29 and end in STORE: v = e + H + more; store = True
    elif form == 30: pre.append(f'var x = {e}; Func<int, string> f = z => z + "" + {use("x" + H.replace("(k", "(z").replace("[k", "[z") if "switch" not in H else "x", end)};'); locs += seen; v = None; call = 'f(k)'
    elif form == 31: pre.append(f'string L(int z) => z + "" + {use(e + H, end)};'); v = None; call = 'L(k)'
    elif form == 32: v = f'(({R.choice(["IHand", "IHand"])}<{end}>){e}).Hand(k)' + more
    elif form == 33: v = f'({e} as {end}){H}{more}'
    elif form == 34: v = f'{e}{H}.As<{end}>(){more}'
    elif form == 35: v = f'({e} + k){R.choice(["", H])}'; locs += ['op_Addition', 'argument a']
    elif form == 36: st0 = R.choice([f'using var s = {e}.Open(k);', f'var s = {e}.Open(k);']); pre.append(st0); v = 's.Owner'; wrong += ['s', 's.Owner']
    elif form == 37 and waits: v = f'(await {e}.{R.choice(["Soon()", "Done()", "Slow(k)"])}){R.choice(["", H])}'; aw = True
    elif form == 38: pre.append(f'var x = {e}{H}; var y = x{R.choice(HANDS)};'); v = 'y'; wrong += ['x', 'y']
    elif form == 39: pre.append(f'var x = {other}; for (int i = 0; i < 3; i++) {{ x = i == 1 ? {e}{H} : x{R.choice(HANDS)}; }}'); wrong += []; locs += seen
    else: v = e + R.choice(HANDS + HOLDS)
'''
AFTER = src20[src20.index("AFTER = '''") + len("AFTER = '''"):]
AFTER = AFTER[:AFTER.index("'''")]
body = src14[a:b] + FORMS.strip('\n') + '\n' + src14[c:]


def sub(x, y):
    global body
    assert body.count(x) == 1, (x, body.count(x)); body = body.replace(x, y)


sub("    text = ' '.join(pre + [st])\n", AFTER.strip('\n').replace('frame = R.randrange(9)', 'frame = 9 if aw else R.randrange(9)') + "\n    text = ' '.join(pre + [st])\n")
sub("R.seed(seed * 8191)", "R.seed(seed * 10009)")
sub("'Peek<', 'stackalloc'))", "'Peek<', 'stackalloc', '.Seen(', 'delegate*', 'int*', 'lock ('))")
sub("    if form in (32, 33): key = ('', '', 'Field(\"Bell.Rung\")', '')\n", '')
sub("    private static {\"async Task<string>\" if waits else \"string\"} F{i}", "    private static {\"async Task<string>\" if waits else \"unsafe string\"} F{i}")
sub("    [MethodImpl(OnTheStack)]", "    [MethodImpl(OnTheStack{R.choice([\"\"] * 6 + [\" | MethodImplOptions.AggressiveOptimization\"])})]")
sub("ts = ['Node', 'Order', 'Customer']", "ts = ['Link', 'Knot', 'Stem']")
sub("path = chain(t, R.randint(1, 3)); key = path[-1][1]; end = key[1]; e = members(p, path)", "path = chain(t, R.randint(1, 3))\n    while path[-1][1][1] == 'string': path = chain(t, R.randint(1, 3))\n    key = path[-1][1]; end = key[1]; e = wander(p, path)")
sub("        o = members(q, way); x = way[-1][1][1] if way else x\n", "        o = wander(q, way) if R.random() < .5 else members(q, way); x = way[-1][1][1] if way else x\n")
MEMBERS = '''
    public int Count = 3; public short Small = 2; public long Wide = 5; public int Mark; public string Tag = "g";
    public SELF Own() => ME;
    public SELF Me => ME;
    public SELF Root => G.Total == 1234567 ? null : ME;
    public SELF Pick(int k) => k > 90 ? new() : ME;
    public SELF Check(int k) { if (k < 0) { throw new ArgumentException(nameof(k)); } return ME; }
    public SELF Guard(int k) { ArgumentOutOfRangeException.ThrowIfNegative(k); return ME; }
    public SELF Found(int k) => Pick(k).Check(k);
    public SELF Twice(int k) => Check(k).Pick(k).Root;
    public SELF Late(int k) { for (int i = 0; i < k; i++) { if (i > 50) { return null; } } return ME; }
    public SELF Into(int k) { Mark = k; return ME; }
    public SELF Tagged(string s) { Tag = s; return ME; }
    public SELF Read(int k) => Count > 90 + k ? null : ME;
    public SELF Told(int k) { G.Total ^= k; return ME; }
    public SELF Shown(int k) { G.Use("t", k); return ME; }
    public SELF Tried(int k) { try { G.Total ^= k; } finally { G.Total ^= 3; } return ME; }
    public SELF Of(int k) { switch (k) { case 7: return null; case 8: return new(); case 9: G.Total++; break; } return ME; }
    public SELF Sure(bool ok) => ok ? ME : null;
    public SELF Local(int k) { var x = ME; if (k > 90) { x = new(); } return x; }
    [MethodImpl(MethodImplOptions.NoInlining)] public SELF Far(int k) => k > 90 ? null : ME;
    public VIRTUAL SELF Virt(int k) => k > 90 ? null : ME;
    public SELF this[int k] => k > 90 ? null : ME;
    public SELF Or(SELF v, int k) => k > 90 ? ME : v;
    public SELF Drop(int k) => k > 90 ? ME : null;
    [MethodImpl(MethodImplOptions.NoInlining)] public SELF FarDrop(int k) => k > 90 ? ME : null;
    public TR As<TR>() where TR : class => this as TR;
    public SELF Hand(int k) => k > 90 ? null : ME;
    public Hold<SELF> Held(int k) => new(ME, k);
    public Outer<SELF> Packed(int k) => new() { In = new(ME, k), N = k };
    public Hold<SELF>? Maybe(int k) => k > 90 ? null : new Hold<SELF>(ME, k);
    public (SELF, int) Paired(int k) => (ME, k);
    public SELF[] Rowed(int k) => k > 90 ? null : [ME, ME];
    public List<SELF> Listed(int k) => new(2) { ME };
    public StrongBox<SELF> Boxed(int k) => new(ME);
    public Keeper<SELF> Kept(int k) => new() { N = k, One = ME };
    public ReadOnlySpan<SELF> Seen(int k) => new SELF[] { ME, null };
    public Func<SELF> Lazy(int k) => () => ME;
    public Walk<SELF> Each(int k) => new(ME, k);
    public Lease<SELF> Open(int k) => new(ME, k);
    public void Give(out SELF into) => into = ME;
    public bool Try(int k, out SELF into) { into = ME; return k > 0; }
    public async Task<SELF> Soon() { await Task.Yield(); return ME; }
    public Task<SELF> Done() => Task.FromResult(ME);
    public async ValueTask<SELF> Slow(int k) { if (k > 90) { await Task.Yield(); } return ME; }
    [MethodImpl(MethodImplOptions.NoInlining)] public string Say(int k) => "s" + k;
'''


def own(name, me, virtual, hand):
    return MEMBERS.replace('public VIRTUAL', 'public ' + virtual if virtual else 'public').replace('SELF', name).replace('ME', me).strip('\n') + hand


OP = '\n    public static {0} operator +({0} a, int k) => k > 90 ? null : a;\n'
TYPES21 = f'''
public interface IHand<T> {{ T Hand(int k); }}
public class Link : IHand<Link>
{{
    public string Name = "ln"; public Link Next; public Link Prop {{ get; set; }} public Link[] Row; public List<Link> List; public Twin Pair; public Knot Side; public Stem Stem; public string Title() => Name + Count;
{own('Link', 'this', 'virtual', OP.format('Link'))}}}
public class SubLink : Link {{ public override Link Virt(int k) => null; }}
public sealed class Knot : IHand<Knot>
{{
    public string Name = "kn"; public Knot Next; public Link Up; public Link[] Ups; public string Title() => Name + Count;
{own('Knot', 'this', '', OP.format('Knot'))}}}
public abstract class Flow<T> : IHand<T> where T : Flow<T>, new()
{{
{own('T', '(T)this', 'virtual', OP.format('T').replace('operator +(T a', 'operator +(Flow<T> a').replace(': a;', ': (T)a;'))}}}
public sealed class Stem : Flow<Stem> {{ public string Name = "sn"; public Stem Next; public Link Link; public string Title() => Name + Count; }}
public struct Twin {{ public Link Left; public Knot Right; }}
public readonly struct Hold<T>(T one, int n) {{ public readonly T One = one; public readonly int N = n; public T Mine => One; public Hold<T> Step(int k) => k > 90 ? default : new(One, N + k); }}
public struct Outer<T> {{ public int N; public Hold<T> In; }}
public sealed class Keeper<T> {{ public int N; public T One; }}
public struct Walk<T>(T one, int left) {{ private int _left = left; public Walk<T> GetEnumerator() => this; public bool MoveNext() => _left-- > 0; public T Current => one; }}
public readonly struct Lease<T>(T owner, int n) : IDisposable {{ public T Owner => owner; public void Dispose() => G.Total ^= n; }}
public static class Ext {{ public static T Keep<T>(T v, int k) where T : class => k > 90 ? null : v; public static T Kin<T>(this T v, int k) {{ G.Total ^= k; return v; }} }}
public static class H
{{
    static readonly Link s_l = new(); static readonly Knot s_k = new(); static readonly Stem s_s = new();
    static H() {{ Fill(s_l); Fill(s_k); Fill(s_s); }}
    static Link Fill(Link x) {{ x.Next = s_l; x.Prop = s_l; x.Row = [s_l, s_l]; x.List = [s_l, s_l]; x.Pair = new() {{ Left = s_l, Right = s_k }}; x.Side = s_k; x.Stem = s_s; return x; }}
    static Knot Fill(Knot x) {{ x.Next = s_k; x.Up = s_l; x.Ups = [s_l, s_l]; return x; }}
    static Stem Fill(Stem x) {{ x.Next = s_s; x.Link = s_l; return x; }}
    public static Link L() => Fill(new Link());
    public static Knot K() => Fill(new Knot());
    public static Stem S() => Fill(new Stem());
}}
'''
sub("def program(i):\n", '''head = head.replace('using System.Runtime.CompilerServices;', 'using System.Runtime.CompilerServices;\\nusing System.Runtime.Intrinsics;', 1)
M.clear(); M.update(OWN)
INT = {'Link': ['.Count', '.Small', '.Wide'], 'Knot': ['.Count', '.Wide'], 'Stem': ['.Count', '.Small'], 'string': ['.Length']}
CALL = {'Link': ['.Title()', '.Say(k)', '.ToString()'], 'Knot': ['.Title()', '.Say(k)', '.ToString()'], 'Stem': ['.Title()', '.Say(k)', '.ToString()'], 'string': ['.Trim()', '.Substring(1)']}
NEW = {'Link': 'H.L()', 'Knot': 'H.K()', 'Stem': 'H.S()', 'string': '"abc"'}
STORE = {t: ['.Count = k', '.Count += k', '.Count++', '.Name = "n"', '.Tag = null', '.Mark ^= k', '.Wide = k'] for t in ('Link', 'Knot', 'Stem')}
TYPES += TYPES21


def wander(e, path):
    """The members, with calls between them that hand on the object that they are made on."""
    s = e + (R.choice(HANDS) if R.random() < .15 else '')
    for j, (_, m) in enumerate(path):
        s += m[0]
        if j < len(path) - 1 and R.random() < .3: s += R.choice(HANDS)
    return s


def program(i):
''')
exec(compile(body, 'gen21', 'exec'))
