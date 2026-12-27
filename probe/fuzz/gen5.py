import random, sys, json
seed=int(sys.argv[1]); N=int(sys.argv[2]); out=sys.argv[3]; keys=sys.argv[4]
R=random.Random(seed*104729)
W=['Size','Rate','Title','Owner','Start','End','Limit','Parts','Total','Next','Lines','Source','Target','Handler','Page','Block','Cover','Depth','Label','Order']
PLAIN={'int':'5','long':'6L','string':'"abc"','double':'1.5','byte':'(byte)3','bool':'true','Guid':'G.Id','DateTime':'G.Day','int[]':'[1, 2, 3]','List<string>':'["a", "b"]','object':'new object()','Uri':'G.Site','int?':'5'}
STR={'int':['{e}','({e} + k)','({e} % 7)'],'long':['{e}','({e} * 2)'],'string':['{e}','{e}.Length','{e}.Trim()','{e}.ToUpperInvariant()','({e} ?? "none")','{e}[k]','{e}.PadLeft(5)'],'double':['({e} > 1)','(int){e}'],
 'byte':['(int){e}'],'bool':['({e} ? "y" : "n")','{e}'],'Guid':['({e} == G.Id)'],'DateTime':['{e}.Year','{e}.Day'],'int[]':['{e}.Length','{e}[k]','{e}[0]'],'List<string>':['{e}.Count','{e}[k]','{e}.Contains("a")'],'object':['({e} == null)','{e}.GetHashCode()'],'Uri':['{e}.Host','{e}.Port'],'int?':['{e}.Value','{e}.HasValue','({e} ?? 3)']}
class T: pass
def members(i,c,kids):
    "the members of a class: plain ones and one per child, in random order"
    names=R.sample(W,R.randint(2,5)+len(kids)); ms=[]
    for j,nm in enumerate(names):
        if j<len(kids): ms.append((nm,kids[j],True))
        else: ms.append((nm,R.choice(list(PLAIN)),False))
    R.shuffle(ms); return ms
