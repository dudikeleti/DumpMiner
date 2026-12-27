import random, sys, json
seed=int(sys.argv[1]); N=int(sys.argv[2]); out=sys.argv[3]; keys=sys.argv[4]
R=random.Random(seed)
NS='DumpMiner.CrashPrograms.Shapes.'
# type -> [(access, result type, label, how to null: statement with {o})]
M={
'Node':[('.Next','Node','Field("Node.Next")','{o}.Next = {v}'),('.Prop','Node','Field("Node.Prop")','{o}.Prop = {v}'),
 ('.Nodes[1]','Node','Element("Node.Nodes[1]")','{o}.Nodes[1] = {v}'),('.List[1]','Node','Element("Node.List[1]")','{o}.List[1] = {v}'),
 ('.Pair.Left','Node','Field("Pair.Left")','{o}.Pair.Left = {v}'),('.Pair.Right','Node','Field("Pair.Right")','{o}.Pair.Right = {v}'),
 ('.Big.Ref','Node','Field("Big.Ref")','{o}.Big.Ref = {v}'),('.Name','string','Field("Node.Name")','{o}.Name = {v}'),
 ('.Map["a"]','Node','Element("Node.Map[a]")','{o}.Map["a"] = {v}'),('.Cust','Customer','Field("Node.Cust")','{o}.Cust = {v}'),('.Ord','Order','Field("Node.Ord")','{o}.Ord = {v}')],
'Customer':[('.Name','string','Field("Customer.Name")','{o}.Name = {v}'),('.Home','Address','Field("Customer.Home")','{o}.Home = {v}'),
 ('.Parent','Customer','Field("Customer.Parent")','{o}.Parent = {v}'),('.Orders[0]','Order','Element("Customer.Orders[0]")','{o}.Orders[0] = {v}')],
'Address':[('.City','string','Field("Address.City")','{o}.City = {v}'),('.Street','string','Field("Address.Street")','{o}.Street = {v}'),('.Country','Country','Field("Address.Country")','{o}.Country = {v}')],
'Country':[('.Code','string','Field("Country.Code")','{o}.Code = {v}')],
'Order':[('.Customer','Customer','Field("Order.Customer")','{o}.Customer = {v}'),('.Lines[1]','Line','Element("Order.Lines[1]")','{o}.Lines[1] = {v}')],
'Line':[('.Note','string','Field("Line.Note")','{o}.Note = {v}'),('.Product','Product','Field("Line.Product")','{o}.Product = {v}')],
'Product':[('.Title','string','Field("Product.Title")','{o}.Title = {v}')],
}
INT={'Node':['.Count','.Small','.Short'],'Customer':['.Level'],'Address':['.City.Length'],'Country':['.Code.Length'],'Order':['.Quantity'],'Line':['.Count'],'Product':['.Stock'],'string':['.Length']}
CALL={'Node':['.Title()','.Plain()','.Self().Name'],'Customer':['.ToString()'],'string':['.Trim()','.ToUpperInvariant()','.Substring(1)','.Replace("a", "b")'],'Address':['.ToString()'],'Country':['.ToString()'],'Order':['.ToString()'],'Line':['.ToString()'],'Product':['.ToString()']}
NEW={'Node':'G.N()','Customer':'G.C()','Address':'G.A()','Country':'G.K()','Order':'G.O()','Line':'G.L()','Product':'G.P()','string':'"abc"'}
def chain(t,k,last=None):
    "k members from type t; the last must be of a type that can be used"
    path=[]
    for i in range(k):
        ms=M.get(t)
        if not ms: break
        if i<k-1: ms=[m for m in ms if m[1]!='string'] or ms
        m=R.choice(ms); path.append((t,m)); t=m[1]
        if t=='string': break
    return path
def safe(kind, params, avoid):
    "an int or string expression that cannot crash, from a parameter that is full"
    p,t=R.choice(params)
    path=chain(t,R.randint(0,2))
    if path and p==avoid[0] and path[0][1][0]==avoid[1]: path=[]
    e=p+''.join(m[0] for _,m in path); t=path[-1][1][1] if path else t
    if kind=='int': return e+R.choice(INT[t])
    if t=='string': return e+R.choice(['',R.choice(CALL['string'])])
    return e+R.choice(CALL[t]) if t in('Node','string') else e+R.choice([m[0] for m in M[t] if m[1]=='string'] or ['.ToString()'])

BCLSTR=[('string.Join(",", {e}.Split(\',\'))',0),('int.Parse({e})',1),('string.Concat("p", {e}.Trim(), {s})',0),('new Uri({e})',1),('Convert.FromBase64String({e}).Length',1),
 ('System.Text.Encoding.UTF8.GetBytes({e}).Length',1),('G.Dict[{e}]',1),('G.Dict.ContainsKey({e})',1),('{s}.Contains({e})',1),('{s}.StartsWith({e})',1),('{s}.IndexOf({e})',1),('System.IO.Path.Combine({s}, {e})',1),
 ('DateTime.Parse({e}).Year',1),('string.Compare({s}, {e}.Substring(1))',0),('new System.Text.StringBuilder({s}).Append({e}.Length)',0),('{s}.Replace({e}, "x")',1),('{e}.Split(\' \').Length',0),('string.Format({e}, k)',1),('{e}.EndsWith("a")',0),('{e}[k]',0),('{e}.CompareTo({s})',0),('{e}.PadLeft(5)',0),('{e}.Equals({s})',0),('{e}.GetHashCode()',0)]
