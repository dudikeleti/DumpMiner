# gen22.py <seed> <count> <out.cs> <keys.json>: what follows on a condition that gives a value, and fails there: the JIT copies that code to the end of each way
import json, random, sys
R = random.Random(int(sys.argv[1]) * 7919 + 22); n = int(sys.argv[2]); keys = {}; reg = []; body = []
LIVE = ['Live', 'Near', 'Prop', 'Far']; NULLS = ['Lost', 'Gone', 'Void', 'None']


def value(k):
    """A number that a condition picks; what it reads is there, or is tested."""
    a = R.choice(LIVE); b = R.choice(LIVE); z = R.choice(NULLS)
    return R.choice([
        f'(x.{a}?.Pages ?? {k})', f'(x.{z}?.Pages ?? {k})', f'(x.Row[{k}]?.Pages ?? {k})', f'(x.Bare[{k}]?.Pages ?? {k})',
        f'(x.{z} != null ? x.{z}.Pages : {k})', f'(x.{a} == null ? {k} : x.{a}.Pages)', f'({k} > 0 ? x.{a}.Pages : {k})', f'({k} > 5 ? x.{a}.Pages : {k})',
        f'(x.{z} != null && x.{z}.Size + "" == "3" ? 1 : 2)', f'(x.{a} != null && x.{a}.Size == 3 ? {k} : 2)', f'(int)(x.{z}?.Size ?? x.{b}.Size)', f'(y is null ? {k} : y.Pages)', f'(w is null ? {k} : w.Pages)'])


def flag(k):
    a = R.choice(LIVE); z = R.choice(NULLS)
    return R.choice([f'(x.{z} != null && x.{z}.Pages > 3)', f'(x.{a} != null && x.{a}.Pages > 3)', f'({k} > 5 || x.{a}.Pages == 7)', f'(x.{z} is {{ Pages: 3 }})', f'(x.{z}?.Text.Length + "" == "z")'])


def program(i):
    k = R.choice(['k', 'k', 'at', '1']); mem = R.choice(['Pages', 'Pages', 'Text', 'Size', 'Room', 'Sum()'])
    if R.random() < .3: target, key, loc = 'w', 'Field("Berry.Lost")', ['argument w of']
    else:
        z = R.choice(NULLS); target, key, loc = f'x.{z}', f'Field("Berry.{z}")', []
    crash = f'{target}.{mem}'; lines = []
    other = R.choice([q for q in NULLS if key != f'Field("Berry.{q}")'])
    for _ in range(R.randrange(3)):
        lines.append(R.choice([f's_text = "" + {value(k)};', f's_total += {value(k)};', f'if ({flag(k)}) s_total++;', f's_text = x.{R.choice(LIVE)}.Pages + "";', f'total += x.{R.choice(LIVE)}.Pages;', f'Berry b{len(lines)} = x.{R.choice(LIVE)};']))
    num = mem not in ('Text', 'Room'); joined = R.randrange(9)
    if joined == 0: stop = f's_text = "" + {value(k)} + ({crash});'
    elif joined == 1: stop = f's_text = "" + {flag(k)} + ({crash}) + ({R.choice(LIVE and ["x." + q + ".Pages" for q in LIVE])});'
    elif joined == 2: stop = f'int v = {value(k)}; s_text = v + "" + ({crash});'
    elif joined == 3 and num: stop = f'total += {value(k)} + (int)({crash});'
    elif joined == 4: stop = f'int v; if ({flag(k)}) v = {k}; else v = {k} + 1; s_text = "" + ({crash}) + v;'
    elif joined == 5: stop = f'int v = {k}; if ({flag(k)}) v = x.{R.choice(LIVE)}.Pages; s_text = "" + ({crash}) + v;'
    elif joined == 6: stop = f'Berry c = {flag(k)} ? x.{R.choice(LIVE)} : x; s_text = c.Pages + "" + ({crash});'
    elif joined == 7: stop = f's_text = "" + {value(k)} + {value(k)} + ({crash});'
    else: stop = f'bool v = {flag(k)}; s_total++; s_text = "" + ({crash}) + v;'
    after = [R.choice([f's_text = "" + (x.{other}.{mem});', f's_total += {value(k)};', f's_text = "" + {value(k)} + (x.{other}.{mem});', f'if ({flag(k)}) s_text = "" + x.{other}.{mem};', 'total++;']) for _ in range(R.randrange(3))]
    if R.random() < .4: stop = 'try { ' + stop + ' } finally { s_total++; }'
    if R.random() < .25: stop = 'for (int j = 0; j < at + 2; j++) { ' + stop + ' }'
    code = '\n        '.join(['int total = 0;', *lines, '{ ' + stop + ' }', *after, 'return s_text + total;'])
    f = f'F{i}'
    keys[f] = {'key': key, 'locals': loc, 'body': code}
    reg.append(f'        Null(nameof({f}), () => {f}(Berry.Full(), Berry.Full(), Berry.Full().Lost, 1, 1), {key}.AsKey()),')
    body.append(f'''
    [MethodImpl(OnTheStack)]
    private static string {f}(Berry x, Berry y, Berry w, int k, int at)
    {{
        {code}
    }}
''')


for i in range(n): program(i)
nl = '\n'
open(sys.argv[3], 'w').write(f'''using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;
namespace DumpMiner.CrashPrograms.Shapes;
public sealed class Berry
{{
    public Berry Lost; public Berry Live; public Berry Gone {{ get; set; }} public Berry Prop {{ get; set; }}
    public int Pages {{ get; set; }} = 7; public long Size = 9; public string Text = "t"; public string Room {{ get; set; }} = "r";
    public Berry Near; public Berry Void; public Berry Far {{ get; set; }} public Berry None {{ get; set; }}
    public Berry[] Row = [null, null]; public Berry[] Bare = [null, null];
    [MethodImpl(MethodImplOptions.NoInlining)] public int Sum() => Pages;
    [MethodImpl(MethodImplOptions.NoInlining)] public static Berry Full() {{ var b = new Berry(); (b.Live, b.Prop, b.Near, b.Far) = (b, b, b, b); b.Row = [b, b]; return b; }}
}}
public sealed class FuzzShapes : ShapeSet
{{
    static string s_text; static int s_total;
    public override IReadOnlyList<CrashShape> All {{ get; }}
    public FuzzShapes() => All =
    [
{nl.join(reg)}
    ];
{''.join(body)}
}}
''')
json.dump(keys, open(sys.argv[4], 'w'))
