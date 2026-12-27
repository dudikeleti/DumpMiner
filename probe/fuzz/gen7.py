# Methods full of null tests: decoys that are null and only used safely, values that are there and were tested, and one that is null and used.
import random, sys, json
seed=int(sys.argv[1]); N=int(sys.argv[2]); out=sys.argv[3]; keys=sys.argv[4]
R=random.Random(seed*32452843)
NI='[MethodImpl(MethodImplOptions.NoInlining)] '
def ni(p): return NI if R.random()<p else ''
def case(i):
    A,B,C,X=(f'{n}{i}' for n in ('Shop','Book','Pen','X'))
    word=['Owner','Title','Phone','Town']; n1,n2,n3=R.sample(word,3)
    # members of a shop that give a book or a pen: name -> (type, how, null?)
    names=R.sample(['Main','Spare','Best','Last','First','Extra','Gift'],R.randint(3,6)); mem=[]
    for nm in names: mem.append([nm,R.choice([B,B,C]),R.choice(['field','prop','prop','method','getter','list','map','array','cond']),False])
    v=R.randrange(len(mem))
    for j,m in enumerate(mem): m[3]= j==v or R.random()<.45
    vm=mem[v]; decl=[]; acc={}
    for nm,t,h,z in mem:
        val='null' if z else f'new {t}()'; p='_'+nm.lower()
        if h=='field': decl.append(f'public {t} {nm} = {val};'); acc[nm]=nm
        elif h=='prop': decl.append(f'public {t} {nm} {{ get; set; }}'+('' if z else f' = {val};')); acc[nm]=nm
        elif h=='method': decl.append(f'private {t} {p} = {val}; {ni(.6)}public {t} Get{nm}() => {p};'); acc[nm]=f'Get{nm}()'
        elif h=='getter': decl.append(f'private {t} {p} = {val}; public {t} {nm} => {p};'); acc[nm]=nm
        elif h=='list': decl.append(f'public List<{t}> {nm} = [{val}, {val}];'); acc[nm]=f'{nm}[k - 1]'
        elif h=='array': decl.append(f'public {t}[] {nm} = [{val}, {val}];'); acc[nm]=f'{nm}[k]'
        elif h=='map': decl.append(f'private readonly Dictionary<string, {t}> {p} = new() {{ ["{"q" if z else "a"}"] = new {t}() }}; {ni(.6)}public {t} Find{nm}(string id) => {p}.TryGetValue(id, out {t} found) ? found : null;'); acc[nm]=f'Find{nm}("a")'
        else: decl.append(f'private {t} {p} = {val}; {ni(.5)}public {t} Pick{nm}(int k) => k > 9 ? new {t}() : {p};'); acc[nm]=f'Pick{nm}(k)'
    R.shuffle(decl)
    book=[f'public string {n1} = "b1";',f'public int Pages {{ get; set; }} = 7;',f'public {C} Tool = new();',f'public string Show() => {n1} + Pages;']; pen=[f'public string {n2} {{ get; init; }} = "p1";','public int Ink = 3;',f'{ni(.5)}public string Text() => {n2} + "~";']
    if R.random()<.5: book.insert(R.randint(0,2),'public long Stamp = 9;')
    if R.random()<.5: pen.insert(R.randint(0,2),f'public string {n3} = "p2";')
    code=f'public sealed class {C}\n{{\n    '+'\n    '.join(pen)+f'\n}}\n\npublic sealed class {B}\n{{\n    '+'\n    '.join(book)+f'\n}}\n\npublic sealed class {A}\n{{\n    public string Name = "shop"; public int Open {{ get; set; }} = 4;\n    '+'\n    '.join(decl)+'\n}\n'
    def use(t,e): return R.choice([f'{e}.{n1}',f'{e}.{n1}',f'{e}.Pages',f'{e}.Show()',f'{e}.Tool.Ink',f'{e}.{n1}.Length'] if t==B else [f'{e}.{n2}',f'{e}.{n2}',f'{e}.Ink',f'{e}.Text()',f'{e}.{n2}.Length'])
    def safe(t,e,z,known=False):
        # an expression that never fails on it
        one=use(t,e); s=f'({one} + "")'
        f=['("" + ('+e+f'?.{n1 if t==B else n2}))',f'({e}?.{n1 if t==B else n2} ?? "none")',f'({e} == null ? "none" : {s})',f'({e} != null ? {s} : id)',f'({e} is {{ }} v{R.randrange(10**6)} ? "y" : "n")',f'({e} is null || {one.split(".")[0] and one} + "" == id ? "s" : "t")',f'(({e} ?? new {t}()).{n1 if t==B else n2})',f'({e}?.{"Pages" if t==B else "Ink"} ?? k)',f'({e} != null && {one} + "" == "zz")']
        if not z: f+=[s]*4
        return R.choice(f)
    args=[('id','"id"'),('k','1')]; lines=[]; loc=[]; items=[]; nl=0
    pre='x.'; exprs={m[0]:pre+acc[m[0]] for m in mem}; victim=None
    # some members are passed as arguments or kept in local variables
    order=mem[:]; R.shuffle(order); par=[]; body=[]; tested=set()
    for m in order:
        nm,t,h,z=m; r=R.random(); isv=m is vm
        if r<.22: par.append((t,nm.lower(),f'o.{acc[nm]}'.replace('k - 1','0').replace('[k]','[1]').replace('(k)','(1)'))); exprs[nm]=nm.lower()
        elif r<.62:
            l=f'it{nl}'; nl+=1; body.append(f'{t} {l} = {exprs[nm]};'); exprs[nm]=l
            if isv: loc.append(f'{l} of')
        e=exprs[nm]; own=e.startswith('it') or e==nm.lower()
        if not isv and R.random()<.6:
            q=R.randrange(9); u=f'u{R.randrange(10**6)}'
            if z: body.append(R.choice([f'if ({e} != null) {{ G.Total += {use(t,e)}.ToString().Length; }}',f'if ({e} is {{ }} {u}) {{ G.Text = "" + {use(t,u)}; }}',f'if ({e} == null) {{ G.Total++; }} else {{ G.Text = {use(t,e)} + ""; }}',f'G.Text = {safe(t,e,z)} + "";',f'if ({e} is null) {{ id += "e"; }}']))
            else: body.append(R.choice([f'if ({e} == null) {{ return id; }}',f'if ({e} is null) {{ throw new ArgumentException(id); }}',f'ArgumentNullException.ThrowIfNull({e});' if own else f'if ({e} == null) {{ return ""; }}',f'if ({e} is not {{ }} {u}) {{ return "n"; }}',f'if ({e} != null) {{ G.Total += {use(t,e)}.ToString().Length; }}',f'if ({e} == null || {use(t,e)} + "" == "zz") {{ return "z"; }}',f'if (string.IsNullOrEmpty({e}.{n1 if t==B else n2})) {{ return "e"; }}']))
    def item(m): return safe(m[1],exprs[m[0]],m[3])
    items=[item(m) for m in R.sample([m for m in mem if m is not vm],R.randint(0,min(3,len(mem)-1)))]
    e=exprs[vm[0]]; vu=use(vm[1],e)
    if R.random()<.12: vu=f'{e}.ToString()'
    if R.random()<.3: items.append(R.choice(['id','x.Name','x.Open','k','", "']))
    R.shuffle(items); items.insert(R.randint(0,len(items)),vu); it=[f'({s})' for s in items]
    g=R.randrange(9)
    if g==0: body.append('return "" + '+' + '.join(it)+';')
    elif g==1: body+=[f'object w{q} = {s};' for q,s in enumerate(items)]+['return "" + '+' + '.join(f'w{q}' for q in range(len(items)))+';']
    elif g==2: body.append('return string.Concat('+', '.join(s+' + ""' for s in it)+');')
    elif g==3: body+=[f'G.Use("" + {s}, k);' for s in it]+['return G.Text;']
    elif g==4: body+=['var text = new System.Text.StringBuilder();']+[f'text.Append({s});' for s in it]+['return text.ToString();']
    elif g==5: body.append('for (int i = 0; i < 2; i++) { G.Text = "" + '+' + '.join(it)+'; }'); body.append('return G.Text;')
    elif g==6: body.append('if (k < 5) { return "" + '+' + '.join(it)+'; }'); body.append('return id;')
    elif g==7: body.append('try { G.Text = "" + '+' + '.join(it)+'; } finally { G.Total++; }'); body.append('return G.Text;')
    else: body.append('return k switch { 7 => id, 1 => "" + '+' + '.join(it)+', _ => "o" };')
    sig=', '.join([f'{A} x']+[f'{t} {n}' for t,n,_ in par]+['string id','int k']); call=', '.join(['o']+[c for *_,c in par]+['"id"','1'])
    code+=f'''
public static class {X}
{{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Go({sig})
    {{
        '''+'\n        '.join(body)+'\n    }\n}\n'
    nm,t,h,_=vm; p='_'+nm.lower()
    src={'field':[f'Field("{A}.{nm}")'],'prop':[f'Field("{A}.{nm}")'],'method':[f'Field("{A}.{p}")'],'getter':[f'Field("{A}.{p}")'],'list':[f'Field("{A}.{nm}")'],'array':[f'Field("{A}.{nm}")'],'map':[f'Return("{A}.Find{nm}")'],'cond':[f'Field("{A}.{p}")']}[h][0]
    ok={'method':[f'{A}.Get{nm}',f'{A}.{p}'],'getter':[f'{A}.get_{nm}'],'list':[f'{A}.{nm}'],'array':[f'{A}.{nm}'],'map':[f'{A}.Find{nm}',f'{A}.{p}'],'cond':[f'{A}.Pick{nm}']}.get(h,[f'{A}.{nm}'])
    if exprs[nm]==nm.lower(): loc.append(f'argument {nm.lower()} of')
    if h=='list': ok+=['System.Collections.Generic.List']
    return f'        Null("F{i}", () => {{ var o = new {A}(); {X}.Go({call}); }}, {src}.AsKey()),',code,{'key':src,'locals':loc+ok,'body':' '.join(decl)+'\n'+sig+'\n'+'\n'.join(body)}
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
