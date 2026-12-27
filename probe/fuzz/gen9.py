# Loops, branches and tests that use many values in the same way: the same few helpers and the same kinds of members, each value
# of a member that nothing else reads, so that only the statement and what the code read tell which one was missing.
import random, sys, json
seed=int(sys.argv[1]); N=int(sys.argv[2]); out=sys.argv[3]; keys=sys.argv[4]
R=random.Random(seed*15485863)
NI='[MethodImpl(MethodImplOptions.NoInlining)] '
def case(i):
    E=f'E{i}'; links=[]; decl=[]; make=[]; leaves=[]
    for j in range(R.randint(2,4)):
        f=R.choice(['field','prop','prop','getter','array','aprop','list','method','inl'])
        if f=='field': decl.append(f'public {E} F{j};'); make.append(f'F{j} = this;'); links.append(f'.F{j}')
        elif f=='prop': decl.append(f'public {E} P{j} {{ get; set; }}'); make.append(f'P{j} = this;'); links.append(f'.P{j}')
        elif f=='getter': decl.append(f'private {E} _g{j}; public {E} G{j} => _g{j};'); make.append(f'_g{j} = this;'); links.append(f'.G{j}')
        elif f=='array': decl.append(f'public {E}[] A{j};'); make.append(f'A{j} = [this, this, this];'); links.append(f'.A{j}'+R.choice(['[1]','[k]','[0]']))
        elif f=='aprop': decl.append(f'public {E}[] B{j} {{ get; set; }}'); make.append(f'B{j} = [this, this, this];'); links.append(f'.B{j}'+R.choice(['[1]','[k]','[2]']))
        elif f=='list': decl.append(f'public List<{E}> Q{j} {{ get; set; }}'); make.append(f'Q{j} = [this, this, this];'); links.append(f'.Q{j}'+R.choice(['[1]','[k]','[0]']))
        else: decl.append(f'private {E} _m{j}; {NI if f=="method" else ""}public {E} M{j}() => _m{j};'); make.append(f'_m{j} = this;'); links.append(f'.M{j}()')
    decl+=[f'public {E}[] Items;',f'public List<{E}> Rows {{ get; set; }}','public int Tag = 7;',f'{NI}public int Sum() => Tag;','public int Quick() => Tag + 1;']; make+=['Items = [this, this];','Rows = [this, this];']
    kinds=R.choices(['str','obj','int'],[6,3,1],k=R.choice([1,1,2]))
    helper=[]; 
    def path(scope): return R.choice(scope)+''.join(R.choice(links) for _ in range(R.choice([0,1,1,1,2])))
    def leaf(scope,taken,kind=None):
        kind=kind or R.choice(kinds); j=len(leaves); T={'str':'string','obj':E,'int':'int'}[kind]; v={'str':'"abc"','obj':'this','int':'5'}[kind]
        f=R.choice(['field','prop','prop','getter']); real=f'S{j}' if f!='getter' else f'_s{j}'
        decl.append(f'public {T} S{j};' if f=='field' else f'public {T} S{j} {{ get; set; }}' if f=='prop' else f'private {T} _s{j}; public {T} S{j} => _s{j};')
        leaves.append((kind,real,v,taken)); return path(scope)+f'.S{j}'
    ways={k:R.sample(w,R.choice([1,1,2])) for k,w in {'str':['H.Size({})','H.Check({})','H.Len({})','H.Guard({})','{}.Length','H.Two({},{})','{}.Trim().Length'],'obj':[f'{E}.Load({{}})','{}.Tag','{}.Sum()','{}.Quick()'],'int':['60 / {}','H.Div({})','60 % {}']}.items()}
    def use(scope,taken):
        k=R.choice(kinds); w=R.choice(ways[k]); return '('+w.format(*[leaf(scope,taken,k) for _ in range(w.count('{}'))])+')' if k=='int' else w.format(*[leaf(scope,taken,k) for _ in range(w.count('{}'))])
    cnt=[0]
    def fresh(p): cnt[0]+=1; return p+str(cnt[0])
    def plain(scope,taken):
        u=lambda t=taken: use(scope,t); r=R.randrange(13)
        if r<3: return [f't += {u()};']
        if r==3: return [f't = {u()} + t;']
        if r==4: return [f's += {u()};']
        if r==5: return [f's = G.Use(s, {u()} + t);']
        if r==6: return [f't += {u()} + {u()};']
        if r==7: return [f't += k > 0 ? {u()} : {u(False)};']
        if r==8: return [f't += k > 5 ? {u(False)} : {u()};']
        if r==9: v=fresh('v'); return [f'int {v} = {u()};',f't += {v};']
        if r==10: return [f'G.Use("x", {u()});']
        if r==11: return [f't += {u()};',f't += {u()};']
        return [f's = s + t + {u()} + "m";']
    def block(scope,taken,depth,n):
        o=[]
        for _ in range(n):
            r=R.randrange(12) if depth>0 else 0
            u=lambda: use(scope,taken); inner=lambda sc=scope,t=taken: ['{']+['    '+x for x in block(sc,t,depth-1,R.randint(1,2))]+['}']
            if r<4: o+=plain(scope,taken)
            elif r==4: v=fresh('i'); o+=[f'for (int {v} = 0; {v} < {u()}; {v}++)']+inner()
            elif r==5: v=fresh('w'); o+=[f'int {v} = 0;',f'while ({v} < {u()})']; b=inner(); b.insert(-1,f'    {v} += 9;'); o+=b
            elif r==6: v=fresh('w'); o+=[f'int {v} = 0;','do']; b=inner(); b.insert(-1,f'    {v} += 9;'); b[-1]=f'}} while ({v} < {u()});'; o+=b
            elif r==7: v=fresh('item'); o+=[f'foreach ({E} {v} in {path(scope)}.{R.choice(["Items","Rows"])})']+inner(scope+[v,v])
            elif r==8: c=R.random()<.5; q=R.choice([f'{u()} {">" if c else ">"} {0 if c else 90}',f'k > {0 if c else 5}']); o+=[f'if ({q})']+inner(scope,taken and c)+(['else']+inner(scope,taken and not c) if R.random()<.7 or not c else [])
            elif r==9: o+=[f'switch ({R.choice([u(),"k + 7"])})','{','    case 99:']+['    '+x for x in inner(scope,False)]+['    break;','    default:']+['    '+x for x in inner()]+['    break;','}']
            elif r==10: o+=['try']+inner()+['finally']+['{','    G.Total++;','}']
            else: v=fresh('e'); o+=[f'{E} {v} = {path(scope)};']+block(scope+[v,v],taken,depth-1,1)
        return o
    body=['int t = 0;','string s = "";']+block(['a','b'],True,R.choice([1,2,2]),R.randint(2,3))+['return s + t;']
    live=[j for j,l in enumerate(leaves) if l[3]]
    if not live: return case(i)
    hit=R.choice(live); kind,real,_,_=leaves[hit]
    R.shuffle(decl); sets=' '.join(make+[f'{r} = {v};' for j,(_,r,v,_) in enumerate(leaves) if j!=hit])
    code=f'public {"sealed " if R.random()<.6 else ""}class {E}\n{{\n    '+'\n    '.join(decl)+f'\n    {NI}public static int Load({E} o) => o.Tag;\n    public {E} Make() {{ {sets} return this; }}\n}}\n\npublic static class X{i}\n{{\n    {NI}\n    public static string Go({E} a, {E} b, int k)\n    {{\n        '+'\n        '.join(body)+'\n    }\n}\n'
    src=f'Field("{E}.{real}")'; two=R.random()<.5
    row=f'        {"Zero" if kind=="int" else "Null"}("F{i}", () => {{ var r0 = new {E}().Make(); var r1 = {"new "+E+"().Make()" if two else "r0"}; X{i}.Go(r0, r1, 1); }}, {src}.AsKey()),'
    return row,code,{'key':src,'locals':[],'helpers':True,'body':'\n'.join(body)}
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
public static class H
{
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Size(string s) => s.Length;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Check(string s) { ArgumentNullException.ThrowIfNull(s); return s.Length; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Two(string s, string t) => s.Length + t.Length;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Div(int z) => 60 / z;
    public static int Len(string s) => s.Length;
    public static int Guard(string s) { ArgumentNullException.ThrowIfNull(s); return s.Length; }
}
public sealed class FuzzShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }
    public FuzzShapes() => All =
    [
'''+'\n'.join(rows)+'\n    ];\n}\n\n'+'\n'.join(ms))
json.dump(ks,open(keys,'w'))
