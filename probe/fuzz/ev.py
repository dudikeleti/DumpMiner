import json,sys,re
e=json.load(open(sys.argv[1])); k=json.load(open(sys.argv[2])); n=r=s=0; bad=[]
for c in e['cases']:
    # A rule that failed names nothing, which reads as silence.
    for q in c.get('rules') or [{}]:
        if q=={} or q['ruleId']=='DM0001' and (q['outcome']!='found' or q['counts']['failures']): print('!! DM0001',sys.argv[3],c.get('status'),q.get('outcome'),str(c.get('error'))[:200])
    if c.get('failedSearches'): print('!! DM0001',sys.argv[3],'searches that ended with an error:',c['failedSearches'])
    for x in c.get('crashes') or []:
        m=x['program'].split('.')[-1]; key=re.search(r'"(.*)"',k[m]['key']).group(1).split('[')[0]; key={'Node.Map':'get_Item'}.get(key,key); n+=1
        named=x.get('named') or []
        # A helper's parameter says only where the value ended up.
        if k[m].get('helpers'): named=[q for q in named if not re.match(r'argument [stoz] of',q)]
        if not named: s+=1; continue
        g=re.sub(r'\.(\w+)$',r'.get_\1',key)
        if x.get('expression') in k[m].get('wrong',[]) or any(re.search(b,q) for b in k[m].get('bad',[]) for q in named): bad.append((m,x.get('expression'),named,k[m])); continue
        # Where every parameter that held the null is known, no other one may be named.
        if 'held' in k[m]:
            if any(q.startswith('argument ') and q not in k[m]['held'] for q in named): bad.append((m,x.get('expression'),named,k[m])); continue
            if any(q in k[m]['held'] for q in named): r+=1; continue
        # Of several calls of one method, the last one in the expression is the one named: by the number that it passes, or by a variable.
        last=re.findall(r'\b(?:[1-9]\d\d|[a-z]\d+x)\b',x.get('expression') or '') if 'last' in k[m] else []
        if last and last[-1] not in k[m]['last']: bad.append((m,x.get('expression'),named,k[m])); continue
        if any(key in q or g in q for q in named) or any(l in ' '.join(named) or 'captured '+l.split()[0] in named for l in k[m]['locals']): r+=1; continue
        bad.append((m,x.get('expression'),named,k[m]))
print(f"{sys.argv[3]}: {n} crashes, {r} right, {s} silent, {len(bad)} other")
# Every wrong name is printed, as many of them can be one difference in wording; what the program does, for the first ones.
for i,(m,x,named,kk) in enumerate(bad): print('  ',m,'named',x,named,'| key',kk['key'],kk['locals'],'' if i>=12 else '\n       '+kk['body'].replace('\n        ','\n       '))
