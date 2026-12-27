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
def method(i):
    types=['Node','Order','Customer']; R.shuffle(types)
    params=[('a',types[0]),('b',R.choice(types)),('c',types[2])]
    vi=R.randrange(3); vp,vt=params[vi]
    path=chain(vt,R.randint(1,4))
    key=path[-1][1]; end=key[1]
    others=[x for x in params]
    avoid=(vp,path[0][1][0])
    pre=[]; keys_=[]
    # split the chain over locals
    cut=R.randint(0,len(path)) if R.random()<.6 else 0
    expr=vp
    for j,(t,m) in enumerate(path):
        expr+=m[0]
        if cut and j+1==cut:
            pre.append(f'{m[1] if m[1]!="string" else "string"} x = {expr};'); expr='x'
            if j+1==len(path): keys_.append('local variable x')
        elif R.random()<.12:
            pre.append(f'{m[1]} y{j} = {expr};'); expr=f'y{j}'
            if j+1==len(path): keys_.append(f'y{j}')
    n=R.randint(0,3)
    def s(k): return safe(k,params,avoid)
    for q in range(n):
        f=R.randrange(7)
        pre.insert(R.randint(0,len(pre)), [
          lambda: f'int i{q} = {s("int")} + k;', lambda: f'string s{q} = {s("str")};',
          lambda: f'if ({s("int")} > 1000 + k) {{ return "none"; }}', lambda: f'if ({s("str")} == null) {{ return {s("str")}; }}',
          lambda: f'G.Use({s("str")}, {s("int")});', lambda: f'for (int j{q} = 0; j{q} < k; j{q}++) {{ G.Total += {s("int")}; }}',
          lambda: f'G.Total += {s("int")};'][f]())
    u=R.random()
    isint = u<.45
    if isint: use=expr+R.choice(INT[end])
    elif end in('Node','string'): use=expr+R.choice(CALL[end])
    else:
        c=[m[0] for m in M[end] if m[1]=='string']; use=expr+(R.choice(c) if c else '.ToString()')
    loc=[f'i{q}' for q in range(n) if any(p.startswith(f'int i{q} ') for p in pre)]+[f's{q}' for q in range(n) if any(p.startswith(f'string s{q} ') for p in pre)]
    extra=[s('str') for _ in range(R.randint(0,2))]+[s('int') for _ in range(R.randint(0,2))]+loc
    R.shuffle(extra)
    form=R.randrange(9)
    at=R.randint(0,len(extra)); items=extra[:at]+[use]+extra[at:]
    if form==0: st='return "" + '+' + '.join(f'({x})' for x in items)+';'
    elif form==1: st='return $"'+' '.join('{'+x.replace('"a"','G.Key')+'}' for x in items)+'";'
    elif form==2: st='return string.Join(",", '+', '.join(items)+', k);'
    elif form==3: st=f'return G.Use({use}, {s("int")}) + {s("str")};' if not isint else f'return G.Use({s("str")}, {use}) + {s("str")};'
    elif form==4: st=f'return ({s("int")} > k ? {use} : {("k" if isint else s("str"))}) + "";'
    elif form==5: st=f'return G.Pass({("k" if not isint else s("int"))} + "", {use} + "") + {s("str")};'
    elif form==6: st=(f'return (k + {use} + {s("int")}).ToString();' if isint else f'return {use} + "";')
    elif form==7: st=f'if ({s("int")} >= {("0" if not isint else use)} | {(use+" == null") if not isint else "k > 0"}) {{ return {s("str")}; }} return "";'
    else: st=f'G.Text = {("" if not isint else chr(34)*2+" + ")}{use}; return G.Text;'
    body='\n        '.join(pre+[st])
    sig=', '.join(f'{t} {p}' for p,t in params)+', int k'
    # setup
    su=[f'var r{j} = {NEW[t]};' for j,(p,t) in enumerate(params)]
    o=f'r{vi}'
    for j,(t,m) in enumerate(path):
        if j==len(path)-1: su.append(m[3].format(o=o,v='null')+';')
        else: su.append(f'var v{j} = {NEW[m[1]]}; '+m[3].format(o=o,v=f'v{j}')+';'); o=f'v{j}'
    run=' '.join(su)+f' F{i}(r0, r1, r2, 1);'
    return f'''        Null(nameof(F{i}), () => {{ {run} }}, {key[2]}.AsKey()),''', f'''    [MethodImpl(OnTheStack)]
    private static string F{i}({sig})
    {{
        {body}
    }}
''', {'key':key[2],'locals':keys_,'body':body}
rows=[];ms=[];ks={}
for i in range(N):
    a,b,k=method(i); rows.append(a); ms.append(b); ks[f'F{i}']=k
open(out,'w').write('''using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;
namespace DumpMiner.CrashPrograms.Shapes;
public static class G
{
    public static int Total; public static string Text; public static string Key = "a";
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
