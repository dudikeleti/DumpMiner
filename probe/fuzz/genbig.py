# genbig.py <seed> <count> <out> <keys>: methods of thousands of statements, for the time that the search takes
import json, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
seed, N, out, keys = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
src = open(os.path.join(here, 'gen2.py'), encoding='utf-8').read()
g = {'R': random.Random(seed)}
exec(src[src.index("NS='"):src.index('def safe(')], g)
M, INT, NEW, chain, R = g['M'], g['INT'], g['NEW'], g['chain'], g['R']
tail = src[src.index("open(out,'w').write('''") + len("open(out,'w').write('''"):]
head = tail[:tail.index("'''+")]
rows, ms, ks = [], [], {}
for i, size in enumerate((300, 1000, 3000)):
    st = []
    for j in range(size):
        p, t = R.choice([('a', 'Node'), ('b', 'Order'), ('c', 'Customer')]); way = chain(t, R.randint(1, 3)); e = p + ''.join(m[0] for _, m in way); end = way[-1][1][1]
        form = R.randrange(4)
        if j == size * 2 // 3: st.append('t += d.Home.City.Length;')
        elif form == 0: st.append(f't += new Line {{ Note = "" + {j}, Count = t }}.Count;')
        elif form == 1: st.append(f'a.Count = t; b.Quantity = a.Count + {j % 7};')
        else: st.append(f't += {e}{R.choice(INT.get(end, [".GetHashCode()"]))};')
    rows.append(f'        Null(nameof(F{i}), () => {{ var d = G.C(); d.Home = null; F{i}(G.N(), G.O(), G.C(), d, 1); }}, Field("Customer.Home").AsKey()),')
    ms.append(f'    [MethodImpl(OnTheStack)]\n    private static int F{i}(Node a, Order b, Customer c, Customer d, int k)\n    {{\n        int t = 0;\n        ' + '\n        '.join(st) + '\n        return t;\n    }\n')
    ks[f'F{i}'] = {'key': 'Field("Customer.Home")', 'locals': [], 'body': '', 'wrong': []}
open(out, 'w', encoding='utf-8').write(head + '\n'.join(rows) + '\n    ];\n\n' + '\n'.join(ms) + '}\n')
json.dump(ks, open(keys, 'w'))
