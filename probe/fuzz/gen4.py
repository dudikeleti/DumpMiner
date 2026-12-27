import random, sys, json
seed=int(sys.argv[1]); N=int(sys.argv[2]); out=sys.argv[3]; keys=sys.argv[4]
R=random.Random(seed*7919)
# type -> (value that is there, missing, kind, uses giving something to concatenate)
T={
'int?':('5','null','NoValue',['{e}.Value','({e}.Value + 1)','(int){e}','({e}.Value * k)','Math.Max({e}.Value, k)','{e}.Value.ToString()']),
'DateTime?':('new DateTime(2020, 1, 2)','null','NoValue',['{e}.Value.Year','{e}.Value.Day','{e}.Value.AddDays(k)','((DateTime){e}).Month']),
'decimal?':('3.5m','null','NoValue',['{e}.Value','({e}.Value * 2m)','Math.Round({e}.Value)']),
'int':('4','0','Zero',['(100 / {e})','(k % {e})','((k + 50) / {e})']),
'long':('4L','0L','Zero',['(100L / {e})','(G.Total % {e})']),
'Action':('G.Nop','null','Null',None),
'Func<int, int>':('G.Same','null','Null',['{e}(k)','{e}(3)','{e}.Invoke(k + 1)']),
'IShow':('new Shower()','null','Null',['{e}.Show()','({e}.Inner == null)']),
'string':('"abc"','null','Null',['{e}.Length','{e}.Trim()','{e}.ToUpperInvariant()','{e}[k]','{e}.Substring(1)','{e}.Split(\',\').Length','{e}.EndsWith("c")','{e}.CompareTo("b")']),
'Customer':('G.C()','null','Null',['{e}.Name','{e}.Level','{e}.Parent','{e}.Name.Length','{e}.Limit','{e}.ToString()']),
'Node':('G.N()','null','Null',['{e}.Name','{e}.Count','{e}.Title()','{e}.Plain()','{e}.Long','{e}.Rate','{e}.Next','{e}.Prop']),
'int[]':('[1, 2, 3]','null','Null',['{e}[k]','{e}.Length','{e}[0]']),
'List<int>':('[1, 2, 3]','null','Null',['{e}.Count','{e}[k]','{e}.Contains(k)','{e}.IndexOf(2)']),
'Order[]':('[G.O(), G.O()]','null','Null',['{e}[k].Quantity','{e}.Length','{e}[0].Customer']),
'Dictionary<string, int>':('new() { ["a"] = 1 }','null','Null',['{e}["a"]','{e}.Count','{e}.ContainsKey("a")']),
'object':('new object()','null','Null',['{e}.ToString()','{e}.GetHashCode()','{e}.GetType()']),
}
names=['Size','Rate','Title','Owner','Start','End','Limit','Parts','Total','Next','Lines','Source','Target','Handler','Page']
def method(i):
    n=R.randint(2,6); ts=[R.choice(list(T)) for _ in range(n)]
    v=R.randrange(n)
    if T[ts[v]][3] is None and R.random()<.5: ts[v]='Func<int, int>'
    for j in range(n):
        if j!=v and R.random()<.45: ts[j]=ts[v]
    ns=R.sample(names,n); how=[R.choice(['field','prop','prop','getter','method','private']) for _ in ts]
    cls=f'X{i}'; decl=[]; acc=[]
    st=R.random()<.55     # a static method with a parameter, or a method of the object itself
    pre='' if not st else 'x.'
    for j,(t,nm,h) in enumerate(zip(ts,ns,how)):
        if h=='private' and st: h='field'
        if h=='field': decl.append(f'public {t} {nm};'); acc.append(nm)
        elif h=='private': decl.append(f'private {t} _{nm.lower()}; public {t} {nm} {{ set => _{nm.lower()} = value; }}'); acc.append(f'_{nm.lower()}')
        elif h=='prop': decl.append(f'public {t} {nm} {{ get; set; }}'); acc.append(nm)
        elif h=='getter': decl.append(f'private {t} _{nm.lower()}; public {t} {nm} {{ get => _{nm.lower()}; set => _{nm.lower()} = value; }}'); acc.append(nm)
        else: decl.append(f'private {t} _{nm.lower()}; public {t} {nm} {{ set => _{nm.lower()} = value; }} {R.choice(["","[MethodImpl(MethodImplOptions.NoInlining)] "])}public {t} Get{nm}() => _{nm.lower()};'); acc.append(f'Get{nm}()')
    def e(j): return pre+acc[j]
    missing=T[ts[v]]; pool=[j for j in range(n) if j!=v]
    def use(j):
        us=T[ts[j]][3]
        return R.choice(us).format(e=e(j)) if us else None
    others=[u for u in (use(j) for j in R.sample(pool,R.randint(0,min(3,len(pool))))) if u]
    lines=[]; locs=[]
    victim=e(v)
    if R.random()<.3: lines.append(f'{ts[v]} it = {victim};'); victim='it'; locs.append('it of')
    us=missing[3]
    if us is None: vu=None; lines_v=f'{victim}();'
    else: vu=R.choice(us).format(e=victim)
    # guards of the others
    for j in pool:
        if R.random()<.15 and T[ts[j]][1]=='null': lines.insert(R.randint(0,len(lines)),R.choice([f'if ({e(j)} == null) {{ return "no"; }}',f'if ({e(j)} is null) {{ G.Total++; }}']))
    items=others[:]; 
    if vu:
        items.insert(R.randint(0,len(items)),vu)
        f=R.randrange(6)
        if f==0: lines.append('return "" + '+' + '.join(f'({x})' for x in items)+';')
        elif f==1: lines.append('return $"'+R.choice(['','a '])+': '.join('{('+x.replace('"a"','G.Key').replace('"c"','G.Key').replace('"b"','G.Key').replace("','",'(char)44')+')}' for x in items)+'";')
        elif f==2: lines.append('return string.Concat('+', '.join(f'({x}) + ""' for x in items)+');')
        elif f==3: lines+= [f'var w{q} = {x};' for q,x in enumerate(items)]; lines.append('return "" + '+' + '.join(f'w{q}' for q in range(len(items)))+';')
        elif f==4: lines.append(f'G.Text = "" + ({items[0]});'); lines+= [f'G.Use("" + ({x}), k);' for x in items[1:]]; lines.append('return G.Text;')
        else: lines.append(f'for (int i = 0; i <= k; i++) {{ G.Text = "" + '+' + '.join(f'({x})' for x in items)+'; }'); lines.append('return G.Text;')
    else:
        lines+= [f'G.Use("" + ({x}), k);' for x in items]; lines.insert(R.randint(len([l for l in lines if l.startswith(ts[v]+' it')]) and lines.index([l for l in lines if ' it = ' in l][0])+1,len(lines)),lines_v); lines.append('return G.Text;')
    sig=f'public static string Go({cls} x, int k)' if st else 'public string Go(int k)'
    body='\n        '.join(lines)
    c=f'''public sealed class {cls}
{{
    {chr(10).join('    '+d for d in decl).strip()}

    [MethodImpl(MethodImplOptions.NoInlining)]
    {sig}
    {{
        {body}
    }}
}}
'''
    init=', '.join(f'{nm} = {T[t][1] if j==v else T[t][0]}' for j,(t,nm) in enumerate(zip(ts,ns)))
    call=f'{cls}.Go(o, 1)' if st else 'o.Go(1)'
    real=('_'+ns[v].lower()) if how[v] in('getter','method') or (how[v]=='private' and not st) else ns[v]
    return f'''        {missing[2]}("F{i}", () => {{ var o = new {cls} {{ {init} }}; {call}; }}, Field("{cls}.{real}").AsKey()),''',c,{'key':f'Field("{cls}.{real}")','locals':locs+[f'X{i}.Get{ns[v]}'],'body':'\n'.join(decl)+'\n'+sig+'\n        '+body}
rows=[];ms=[];ks={}
for i in range(N):
    a,b,k=method(i); rows.append(a); ms.append(b); ks[f'F{i}']=k
base=open(__import__('os').path.join(__import__('os').path.dirname(__file__),'gen2.py')).read(); g=base[base.index('public static class G\n'):base.index('public sealed class FuzzShapes')].replace("public static int Total;","public static int Same(int x) => x; public static void Nop() { } public static int Total;")
open(out,'w').write('using System.Linq;\nusing System.Runtime.CompilerServices;\nusing DumpMiner.CrashContract;\nnamespace DumpMiner.CrashPrograms.Shapes;\n'+g+'''public sealed class FuzzShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }
    public FuzzShapes() => All =
    [
'''+'\n'.join(rows)+'\n    ];\n}\n\n'+'\n'.join(ms))
json.dump(ks,open(keys,'w'))
