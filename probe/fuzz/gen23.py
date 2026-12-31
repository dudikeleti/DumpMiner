# gen23.py <seed> <count> <out.cs> <keys.json>: calls on one object after each other, whose methods give it back, also in a struct, a box or an array, and what the compiler makes of their checks
import json, random, sys
R = random.Random(int(sys.argv[1]) * 7919 + 23); n = int(sys.argv[2]); keys = {}; reg = []; body = []
LIVE = ['Live', 'Near', 'Prop', 'Far']; NULLS = ['Lost', 'Gone', 'Void', 'None']
OWN = ['{0}.From(k)', '{0}.From(k)', '{0}.Marked("a")', '{0}.Marked("b")', '{0}.Counted()', '{0}.Self()', '{0}.Or(y, true)', '{0}.Or(y, k == 1)', '{0}.MarkedOr(y, true)', '{0}.MarkedOr(y, k == 1)', '{0}.Late(k)',
       '{0}.Held().Cord', '{0}.Held().Step(k).Cord', '{0}.Paired(k).Own', '{0}.Packed(k).Hold.Cord', '{0}.Boxed().Value', '{0}.Listed()[0]', '{0}.Kin()', '{0}.Found(k)', '{0}.Fresh(k).Cord']
OTHER = ['Noted({0})', 'Handed({0})', 'Pass({0})', '((Cord)(object){0})', '({0} ?? y)', '{0}.Noting()', 'Written({0})', 'Kept(y, {0}).Prop']


def chain(base, lines, steps, name):
    e = R.choice(OWN).format(base)
    for s in range(steps):
        q = R.random()
        if q < .25 and lines is None: q = .9
        if q < .12:
            lines.append(f'Cord {name}{s} = {e};'); e = f'{name}{s}'
        elif q < .17:
            lines.append(f'{e}.Give(out Cord {name}{s});'); e = f'{name}{s}'
        elif q < .21:
            lines.append(f'var ({name}{s}, n{name}{s}) = {e}.Paired(k);'); e = f'{name}{s}'
        elif q < .25:
            lines.append(f'y.Prop = {e};'); e = 'y.Prop'
        else:
            e = R.choice(OWN + OTHER).format(e)
    return e


def program(i):
    if R.random() < .2: target, key, loc = 'w', 'Field("Cord.Lost")', ['argument w of']
    else:
        z = R.choice(NULLS); target, key, loc = f'x.{z}', f'Field("Cord.{z}")', []
    lines = []
    for q in range(R.randrange(3)):
        lines.append(R.choice([f's_total += x.{R.choice(LIVE)}.Size;', f's_text = "" + {chain("x." + R.choice(LIVE), None, R.randrange(3), "g")}.Size;', f'Cord b{q} = x.{R.choice(LIVE)};', 's_total++;']))
    e = chain(target, lines, R.randrange(6), 'c')
    crash = e + R.choice(['.Size', '.Size', '.Turns', '.Text', '.Title()', '.Late(k).Size', '.Late(k).Size', '.Sum()', '.Near.Size', '.Row.Length', '.Mark'])
    live = chain('x.' + R.choice(LIVE), None, R.randrange(4), 'h') + R.choice(['.Size', '.Late(k).Size', '.Title()', '.Sum()'])
    stop = R.choice([f's_text = "" + {crash};', f's_text = "" + {crash};', f's_text = k + "" + {crash} + {live};', f's_text = "" + {live} + {crash};', f'if ({crash} + "" == "z") s_total++;', f'Take({crash}, {live});'])
    other = R.choice([q for q in NULLS if key != f'Field("Cord.{q}")'])
    after = [R.choice([f's_text = "" + {chain("x." + other, None, R.randrange(4), "d")}.Late(k).Size;', f's_text = "" + x.{other}.Size;', 's_total++;']) for _ in range(R.randrange(3))]
    if R.random() < .2: stop = 'try { ' + stop + ' } finally { s_total++; }'
    if R.random() < .2: stop = 'for (int j = 0; j < k + 2; j++) { ' + stop + ' }'
    code = '\n        '.join([*lines, '{ ' + stop + ' }', 's_total++;', *after, 'return s_text;'])
    f = f'F{i}'
    keys[f] = {'key': key, 'locals': loc, 'body': code}
    call = f'{f}(Cord.Full(), Cord.Full(), Cord.Full().Lost, 1)'
    head = f'private static string {f}(Cord x, Cord y, Cord w, int k)'
    if R.random() < .12:
        call = f'{f}(Cord.Full(), Cord.Full(), Cord.Full().Lost, 1).GetAwaiter().GetResult()'
        head = f'private static async Task<string> {f}(Cord x, Cord y, Cord w, int k)'
        code = ('await Task.Yield();\n        ' if R.random() < .5 else 'if (k > 5) { await Task.Yield(); }\n        ') + code
    reg.append(f'        Null(nameof({f}), () => {call}, {key}.AsKey()),')
    body.append(f'''
    [MethodImpl(OnTheStack)]
    {head}
    {{
        {code}
    }}
''')


