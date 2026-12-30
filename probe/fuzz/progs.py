# progs.py <eval json> <tag>: the crash programs that are not named right; of those held out only how many
import json, sys
for c in json.load(open(sys.argv[1], encoding='utf-8'))['cases']:
    q = [x for x in c['crashes'] if not x['trap']]
    print(sys.argv[2], c['case'], 'right', sum(x['verdict'] == 'right' for x in q), 'of', len(q), 'followed', sum(bool(x['originFound']) for x in q), 'wrong', sum(x['verdict'] in ('wrong', 'other') for x in q), [(x['program'], x['verdict'], x['expression']) for x in q if not x['heldOut'] and x['verdict'] != 'right'],
          'held out not right', sum(x['heldOut'] and x['verdict'] != 'right' for x in q))