def method(i):
    types=['Node','Order','Customer']; R.shuffle(types)
    params=[('a',types[0]),('b',R.choice(types)),('c',types[2])]
    vi=R.randrange(3); vp,vt=params[vi]
    kind='Null'
    def s(k): return safe(k,params,(vp,None))
    form=R.randrange(14)
    pre=[]; locs=[]; aux=''
    su=[f'var r{j} = {NEW[t]};' for j,(p,t) in enumerate(params)]
    # a chain, its last member null, from object o of type t in setup
    def nullify(o,path,tag):
        out=[]
        for j,(t,m) in enumerate(path):
            if j==len(path)-1: out.append(m[3].format(o=o,v='null')+';')
            else: out.append(f'var {tag}{j} = {NEW[m[1]]}; '+m[3].format(o=o,v=f'{tag}{j}')+';'); o=f'{tag}{j}'
        return out
    def usage(e,end):
        if R.random()<.45: return e+R.choice(INT[end]),'int'
        if end=='string':
            f,arg=R.choice(BCLSTR); return f.format(e=e,s=s('str')),('arg' if arg else 'str')
        if end=='Node': return e+R.choice(CALL[end]),'str'
        c=[m[0] for m in M[end] if m[1]=='string']; return e+(R.choice(c) if c else '.ToString()'),'str'
    path=chain(vt,R.randint(1,3)); 
    avoid=(vp,path[0][1][0])
    def s(k): return safe(k,params,avoid)
    key=path[-1][1]; end=key[1]; e=vp+''.join(m[0] for _,m in path)
    if form<=3:   # plain with library calls
        su+=nullify(f'r{vi}',path,'v'); u,k_=usage(e,end)
        if k_=='arg': kind='NullArgument'
        st=R.choice([f'return {s("str")} + {u} + {s("int")};',f'var t = {u}; G.Use({s("str")}, {s("int")}); return t + "";',f'return $"{{{s("str")}}}: {{{u}}}";',f'G.Use({s("str")}, k); return "" + {u};',f'return new Line {{ Note = {s("str")}, Count = {s("int")}, Product = new Product {{ Title = "" + {u} }} }}.Note;'])
    elif form<=6: # a loop over elements, one of which lacks something
        coll,et=R.choice([('Nodes','Node'),('List','Node')]) if vt=='Node' else (('Lines','Line') if vt=='Order' else ('Orders','Order'))
        path=chain(et,R.randint(1,2)); key=path[-1][1]; end=key[1]
        idx='0' if coll=='Orders' else str(R.randint(0,2))
        su.append(f'var el = {NEW[et]}; r{vi}.{coll}[{idx}] = el;'); su+=nullify('el',path,'v')
        e='item'+''.join(m[0] for _,m in path); avoid=(vp,'.'+coll); u,k_=usage(e,end)
        if k_=='arg': kind='NullArgument'
        if form==4: st=f'string t = ""; foreach ({et} item in {vp}.{coll}) {{ '+R.choice(['',f'if ({s("int")} > 1000) {{ continue; }} ',f'G.Total += {s("int")}; '])+f't += {u}; }} return t + {s("str")};'
        elif form==5: st=f'int t = 0; for (int i = 0; i < 3; i++) {{ {et} item = {vp}.{coll}[i]; t += ("" + {u}).Length + {s("int")}; }} return t + "";'
        else: st=f'return string.Join(",", {vp}.{coll}.{R.choice(["Select","OrderBy","GroupBy","OrderByDescending"])}(item => "" + {u})) + {s("str")};'
    elif form<=8: # a small method that may be compiled into this one
        su+=nullify(f'r{vi}',path,'v'); cut=R.randint(0,len(path)); mid=path[cut-1][1][1] if cut else vt
        pe=vp+''.join(m[0] for _,m in path[:cut]); ie='q'+''.join(m[0] for _,m in path[cut:])
        locs.append('argument q'); keep=params; params=[('q',mid)] if mid!='string' else params
        if R.random()<.5: u=ie+R.choice(INT[end])
        else: u=ie+R.choice(CALL.get(end) or ['.ToString()'])
        params=keep
        aux=f'    private static string H{i}({mid} q, int z) => "" + {u}{R.choice([""," + z"," + q"])};\n'
        st=f'return {s("str")} + H{i}({pe}, {s("int")}) + {s("str")};'
    elif form==9: # checks of something else before
        su+=nullify(f'r{vi}',path,'v'); u,k_=usage(e,end)
        if k_=='arg': kind='NullArgument'
        o=R.choice(params)[0]
        st=R.choice([f'if ({o} is null) {{ return ""; }} string t = {s("str")} ?? "z"; return t + {u};',f'string t = {s("str")} is {{ Length: > 100 }} long1 ? long1 : {s("str")}; return "" + {u} + t;',f'var t = {o} ?? throw new ArgumentException("x"); return "" + {u} + t.ToString().Length;'])
    elif form==10: # a store
        su+=nullify(f'r{vi}',path,'v')
        lhs={'Node':[('.Count','int'),('.Name','str'),('.Money','int')],'Customer':[('.Name','str'),('.Level','int')],'Address':[('.City','str'),('.Street','str')],'Country':[('.Code','str')],'Order':[('.Quantity','int')],'Line':[('.Note','str'),('.Count','int')],'Product':[('.Title','str'),('.Stock','int')]}
        if end=='string': u,k_=usage(e,end); st=f'return "" + {u};'; kind='NullArgument' if k_=='arg' else 'Null'
        else:
            f,t=R.choice(lhs[end]); st=f'{e}{f} {R.choice(["=","+="])} {s(t)}; return {s("str")};'
    elif form==11: # a captured variable
        su+=nullify(f'r{vi}',path,'v'); locs.append('held'); u,k_=usage('held',end)
        if k_=='arg': kind='NullArgument'
        st=f'var held = {e}; Func<int, string> f = z => z + "" + {u}; return f({s("int")}) + {s("str")};'.replace('+ {u}','+ '+u)
        if ' k)' in u or '[k]' in u: pass
    elif form==12: # two that could be it
        su+=nullify(f'r{vi}',path,'v'); u,k_=usage('x',end); locs.append('variable x')
        if k_=='arg': kind='NullArgument'
        w=R.choice([p for p,_ in params]); st=f'var x = {e}; var y = {w}.{"Self()" if dict(params)[w]=="Node" else "ToString()"}; for (int i = 0; i < 2; i++) {{ G.Total += {s("int")}; }} G.Use(y + "", {s("int")}); return "" + {u} + {s("str")} + y;'
    else: # a static field and a ternary
        su+=nullify(f'r{vi}',path,'v'); u,k_=usage(e,end)
        if k_=='arg': kind='NullArgument'
        st=f'string t = k > 0 ? "" + {u} : {s("str")}; G.Text = t + G.Key; return G.Text;'
    sig=', '.join(f'{t} {p}' for p,t in params)+', int k'
    run=' '.join(su)+f' F{i}(r0, r1, r2, 1);'
    return f"""        {kind}(nameof(F{i}), () => {{ {run} }}, {key[2]}.AsKey()),""", f"""    [MethodImpl(OnTheStack)]
    private static string F{i}({sig})
    {{
        {st}
    }}
{aux}""", {'key':key[2],'locals':locs,'body':st+aux}
rows=[];ms=[];ks={}
for i in range(N):
    a,b,k=method(i); rows.append(a); ms.append(b); ks[f'F{i}']=k
