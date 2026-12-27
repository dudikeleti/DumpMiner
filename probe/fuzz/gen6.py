import random, sys, json
seed=int(sys.argv[1]); N=int(sys.argv[2]); out=sys.argv[3]; keys=sys.argv[4]
R=random.Random(seed*15485863)
TXT=['Name','Title','Code','City']; NUM=['Size','Level','Count']
NI='[MethodImpl(MethodImplOptions.NoInlining)] '
def ni(p=.5): return NI if R.random()<p else ''
def case(i):
    I=f'Item{i}'; S=f'Store{i}'
    tx=R.sample(TXT,R.randint(1,3)); nu=R.sample(NUM,R.randint(1,2)); mem=[('string',t) for t in tx]+[('int',n) for n in nu]+[(I,'Next')]*(R.random()<.5); R.shuffle(mem)
    kind=lambda t,n: R.choice([f'public {t} {n};',f'public {t} {n} {{ get; set; }}',f'public {t} {n} {{ get; init; }}'])
    decl=f'public {"sealed " if R.random()<.7 else ""}{R.choice(["class","class","record"])} {I}\n{{\n    '+'\n    '.join(kind(t,n) for t,n in mem)+f'\n    public string Id = "x";\n    {ni(.4)}public string Show() => {tx[0]} + "!";\n    public int Half() => {nu[0]} / 2;\n}}'
    pads=R.sample(['public string Owner = "o";','public int Total = 3;','public string Label { get; set; } = "l";','public long Stamp = 5;'],R.randint(0,3))
    # how the store looks one up and finds none
    f=R.randrange(16); label='Return'; mn=R.choice(['Find','Get','First','Lookup','Best'])
    L=f'private readonly List<{I}> _items = [new() {{ Id = "a", {tx[0]} = "ta" }}, new() {{ Id = "b", {tx[0]} = "tb" }}];'
    D=f'private readonly Dictionary<string, {I}> _map = new() {{ ["a"] = new() {{ {tx[0]} = "ta" }} }};'
    A=f'private readonly {I}[] _all = [new() {{ Id = "a", {tx[0]} = "ta" }}, null, new() {{ Id = "b" }}];'
    V=f'private readonly {I} _one = new() {{ {tx[0]} = "t1" }}; private {I} _none;'
    body={0:(L,f'foreach ({I} item in _items) {{ if (item.Id == id) {{ return item; }} }} return null;'),
     1:(L,f'for (int i = 0; i < _items.Count; i++) {{ if (_items[i].Id == id) {{ return _items[i]; }} }} return null;'),
     2:(D,f'return _map.TryGetValue(id, out {I} found) ? found : null;'),
     3:(D,f'_map.TryGetValue(id, out {I} found); return found;'),
     4:(D,'return _map.GetValueOrDefault(id);'),
     5:(L,'return _items.Find(item => item.Id == id);'),
     6:(L,'return _items.FirstOrDefault(item => item.Id == id);'),
     7:(A,'return _all[id.Length];'),
     8:(V,'return id.Length > 3 ? _one : null;'),
     9:(V,'return id.Length > 3 ? _one : _none;'),
     10:(V,'return id == "a" ? _one : id == "zz" ? _none : null;'),
     11:(V,'if (id.Length > 3) { return _one; } return null;'),
     12:(D,f'if (!_map.TryGetValue(id, out {I} found)) {{ G.Total++; }} return found;'),
     13:(L,f'{I} best = null; foreach ({I} item in _items) {{ if (item.Id.Length > 9) {{ best = item; }} }} return best;'),
     14:(V,'return (object)id as '+I+';' if False else f'object any = id; return any as {I};'),
     15:(A,f'int at = Array.FindIndex(_all, item => item?.Id == id); return at < 0 ? null : _all[at];')}[f]
    store=f'public sealed class {S}\n{{\n    '+'\n    '.join(pads+[body[0]])+f'\n    {ni(.6)}public {I} {mn}(string id)\n    {{\n        {body[1]}\n    }}\n    public {I} Known {{ get; }} = new() {{ {", ".join(t+" = "+chr(34)+"kn"+chr(34) for t in tx)} }};\n}}'
    call=R.choice([f'store.{mn}(id)']*3+['Short(store, id)']); aux=''
    if call.startswith('Short'): aux=f'\n    {ni()}private static {I} Short({S} store, string id) => store.{mn}({R.choice(["id","id" if f==7 else "id + id","id.Trim()"])});'
    def usage(v): return R.choice([f'{v}.{R.choice(tx)}']*4+[f'{v}.{R.choice(nu)}',f'{v}.Show()',f'{v}.Half()',f'{v}.{R.choice(tx)}.Length',f'{v}.Id',f'{v}.ToString()'])
    def fine(): return R.choice(['id','"at "','", "','id.Length',f'store.Known.{R.choice(tx)}',f'store.Known.{R.choice(nu)}','k','G.Text','store.Known.Show()'])
    u=usage(call); g=R.randrange(14); loc=[]
    if R.random()<.45: pre=f'{I} item = {call}; '; u=usage('item'); u2=usage('item'); loc=['item of']
    else: pre=''; u2=fine()
    if pre and R.random()<.3: pre+=R.choice(['G.Total++; ',f'G.Use({chr(34)}{chr(34)} + {fine()}, k); ','if (k > 5) { return id; } '])
    st={0:f'return "" + {fine()} + {u};',1:f'return {u} + "" + {fine()};',2:f'return $"{{{fine()}}}: {{{u}}}";',3:f'return string.Concat("" + {fine()}, {u} + "", id);',4:f'return "" + {u} + {u2};',5:f'return ("" + {u}).ToUpperInvariant();',
     6:f'string text = "" + {u}; return text.Length > 40 ? id : text;',7:f'return string.IsNullOrEmpty("" + {u}) ? id : {fine()} + "";',8:f'G.Text = {fine()} + "" + {u}; return G.Text;',9:f'return G.Use({u} + "", k);',10:f'return new System.Text.StringBuilder().Append({fine()}).Append({u}).ToString();',
     11:f'return ({u} + "").Trim() + {fine()};',12:f'string all = ""; for (int i = 0; i < 2; i++) {{ all += {u}; }} return all;',13:f'return k > 7 ? id : "" + {u} + {fine()};'}[g]
    if g in(0,1,3,8) and f'{u}'.count('.')==R.randint(1,2): st=f'return {u} + "";' if R.random()<.3 else st
    code=decl+'\n\n'+store+f'''

public static class X{i}
{{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Go({S} store, string id, int k)
    {{
        {pre}{st}
    }}{aux}
}}
'''
    src=[f'Return("{S}.{mn}").AsKey()']
    return f'''        Null("F{i}", () => {{ var o = new {S}(); X{i}.Go(o, "z", 1); }}, {src[0]}),''',code,{'key':f'Return("{S}.{mn}")','locals':loc+[f'X{i}.Short','local found','local best','_none','_all[1]','_all['],'body':body[1]+'\n'+pre+st+aux}
rows=[];ms=[];ks={}
for i in range(N):
    a,b,k=case(i); rows.append(a); ms.append(b); ks[f'F{i}']=k
open(out,'w').write('''using System.Linq;
using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;
namespace DumpMiner.CrashPrograms.Shapes;
public static class G
{
    public static int Total; public static string Text = "gt"; public static string Key = "a";
    [MethodImpl(MethodImplOptions.NoInlining)] public static string Use(string s, int i) => s + i;
}
public sealed class FuzzShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }
    public FuzzShapes() => All =
    [
'''+'\n'.join(rows)+'\n    ];\n}\n\n'+'\n'.join(ms))
json.dump(ks,open(keys,'w'))
