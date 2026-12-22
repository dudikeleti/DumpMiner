"""Runs the command-line tool on a folder of corpus dumps and compares two such runs.

run      <tool.dll> <corpus> <out> [--deep name,name]   analyze on every dump, every command on the deep ones
compare  <left> <right>                                 what differs, grouped by command and JSON path
"""
import collections, concurrent.futures, json, os, pathlib, re, subprocess, sys, time

DEEP = [
    ("info", []), ("modules", []), ("memory", []), ("retained", []), ("threads", []), ("locks", []), ("types", []),
    ("handles", []), ("finalizer", []), ("segments", []), ("strings", []), ("sync-blocks", []), ("verify-heap", []),
    ("exceptions", []), ("threadpool", []), ("timers", []), ("async", []), ("runtime", []), ("reproduce", []),
    ("objects", ["--min-bytes", "20000"]), ("decompile", ["System.Threading.Tasks.Task"]),
]


def call(tool, dump, command, extra, target):
    started = time.monotonic()
    output = [] if command in ("info", "modules") else ["--output", str(target)]
    done = subprocess.run(["dotnet", tool, command, str(dump), *extra, "--json", *output],
                          capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=900)
    if not output:
        target.write_text(done.stdout, encoding="utf-8")
    return done.returncode, time.monotonic() - started, (done.stderr or "").strip()[-300:]


def run(tool, corpus, out, deep):
    out.mkdir(parents=True, exist_ok=True)
    jobs = []
    for dump in sorted(corpus.rglob("dump.dmp")):
        name = dump.parent.name
        jobs.append((name, dump, "analyze", []))
        if name in deep:
            jobs += [(name, dump, command, extra) for command, extra in DEEP]
    codes = {}
    seconds = collections.Counter()
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        futures = {pool.submit(call, tool, dump, command, extra, out / f"{name}.{command}.json"): (name, command)
                   for name, dump, command, extra in jobs}
        for future in concurrent.futures.as_completed(futures):
            name, command = futures[future]
            code, took, error = future.result()
            codes[f"{name}.{command}"] = code
            seconds[command] += took
            if code != 0:
                print(f"exit {code} {name} {command}: {error}", flush=True)
    (out / "exit-codes.json").write_text(json.dumps(codes, indent=1, sort_keys=True))
    print("seconds per command:", dict(seconds.most_common()))
    # The stack of the thread that analyze's first finding is about is part of its evidence; the whole stacks of the
    # deep dumps come from the threads list.
    for name in deep:
        listing = out / f"{name}.threads.json"
        if not listing.exists():
            continue
        document = json.loads(listing.read_text(encoding="utf-8"))
        ids = [g["threads"][0]["managedThreadId"] for g in document.get("groups", []) if g.get("threads")][:4]
        for thread in ids:
            code, _, error = call(tool, corpus / name / "dump.dmp", "stack", ["--thread", str(thread), "--top", "0"], out / f"{name}.stack-{thread}.json")
            if code != 0:
                print(f"exit {code} {name} stack {thread}: {error}", flush=True)


# What says where and when the tool ran, not what the dump holds.
VOLATILE = re.compile(r"(\.timing\.|elapsed|duration|Milliseconds|generatedAt|\.tool\b|dacPath|\.dac\b|lookupNotes|dacNotes|symbolNotes|\.dump\.path)", re.I)


def flatten(value, path, into):
    if isinstance(value, dict):
        for key, item in value.items():
            flatten(item, f"{path}.{key}", into)
    elif isinstance(value, list):
        into[path + ".#"] = len(value)
        for index, item in enumerate(value):
            flatten(item, f"{path}[{index}]", into)
    else:
        into[path] = value


def normal(value):
    if not isinstance(value, str):
        return value
    value = value.replace("\\", "/")
    return re.sub(r"[^\s'\"]*/linux-corpus/", "<corpus>/", value)


def load(folder, file):
    into = {}
    flatten(json.loads((folder / file).read_text(encoding="utf-8")), "", into)
    return {k: normal(v) for k, v in into.items() if not VOLATILE.search(k)}


def compare(left, right):
    files = sorted({p.name for p in left.glob("*.json")} | {p.name for p in right.glob("*.json")})
    groups = collections.defaultdict(list)
    same = collections.Counter()
    different = collections.Counter()
    for file in files:
        command = file.rsplit(".", 2)[1] if file != "exit-codes.json" else "exit-codes"
        command = re.sub(r"-\d+$", "", command)
        if not (left / file).exists() or not (right / file).exists():
            print("only on one side:", file, "left" if (left / file).exists() else "right")
            continue
        a, b = load(left, file), load(right, file)
        changed = [k for k in sorted(set(a) | set(b)) if a.get(k, "<none>") != b.get(k, "<none>")]
        (different if changed else same)[command] += 1
        for key in changed:
            groups[command, re.sub(r"\[\d+\]", "[]", key)].append((file, key, a.get(key, "<none>"), b.get(key, "<none>")))
    print("command        same  different")
    for command in sorted(set(same) | set(different)):
        print(f"{command:14} {same[command]:4}  {different[command]:4}")
    for (command, path), rows in sorted(groups.items(), key=lambda g: (g[0][0], -len(g[1]))):
        print(f"\n{command} {path}: {len(rows)} in {len({r[0] for r in rows})} files")
        for file, key, a, b in rows[:3]:
            print(f"   {file} {key}\n      left : {str(a)[:220]}\n      right: {str(b)[:220]}")


if __name__ == "__main__":
    if sys.argv[1] == "run":
        deep = sys.argv[6].split(",") if len(sys.argv) > 6 else []
        run(sys.argv[2], pathlib.Path(sys.argv[3]), pathlib.Path(sys.argv[4]), deep)
    else:
        compare(pathlib.Path(sys.argv[2]), pathlib.Path(sys.argv[3]))