open(out,'w').write('''using System.Linq;
using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;
namespace DumpMiner.CrashPrograms.Shapes;
public static class G
{
    public static Dictionary<string, int> Dict = new() { ["a"] = 1 }; public static int Total; public static string Text; public static string Key = "a";
    [MethodImpl(MethodImplOptions.NoInlining)] public static string Use(string s, int i) => s + i;
    public static string Pass(string s, string t) => t.Length > 100 ? s : s + t;
    static readonly Product s_p = new() { Title = "pt", Stock = 3 };
    static readonly Country s_k = new() { Code = "kc" };
    static readonly Address s_a = new() { City = "ac", Street = "as", Country = s_k };
    static readonly Line s_l = new() { Note = "ln", Product = s_p, Count = 2 };
    static readonly Customer s_c = Fill(new Customer { Address = s_a });
    static readonly Order s_o = new() { Customer = s_c, Lines = [s_l, s_l, s_l], Quantity = 4 };
    static readonly Node s_n = Link(new Node());
    static Customer Fill(Customer c) { c.Name = "cn"; c.Home = s_a; c.Parent = s_c ?? c; c.Level = 3; c.Orders.Add(s_o); return c; }
    static Node Link(Node n) { var f = s_n ?? n; n.Name = "nn"; n.Next = f; n.Prop = f; n.Nodes = [f, f, f]; n.List = [f, f, f]; n.Pair.Left = f; n.Pair.Right = f; n.Big.Ref = f; n.Map["a"] = f; n.Cust = C(); n.Ord = O(); n.Count = 5; n.Small = 1; n.Short = 2; return n; }
    static G() { s_c.Orders[0] = s_o; }
    public static Node N() => Link(new Node());
    public static Customer C() => Fill(new Customer { Address = s_a });
    public static Address A() => new() { City = "ac", Street = "as", Country = s_k };
    public static Country K() => new() { Code = "kc" };
    public static Order O() => new() { Customer = s_c, Lines = [s_l, s_l, s_l], Quantity = 4 };
    public static Line L() => new() { Note = "ln", Product = s_p, Count = 2 };
    public static Product P() => new() { Title = "pt", Stock = 3 };
}
public sealed class FuzzShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }
    public FuzzShapes() => All =
    [
'''+'\n'.join(rows)+'\n    ];\n\n'+'\n'.join(ms)+'}\n')
json.dump(ks,open(keys,'w'))
