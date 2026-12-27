# Usage-like programs over generic stores, interfaces, delegates, base classes and static generics: each gives null at one place.
import random, sys, json
seed=int(sys.argv[1]); N=int(sys.argv[2]); out=sys.argv[3]; keys=sys.argv[4]
R=random.Random(seed*49979687)
NI='[MethodImpl(MethodImplOptions.NoInlining)] '
def ni(p): return NI if R.random()<p else ''
def case(i):
    E,F,S,IS,X=(f'{n}{i}' for n in ('Item','Tag','Store','IStore','X'))
    sealed=lambda p:'sealed ' if R.random()<p else ''
    code=f'''public {sealed(.7)}class {F} {{ public string Word = "w"; public int Rank {{ get; set; }} = 2; }}

public {sealed(.7)}class {E}
{{
    {"public long Stamp = 1;" if R.random()<.5 else ""}
    public string Id {{ get; init; }} = "i";
    public {F} Tag {{ get; set; }} = new();
    public int Count = 5;
    {ni(.4)}public {"virtual " if R.random()<.0 else ""}string Show() => Id + "!";
    {"public override string ToString() => Id;" if R.random()<.6 else ""}
}}
'''
    # ways that give an item: (declaration in the store, call on s, sources)
    k=R.randrange(12); g=ni(.75); names=R.sample(['Find','Get','Load','Best','Pick','Last'],3); a,b,c=names
    body={0:f'{g}public T {a}<T>(string id) where T : class => _all.TryGetValue(id, out object v) ? (T)v : null;',
     1:f'{g}public T {a}<T>(string id) where T : class => _all.GetValueOrDefault(id) as T;',
     2:f'{g}public static T {a}<T>(object any, string id) where T : class => any as T;',
     3:f'{g}public T {a}<T>(string id) {{ foreach (var p in _all) {{ if (p.Key == id) {{ return (T)p.Value; }} }} return default; }}',
     4:f'public Func<string, {E}> {a} = static id => id.Length > 9 ? new {E}() : null;',
     5:f'{g}public {E} {a}(string id) => _all.Count > 9 ? ({E})_all[id] : null;',
     6:f'{g}public TOut {a}<TIn, TOut>(TIn key) where TOut : class => key as TOut;',
     }
    q=k if k<7 else None
    if q is not None:
        decl=body[q]; call={0:f's.{a}<{E}>(id)',1:f's.{a}<{E}>(id)',2:f'{S}.{a}<{E}>(id, id)',3:f's.{a}<{E}>(id)',4:f's.{a}(id)',5:f's.{a}(id)',6:f's.{a}<string, {E}>(id)'}[q]; ok=[f'{S}.{a}'] if q!=4 else [f'{S}.<','<.ctor>','.cctor','Func<']; stype=S; extra=''
        store=f'public sealed class {S}\n{{\n    private readonly Dictionary<string, object> _all = new() {{ ["a"] = new {E}() }};\n    {decl}\n    {ni(.5)}public {E} Known(int k) => ({E})_all["a"];\n    {ni(.5)}public string Label(int k) => k + "L";\n}}\n'
        make=f'new {S}()'
    elif k in(7,8):
        stype=IS+'<'+E+'>'; store=f'public interface {IS}<T> where T : class {{ T {a}(string id); T Known(int k); string Label(int k); }}\n\npublic {sealed(.5)}class {S}<T> : {IS}<T> where T : class, new()\n{{\n    private readonly List<T> _all = [new()];\n    {g}public T {a}(string id) => _all.Count > 9 ? _all[id.Length] : null;\n    {ni(.5)}public T Known(int k) => _all[0];\n    {ni(.5)}public string Label(int k) => typeof(T).Name + k;\n}}\n'
        call=f's.{a}(id)'; make=f'new {S}<{E}>()'; ok=[f'{S}<T>.{a}',f'{IS}<T>.{a}']
    elif k in(9,10):
        stype=f'{S}Base'; store=f'public abstract class {S}Base {{ public abstract {E} {a}(string id); public virtual {E} Known(int k) => new(); {ni(.5)}public string Label(int k) => k + "L"; }}\n\npublic {sealed(.5)}class {S} : {S}Base\n{{\n    private {E} _none; public void Set({E} e) => _none = e;\n    {g}public override {E} {a}(string id) => _none;\n}}\n'
        call=f's.{a}(id)'; make=f'new {S}()'; ok=[f'{S}.{a}',f'{S}Base.{a}',f'{S}._none']
    else:
        stype=f'{S}<{E}>'; store=f'public sealed class {S}<T> where T : class, new()\n{{\n    private readonly Dictionary<string, T> _all = new() {{ ["a"] = new() }};\n    {g}public T {a}(string id) => _all.TryGetValue(id, out T v) ? v : null;\n    {ni(.5)}public T Known(int k) => _all["a"];\n    {ni(.5)}public string Label(int k) => _all.Count + "L";\n}}\n'
        call=f's.{a}(id)'; make=f'new {S}<{E}>()'; ok=[f'{S}<T>.{a}']
    def u(e): return R.choice([f'{e}.Id',f'{e}.Id',f'{e}.Tag.Word',f'{e}.Count',f'{e}.Show()',f'{e}.ToString()',f'{e}.Id.Length',f'{e}.Tag',f'{e}.Tag.Rank'])
    def fine(): return R.choice([f's.Known(k).Id','s.Known(k).ToString()','s.Label(k)','s.Label(k).Trim()','s.Known(k).Count','other.ToString()','other.Tag.Word','other?.Id','any.ToString()','id','k','", "','s.Known(k).Show()','other','any','show(k)','show(k).Trim()'])
    loc=[]; lines=[]; e=call
    r=R.random()
    if r<.4: lines.append(f'{E} item = {call};'); e='item'; loc=['item of']
    if R.random()<.3: lines.insert(R.randint(0,len(lines)),R.choice(['if (other == null) { return id; }','if (any == null || k > 5) { return ""; }','G.Text = other.Id;','string text = s.Label(k); if (text == null) { return id; } G.Text = text;',f'{E} known = s.Known(k); if (known is null) {{ return id; }} G.Text = known.Id;']))
    items=[fine() for _ in range(R.randint(0,3))]; items.insert(R.randint(0,len(items)),u(e)); it=[f'({x})' for x in items]; g2=R.randrange(8)
    if g2 in(0,1): lines.append('return "" + '+' + '.join(it)+';')
    elif g2==2: lines.append('return $"'+' '.join('{'+x+'}' for x in it if '"' not in x)+'";')
    elif g2==3: lines.append('return string.Concat('+', '.join(x+' + ""' for x in it)+');')
    elif g2==4: lines.append('return string.Join(", ", new object[] { '+', '.join(it)+' });')
    elif g2==5: lines+=['string all = "";']+[f'all += {x};' for x in it]+['return all;']
    elif g2==6: lines.append('return new System.Text.StringBuilder()'+''.join(f'.Append({x})' for x in it)+'.ToString();')
    else: lines.append('for (int i = 0; i < 2; i++) { G.Text = "" + '+' + '.join(it)+'; }'); lines.append('return G.Text;')
    code+='\n'+store+f'''
public static class {X}
{{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Go({stype} s, {E} other, object any, Func<int, string> show, string id, int k)
    {{
        '''+'\n        '.join(lines)+'\n    }\n}\n'
    src=f'Return("{ok[0]}")'
    return f'        Null("F{i}", () => {{ {stype} o = {make}; {X}.Go(o, new {E}(), 5, static n => n + "s", "id", 1); }}, {src}.AsKey()),',code,{'key':src,'locals':loc+ok,'body':store+'\n'+'\n'.join(lines)}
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
}
public sealed class FuzzShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }
    public FuzzShapes() => All =
    [
'''+'\n'.join(rows)+'\n    ];\n}\n\n'+'\n'.join(ms))
json.dump(ks,open(keys,'w'))
