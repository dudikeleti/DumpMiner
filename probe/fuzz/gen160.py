# gen160.py <seed> <count> <out.cs> <keys.json>: SummedInTry of the shapes, many times over: each copy is compiled by itself
import json, sys
n = int(sys.argv[2]); keys = {}; reg = []; body = []
for i in range(n):
    f = f'F{i}'
    reg.append(f'        Null(nameof({f}), () => {f}(Wreath.Closed(), 1), Field("Wreath.Lost").AsKey()),')
    keys[f] = {'key': 'Field("Wreath.Lost")', 'locals': []}
    body.append(f'''
    [MethodImpl(OnTheStack)]
    private static string {f}(Wreath ring, int at)
    {{
        int total = 0;
        string text = "";
        Note("x", ring.Row[at].First.Sum());
        try
        {{
            total += ring.First.Second.Lost.Sum();
            total += ring.Third.Sum();
        }}
        finally
        {{
            s_total++;
        }}

        total = ring.Second.First.Third.Sum() + total;
        return text + total;
    }}
''')
nl = '\n'
open(sys.argv[3], 'w').write(f'''using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;
namespace DumpMiner.CrashPrograms.Shapes;
public sealed class FuzzShapes : ShapeSet
{{
    static string s_text; static int s_total;
    public override IReadOnlyList<CrashShape> All {{ get; }}
    public FuzzShapes() => All =
    [
{nl.join(reg)}
    ];
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Note(string text, int number) => s_text = text + number;
{''.join(body)}
}}
''')
json.dump(keys, open(sys.argv[4], 'w'))