for i in range(n): program(i)
nl = '\n'
open(sys.argv[3], 'w').write(f'''using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;
namespace DumpMiner.CrashPrograms.Shapes;
public readonly struct CordHold(Cord cord) {{ public Cord Cord {{ get; }} = cord; public CordHold Step(int k) => k > 50 ? default : new(Cord); }}
public sealed class CordBox(Cord cord) {{ public Cord Cord => cord; }}
public static class CordNotes {{ public static int Count; public static Cord Noting(this Cord cord) {{ Count++; return cord; }} }}
public class Cord
{{
    public Cord Lost; public Cord Live; public Cord Gone {{ get; set; }} public Cord Prop {{ get; set; }}
    public int Size = 7; public int Turns {{ get; set; }} = 9; public string Text = "t"; public object Mark = "m";
    public Cord Near; public Cord Void; public Cord Far {{ get; set; }} public Cord None {{ get; set; }}
    public Cord[] Row = [null, null];
    public Cord From(int k) {{ ArgumentOutOfRangeException.ThrowIfNegative(k); return this; }}
    public Cord Marked(object mark) {{ Mark = mark; return this; }}
    public Cord Counted() {{ Size++; return this; }}
    public Cord Self() => this;
    public Cord Or(Cord other, bool mine) => mine ? this : other;
    public Cord MarkedOr(Cord other, bool mine) {{ Mark = "c"; return mine ? this : other; }}
    [MethodImpl(MethodImplOptions.NoInlining)] public Cord Late(int k) => k > 50 ? Lost : this;
    public Cord Found(int k) => From(k).Self();
    public CordHold Held() => new(this);
    public CordBox Fresh(int k) => new(k > 50 ? Live : this);
    public (Cord Own, int Number) Paired(int k) => (this, k);
    public (CordHold Hold, int Number) Packed(int k) => (new(this), k);
    public StrongBox<Cord> Boxed() => new(this);
    public Cord[] Listed() => [this, Live];
    public void Give(out Cord own) => own = this;
    public virtual Cord Kin() => this;
    public virtual string Title() => Text;
    [MethodImpl(MethodImplOptions.NoInlining)] public int Sum() => Size;
    [MethodImpl(MethodImplOptions.NoInlining)] public static Cord Full() {{ var b = new Cord(); (b.Live, b.Prop, b.Near, b.Far) = (b, b, b, b); b.Row = [b, b]; return b; }}
}}
public sealed class Twine : Cord {{ public override Cord Kin() => Live; public override string Title() => "w"; }}
public sealed class FuzzShapes : ShapeSet
{{
    static string s_text; static int s_total;
    static Cord Noted(Cord cord) {{ s_total++; return cord; }}
    static Cord Handed(Cord cord) => cord;
    static T Pass<T>(T value) => value;
    static Cord Written(Cord cord) {{ cord.Give(out Cord own); return own; }}
    static Cord Kept(Cord holder, Cord cord) {{ holder.Prop = cord; return holder; }}
    [MethodImpl(MethodImplOptions.NoInlining)] static void Take(object a, object b) => s_text = a + "" + b;
    public override IReadOnlyList<CrashShape> All {{ get; }}
    public FuzzShapes() => All =
    [
{nl.join(reg)}
    ];
{''.join(body)}
}}
''')
json.dump(keys, open(sys.argv[4], 'w'))
