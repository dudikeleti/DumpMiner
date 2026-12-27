import collections, glob, json, os, sys
runs = {}
for f in sorted(glob.glob(sys.argv[1] + '/*.json')):
    try:
        r = json.load(open(f))
    except Exception as e:
        print('unread', f, e)
        continue
    out = []
    for x in r['findings']:
        subs = ['Thread' if s['kind'].lower() == 'thread' else f"{s['kind']}:{s.get('id')}" for s in x['subjects']]
        out.append(f"{x['problem']} {x['confidence']} [{', '.join(subs)}] {'; '.join(e.get('state') or '' for e in [])}")
    runs[os.path.basename(f)[:-5]] = (collections.Counter(out), r)
print({k: sum(v[0].values()) for k, v in runs.items()})
keys = set().union(*(v[0] for v in runs.values()))
for d in sorted(k for k in keys if len({v[0][k] for v in runs.values()}) > 1 and 'NoTask' not in k and 'AsyncHelpers' not in k):
    print({n: v[0][d] for n, v in runs.items()}, d.replace('DumpMiner.CrashPrograms.Shapes.', ''))
    word = [w for w in d.split() if 'Shapes.' in w][:1]
    if word:
        w = word[0].split(':')[-1].rstrip(',]')
        for n, (c, r) in runs.items():
            for x in r['findings']:
                if any(w == s.get('id') for s in x['subjects']):
                    print('   ', n, x['confidence'], x['message'].get('text', '')[:300])
