import json, sys, time, urllib.request

model = sys.argv[1]
url = "http://127.0.0.1:11434/api/chat"

def chat(messages, fmt=None, tools=None, ctx=16384):
    body = {"model": model, "messages": messages, "stream": False, "think": False,
            "options": {"temperature": 0, "seed": 0, "num_ctx": ctx, "num_predict": 400}}
    if fmt is not None:
        body["format"] = fmt
    if tools is not None:
        body["tools"] = tools
    req = urllib.request.Request(url, data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    t = time.time()
    with urllib.request.urlopen(req, timeout=3600) as r:
        out = json.load(r)
    out["_wall"] = time.time() - t
    return out

def rates(o):
    pe = o.get("prompt_eval_count", 0); pd = o.get("prompt_eval_duration", 1) / 1e9
    ec = o.get("eval_count", 0); ed = o.get("eval_duration", 1) / 1e9
    return f"prompt {pe} tok in {pd:.0f}s ({pe/max(pd,1e-9):.1f} tok/s), output {ec} tok in {ed:.0f}s ({ec/max(ed,1e-9):.1f} tok/s), load {o.get('load_duration',0)/1e9:.0f}s, wall {o['_wall']:.0f}s"

# About 6k tokens of tool-output-like JSON.
frames = [f"Shop.Orders.Service{i}.Process{i % 7}(Shop.Orders.Order)" for i in range(40)]
groups = [{"threads": [i * 3 + j for j in range(3)], "state": "waiting", "frames": frames[i:i + 12]} for i in range(20)]
blob = json.dumps({"groups": groups, "types": [{"type": f"Shop.Catalog.Item{i}", "count": i * 37, "bytes": i * 4096} for i in range(60)]})
system = "You investigate .NET memory dumps. Answer with JSON only."
schema = {"type": "object", "properties": {"problem": {"type": "string", "enum": ["deadlock", "memory-leak", "none"]}, "why": {"type": "string"}}, "required": ["problem", "why"]}
msgs = [{"role": "system", "content": system}, {"role": "user", "content": "Tool results:\n" + blob + "\n\nWhich problem does this show? Keep why under 40 words."}]
a = chat(msgs, fmt=schema)
print("FIRST", rates(a)); print("ANSWER1", a["message"]["content"][:300])
msgs += [a["message"], {"role": "user", "content": "Now one more short tool result: {\"locks\": [{\"owner\": 4, \"waiters\": [7]}, {\"owner\": 7, \"waiters\": [4]}]}. Answer again."}]
b = chat(msgs, fmt=schema)
print("SECOND", rates(b)); print("ANSWER2", b["message"]["content"][:300])
tools = [{"type": "function", "function": {"name": "list_threads", "description": "List the threads of the open dump.", "parameters": {"type": "object", "properties": {"maxItems": {"type": "integer"}}, "required": []}}}]
c = chat([{"role": "user", "content": "A .NET process hangs. Look at its threads first."}], tools=tools, ctx=4096)
print("TOOLS", rates(c), json.dumps(c["message"].get("tool_calls"))[:300])
with open("notice.txt", "w") as f:
    f.write(f"{model}: first {rates(a)} | second {rates(b)} | tool_calls={'yes' if c['message'].get('tool_calls') else 'no'} | answer {a['message']['content'][:120]!r}")
