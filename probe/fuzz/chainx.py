# chainx.py <keys> <reference eval json> <eval json>...: names in the chains of the other dumps that the chain of the reference, a whole dump of unoptimized code, does not have
import json,sys,re
k=json.load(open(sys.argv[1], encoding="utf-8")); S='DumpMiner.CrashPrograms.Shapes.'
def load(f): return {x['program'].split('.')[-1]:x for c in json.load(open(f, encoding="utf-8"))['cases'] for x in c.get('crashes') or []}
ref=load(sys.argv[2]); tot=odd=0; seen={}
for f in sys.argv[3:]:
    for p,x in load(f).items():
        r=set(ref.get(p,{}).get('named') or [])
        if not r or not x.get('named'): continue
        tot+=1
        extra=[q for q in x['named'] if q not in r]
        if extra: odd+=1; seen.setdefault((p,tuple(extra)),[]).append(f.split('/')[-1][:-5])
print('chains',tot,'with other names',odd,'distinct',len(seen))
for (p,e),fs in sorted(seen.items()): print(' ',p,[q.replace(S,'') for q in e],'| debug',[q.replace(S,'') for q in ref[p]['named']],'|',ref[p]['expression'],'|',fs[0],len(fs))