def case(i):
    depth=R.choice([1,1,2,2,3]); cs=[f'A{i}',f'B{i}',f'C{i}',f'D{i}'][:depth+1]
    decl=[]; acc={}; kinds={}; extra=[]
    mem={}
    for d,c in enumerate(cs):
        kids=[cs[d+1]] if d<depth else []
        if d<depth and R.random()<.6: kids.append(cs[d+1])      # a second one of the same type
        if d<depth-1 and R.random()<.3: kids.append(cs[d+2])
        mem[c]=members(i,c,kids)
        body=[]
        for nm,t,kid in mem[c]:
            f=R.choice(['field','prop','prop','getter','method','inl'] if kid else ['field','prop','prop'])
            form='one'
            if kid: form=R.choice(['one']*6+['array','list','box','pair'])
            ty={'one':t,'array':t+'[]','list':f'List<{t}>','box':f'Crate<{t}>','pair':f'Duo<{t}>'}[form]
            ix=R.choice(['0','1','k']) if form in('array','list') else ''
            tail={'one':'','array':f'[{ix}]','list':f'[{ix}]','box':'.Value','pair':R.choice(['.Left','.Right'])}[form]
            low='_'+nm.lower()
            if f=='field': body.append(f'public {ty} {nm};'); a=nm; real=nm
            elif f=='prop': body.append(f'public {ty} {nm} {{ get; set; }}'); a=nm; real=nm
            elif f=='getter': body.append(f'private {ty} {low}; public {ty} {nm} {{ get => {low}; set => {low} = value; }}'); a=nm; real=low
            else: body.append(f'private {ty} {low}; public {ty} {nm} {{ set => {low} = value; }} '+('[MethodImpl(MethodImplOptions.NoInlining)] ' if f=='method' else '')+f'public {ty} Get{nm}() => {low};'); a=f'Get{nm}()'; real=low
            acc[(c,nm)]=(a+tail,form,real,t,kid,tail)
        ints=[nm for nm,t,k in mem[c] if t=='int' ]; 
        body.append('public int Tag = 7;')
        body.append(('[MethodImpl(MethodImplOptions.NoInlining)] ' if R.random()<.4 else '')+f'public string Text() => "t" + Tag;')
        body.append('public int Quick() => Tag + 1;'); body.append('public string Fixed() => "f";')
        if R.random()<.4: body.append('public override string ToString() => "s" + Tag;')
        decl.append(f'public {"sealed " if R.random()<.7 else ""}class {c}\n{{\n    '+'\n    '.join(body)+'\n}')
    # the path to the one that is missing
    path=[]; c=cs[0]
    want=R.randint(1,depth)
    while len(path)<want:
        kids=[nm for nm,t,k in mem[c] if k]
        if not kids: break
        nm=R.choice(kids); path.append((c,nm)); c=acc[(c,nm)][3]
    end=c
    def make(c,o,out,lvl):
        for nm,t,k in mem[c]:
            a,form,real,t2,_,tail=acc[(c,nm)]
            if not k: out.append(f'{o}.{nm} = {PLAIN[t]};'); continue
            def one(tag):
                v=f'{o}_{nm}{tag}'.lower(); out.append(f'var {v} = new {t}();'); make(t,v,out,lvl+1); return v
            v={'one':lambda: one(''),'array':lambda: f'new {t}[] {{ {one("a")}, {one("b")} }}','list':lambda: f'new List<{t}> {{ {one("a")}, {one("b")} }}','box':lambda: f'new Crate<{t}> {{ Value = {one("")} }}','pair':lambda: f'new Duo<{t}> {{ Left = {one("a")}, Right = {one("b")} }}'}[form]()
            out.append(f'{o}.{nm} = {v};')
    su=['var x = new '+cs[0]+'();']; make(cs[0],'x',su,0)
    e='x'; o='x'
    for n,(c,nm) in enumerate(path):
        a,form,real,t,_,tail=acc[(c,nm)]; e+='.'+a
        if n==len(path)-1:
            if form=='one': su.append(f'{o}.{nm} = null;'); key=f'Field("{c}.{real}")'
            elif form in('array','list'): su.append((o+'.'+a).replace('[k]','[1]')+' = null;' if not a.startswith('Get') else ''); key=f'Element("{c}.{real}{tail.replace("k","1")}")'
            elif form=='box': key='Field("Crate<T>.Value")'; su.append(f'{o}.{a} = null;' if not a.startswith('Get') else '')
            else: key='Field("Duo<T>'+tail+'")'; su.append(f'{o}.{a} = null;' if not a.startswith('Get') else '')
            if a.startswith('Get') and form!='one': su.append(f'{o}.{a} = null;'.replace('[k]','[1]') if form in('array','list','box') else f'{o}.{a} = null;')
        else: o=o+'.'+a.replace('[k]','[1]')
    su=[s for s in su if s]
    seen=set(); su=[s for s in su if not (s in seen or seen.add(s))]
    bad='.'.join([e])
    # other expressions, which cannot fail
    def fine():
        c=cs[0]; p='x'
        for _ in range(R.randint(0,3)):
            kids=[nm for nm,t,k in mem[c] if k and not (p+'.'+acc[(c,nm)][0]==e or e.startswith(p+'.'+acc[(c,nm)][0]) and (p+'.'+acc[(c,nm)][0])==e)]
            if not kids: break
            nm=R.choice(kids); p+='.'+acc[(c,nm)][0]; c=acc[(c,nm)][3]
        if p==e or p.startswith(e+'.') or p.startswith(e+'['): return 'k'
        pl=[(nm,t) for nm,t,k in mem[c] if not k]
        if R.random()<.25 or not pl: return p+R.choice(['.Text()','.Quick()','.Tag','.Fixed()'])
        nm,t=R.choice(pl); return R.choice(STR[t]).format(e=p+'.'+nm)
    pl=[(nm,t) for nm,t,k in mem[end] if not k]
    def used(v):
        if R.random()<.3 or not pl: return v+R.choice(['.Text()','.Quick()','.Tag','.ToString()','.Fixed()'])
        nm,t=R.choice(pl); return R.choice(STR[t]).format(e=v+'.'+nm)
    # how it is written
    locs=[]; pre=[]; v=e; aux=''
    if R.random()<.3: pre.append(f'var it = {e};'); v='it'; locs.append('it of')
    elif len(path)>1 and R.random()<.4:
        a0=acc[path[0]][0]; pre.append(f'var own = x.{a0};'); v='own'+e[len('x.'+a0):]
    if R.random()<.3: pre.insert(R.randint(0,len(pre)),R.choice([f'G.Total += k;',f'G.Use("" + {fine()}, k);',f'if (k > 5) {{ return "" + {fine()}; }}',f'string head = "" + {fine()};']))
    head=[p for p in pre if 'head' in p]; u=used(v)
    f=R.randrange(16)
    if f==0: st=f'return "" + {fine()} + {u} + {fine()};'
    elif f==1: st=f'return $"{{{fine()}}}: {{{u}}}";'.replace('"abc"','G.Key')
    elif f==2: st=f'if (k > 0) {{ G.Text = "" + {u}; }} else {{ G.Text = "" + {fine()}; }} return G.Text;'
    elif f==3: st=f'if (k > 5) {{ G.Text = "" + {fine()}; }} else {{ G.Text = "" + {u}; }} return G.Text + {fine()};'
    elif f==4: st=f'string t = ""; for (int i = 0; i <= k; i++) {{ t += "" + {fine()} + {u}; }} return t;'
    elif f==5: st=f'try {{ G.Text = "" + {u}; }} finally {{ G.Total++; }} return G.Text;'
    elif f==6: st=f'Func<string> f = () => "" + {u} + {fine()}; return f();'
    elif f==7: st=f'return k switch {{ 0 => "" + {fine()}, 1 => "" + {u}, 2 => "" + {fine()}, _ => "z" }};'
    elif f==8: st=f'var w0 = {fine()}; var w1 = {u}; var w2 = {fine()}; return "" + w2 + w1 + w0;'
    elif f==9: st=f'var w0 = {u}; var w1 = {fine()}; return string.Concat("" + w0, "" + w1);'
    elif f==10: aux=f'\n    {"[MethodImpl(MethodImplOptions.NoInlining)] " if R.random()<.5 else ""}private static string Inner({end} item, int k) => "" + {used("item")} + k;'; st=f'return "" + {fine()} + Inner({v}, k);'; locs.append('argument item')
    elif f==11: aux=f'\n    {"[MethodImpl(MethodImplOptions.NoInlining)] " if R.random()<.5 else ""}private static {end} Pick({cs[0]} x, int k) => k > 7 ? null : {e};'; pre=[]; st=f'return "" + {used("Pick(x, k)")} + {fine()};'; locs+=['Pick']
    elif f==12: st=f'{end} last = null; for (int i = 0; i <= k; i++) {{ last = {v}; G.Total += last.Tag; }} return "" + {fine()} + last.Text();'; locs.append('last of')
    elif f==13: st=f'{v}.Tag {R.choice(["=","+="])} k; return "" + {fine()};'
    elif f==14: st=f'return {R.choice(["k > 0","k < 5","x.Tag > 3"])} ? "" + {u} : "" + {fine()};'
    else: st=f'G.Use("" + {fine()}, k); G.Use("" + {u}, k); G.Use("" + {fine()}, k); return G.Key;'
    if v=='it' and f==11: v=e
    body='\n        '.join(pre+[st])
    if '"' in ''.join([]) : pass
    code='\n\n'.join(decl)+f'''

public static class X{i}
{{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Go({cs[0]} x, int k)
    {{
        {body}
    }}{aux}
}}
'''
    return f'''        Null("F{i}", () => {{ {" ".join(su)} X{i}.Go(x, 1); }}, {key}.AsKey()),''',code,{'key':key,'locals':locs,'body':e+' of '+end+'\n'+'\n'.join(decl).replace('\n    ','\n   ')[:0]+body+aux}
rows=[];ms=[];ks={}
for i in range(N):
    a,b,k=case(i); rows.append(a); ms.append(b); ks[f'F{i}']=k
open(out,'w').write('''using System.Linq;
using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;
namespace DumpMiner.CrashPrograms.Shapes;
public static class G
{
    public static int Total; public static string Text; public static string Key = "a"; public static Guid Id = new("11111111-2222-3333-4444-555555555555"); public static DateTime Day = new(2020, 1, 2); public static Uri Site = new("http://a.b");
    [MethodImpl(MethodImplOptions.NoInlining)] public static string Use(string s, int i) => s + i;
}
public sealed class Crate<T> { public T Value { get; set; } }
public sealed class Duo<T> { public T Left; public T Right { get; set; } }
public sealed class FuzzShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }
    public FuzzShapes() => All =
    [
'''+'\n'.join(rows)+'\n    ];\n}\n\n'+'\n'.join(ms))
json.dump(ks,open(keys,'w'))
