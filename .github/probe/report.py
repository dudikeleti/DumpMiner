"""Turns one investigation document into a GitHub notice (logs and artifacts can't be read from the sandbox)."""
import json
import sys

case, model, path = sys.argv[1], sys.argv[2], sys.argv[3]
try:
    d = json.load(open(path, encoding="utf-8"))
except Exception as ex:  # noqa: BLE001
    print(f"::notice title=investigate {model} {case}::no document: {ex}")
    sys.exit(0)

lines = [f"status={d.get('status')} rules={d.get('rulesVerdict', {}).get('kind')}"]
c = d.get("conclusion")
if c:
    subjects = ", ".join(f"{s.get('kind')}:{s.get('id') or s.get('name')}" for s in c.get("subjects", []))
    dg = c.get("downgrade")
    lines.append(f"conclusion={c.get('kind')} problem={c.get('problem')} subjects=[{subjects}] disagrees={c.get('disagreesWithRules')}")
    if dg:
        lines.append(f"downgrade={dg.get('code')}: {dg.get('message')}")
    lines.append("summary=" + c.get("summary", {}).get("text", "")[:300])
alts = d.get("alternatives") or []
lines.append("alternatives=" + "; ".join(f"{a.get('problem')}/{a.get('status')}" for a in alts))
steps = d.get("steps") or []
lines.append("steps=" + " | ".join(
    f"{s.get('observationId')}:{s.get('tool')}{json.dumps(s.get('arguments'), separators=(',', ':')) if s.get('origin') == 'model' else ''}"
    f"{'!' + str(s.get('error')) if s.get('error') else ''}" for s in steps))
st = d.get("statements") or []
lines.append(f"statements={len(st)} rejected={sum(1 for s in st if s.get('verified') is False)}")
if d.get("error"):
    lines.append(f"error={d['error'].get('code')}: {d['error'].get('message')}")
u = d.get("usage") or {}
t = d.get("timing") or {}
sent = d.get("sent") or {}
lines.append(f"usage in={u.get('inputTokens')} out={u.get('outputTokens')} requests={sent.get('requests')} chars={sent.get('characters')}")
lines.append(f"timing total={t.get('totalMs')} model={t.get('modelMs')} tools={t.get('toolsMs')} ms")
text = "%0A".join(l.replace("%", "%25").replace("\r", "").replace("\n", " ") for l in lines)
print(f"::notice title=investigate {model} {case}::{text}")
