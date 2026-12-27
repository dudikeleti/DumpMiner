# samex.py <keys json> <eval json>... : programs whose right answers name different expressions in different builds or dumps, after each
# local variable that is set once, and each parameter of a helper called once, is replaced by what it is set to
import json,sys,re,collections
k=json.load(open(sys.argv[1])); by=collections.defaultdict(lambda: collections.defaultdict(list)); total=0
def split(s):
    out=[''];d=0
    for c in s:
        if c in '([{<': d+=1
        if c in ')]}>': d-=1
        if c==',' and d==0: out.append('')
        else: out[-1]+=c
    return [o.strip() for o in out]
def inside(s,i):
    d=1;j=i
    while j<len(s) and d:
        d+=(s[j]=='(')-(s[j]==')'); j+=1
    return s[i:j-1]
def sets_of(body):
    sets=collections.defaultdict(list)
    for m in re.finditer(r'(?:^|(?<=[\s({;}]))([\w.]+(?:<[^;=()]*>)?(?:\[\])*\??) (\w+) = ([^;]*);',body):
        if m.group(1) not in ('return','in','else'): sets[m.group(2)].append(m.group(3))
    for m in re.finditer(r'foreach \(([\w<>\[\],. ]+) (\w+) in ',body): sets[m.group(2)].append(inside(body,m.end())+'.each')
    for m in re.finditer(r'static [\w<>\[\],?]+ (\w+)(?:<\w+>)?\(',body):
        ps=split(inside(body,m.end())); calls=[c for c in re.finditer(r'\b'+m.group(1)+r'(?:<[^()]*?>)?\(',body) if c.start()!=body.find(m.group(1),m.start())]
        if len(calls)!=1: continue
        a=split(inside(body,calls[0].end()))
        for i,p in enumerate(ps):
            if i<len(a) and ' ' in p: sets[p.split('=')[0].split()[-1]].append(a[i])
    return sets
def expand(e,sets):
    for _ in range(9):
        n=re.sub(r'(?<![\w.])([a-zA-Z_]\w*)(?![\w(])',lambda m: '('+sets[m.group(1)][0]+')' if len(sets.get(m.group(1),[]))==1 and sets[m.group(1)][0]!=m.group(1) else m.group(1),e)
        if n==e or len(n)>3000: break
        e=n
    return re.sub(r'[\s()!?]|\bas \w+|this\.|<[\w<>,\[\]. ]*>|\.Invoke\b|^[A-Z]\w*\.','',e)
for f in sys.argv[2:]:
    try: e=json.load(open(f))
    except Exception: continue
    for c in e.get('cases',[]):
        for x in c.get('crashes') or []:
            if not x.get('named'): continue
            total+=1; p=x['program'].split('.')[-1]; by[p][expand(x.get('expression') or '',sets_of(k[p]['body']))].append((f.split('/')[-1].replace('.json',''),x.get('expression')))
bad=[(p,d) for p,d in sorted(by.items()) if len(d)>1]
print(f"same: {len(by)} programs, {total} names, {len(bad)} differ")
for p,d in bad[:14]:
    print('  ',p,' | '.join(f"{v[0][1]} x{len(v)} {v[0][0] if len(v)<4 else ''}" for e,v in sorted(d.items(),key=lambda t:-len(t[1])))[:600])
