# dist.py <eval json> <framework> <heap or mini> <os> [sum file]: how many of each kind the engine names in one dump, against the floors of the tests
import json, os, re, sys
src = open('tests/DumpMiner.Corpus.Tests/FaultingValueTests.cs', encoding='utf-8-sig').read()
def table(name):
    body = re.search(r'double Origin\)> ' + name + r' = new\(StringComparer\.Ordinal\)\s*\{(.*?)\n    \};', src, re.S).group(1)
    r = {}
    for k, s, a, b in re.findall(r'\["([^"]+)"(?: \+ (\w+))?\] = \((.+?), ([0-9.]+)\),', body):
        if '?' in a: w, l = re.findall(r'0\.\d+', a); a = w if sys.argv[4] == 'w' else l
        r[k + {'Mixed': 'MixedShapes', 'PassedOn': 'PassedOnShapes', '': ''}[s]] = (float(a), float(b))
    return r
f, kind, system = sys.argv[2:5]
names = ['FloorsWithoutTheHeap'] if kind == 'mini' else ['Floors'] if system == 'u' or f.startswith('net11') else ['FloorsWithPartOfTheCode', 'Floors'] if f == 'net10.0' else ['FloorsWithoutMaps', 'FloorsWithPartOfTheCode', 'Floors']
tables = [table(n) for n in names]
for c in json.load(open(sys.argv[1], encoding='utf-8'))['cases']:
    scenario = c['case'].split('.')[0]; kinds = {}
    for q in c.get('rules') or [{}]:
        if q == {} or q['ruleId'] == 'DM0001' and (q['outcome'] != 'found' or q['counts']['failures']): print('!! DM0001', f, kind, scenario, c.get('status'), q.get('outcome'))
    for x in c['crashes']:
        if x['trap']: continue
        s = x['program'].split('.')[0]; k = f'{scenario}.{s}' if s in ('MixedShapes', 'PassedOnShapes') else scenario
        q = kinds.setdefault(k, [0, 0, 0, 0]); q[0] += 1; q[1] += x['verdict'] == 'right'; q[2] += bool(x['originFound']); q[3] += x['verdict'] == 'wrong'
    for k, (n, right, origin, wrong) in kinds.items():
        a, b = next((t[k.replace('debug-moved', 'debug')] for t in tables if k.replace('debug-moved', 'debug') in t), (1, 1))
        print('dist', f, kind, k, 'right', right, 'origin', origin, 'of', n, 'floor', a, b, 'BELOW' if right < a * n or origin < b * n else '', 'WRONG %d' % wrong if wrong else '')
