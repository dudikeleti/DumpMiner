# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Runs `analyze` on the same dumps again and again, and shows what a run that does not end is doing.

usage: stress.py <dumpminer.dll> <corpus> <program> <seconds>
"""

import collections
import concurrent.futures
import pathlib
import re
import subprocess
import sys
import time

TOOL, CORPUS, PROGRAM = sys.argv[1], pathlib.Path(sys.argv[2]), sys.argv[3]
END = time.time() + int(sys.argv[4])
LIMIT = 120
CASES = ["async-lock-leak.net11.0-runtime-async", "async-lock-leak.net11.0", "async-lock-leak.net11.0-runtime-async", "async-lock-leak.net10.0"]
RUNTIME = sorted(pathlib.Path("/usr/share/dotnet/shared/Microsoft.NETCore.App").glob("11.*"))[-1]


def shell(command: str, seconds: int = 300) -> str:
    try:
        done = subprocess.run(command, shell=True, capture_output=True, text=True, errors="replace", timeout=seconds, check=False)
        return done.stdout + done.stderr
    except subprocess.TimeoutExpired:
        return "(took too long)"


def show(client: int, case: str) -> None:
    # The command, and the engine process it reads the dump in.
    for pid in [client, *(int(child) for child in shell(f"pgrep -P {client}").split())]:
        show_process(pid, case)


def show_process(pid: int, case: str) -> None:
    dump = f"/tmp/hung-{pid}.dmp"
    print(f"::group::{case}, process {pid}", flush=True)
    print(shell(f"for t in /proc/{pid}/task/*; do echo $(cat $t/comm) $(cut -d' ' -f3,14,15 $t/stat) $(sudo cat $t/wchan) $(sudo cat $t/syscall); done; sleep 5; echo; for t in /proc/{pid}/task/*; do echo $(cat $t/comm) $(cut -d' ' -f3,14,15 $t/stat); done; ls -l /proc/{pid}/fd | grep -v /shared/ | grep -v /Release/; grep -i \"threads\\|rss\" /proc/{pid}/status; tr '\\0' ' ' < /proc/{pid}/cmdline"))
    print(shell(f"sudo gdb -p {pid} -batch -ex 'set pagination off' -ex 'thread apply all bt 60' 2>&1 | grep -v '^\\[New LWP\\|^warning'"))
    print(shell(f"sudo {RUNTIME}/createdump --withheap -f {dump} {pid} && sudo chmod a+r {dump}"))
    print(shell(f"dotnet {TOOL} threads {dump}"))
    listed = shell(f"dotnet {TOOL} threads {dump} --json")
    for thread in sorted(set(re.findall(r'"managedThreadId":\s*(\d+)', listed)), key=int)[:12]:
        print(shell(f"dotnet {TOOL} stack {dump} --thread {thread} --top 0"))
    print("::endgroup::", flush=True)


def work(number: int) -> list[tuple[str, object, float]]:
    results = []
    while time.time() < END:
        case = CASES[(number + len(results)) % len(CASES)]
        start = time.time()
        process = subprocess.Popen(["dotnet", TOOL, "analyze", str(CORPUS / case / "dump.dmp"), "--program", PROGRAM, "--json"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        try:
            process.communicate(timeout=LIMIT)
            code: object = process.returncode
        except subprocess.TimeoutExpired:
            show(process.pid, case)
            process.kill()
            out, err = process.communicate()
            print(f"stdout {len(out)} bytes, stderr: {err.decode(errors='replace')[-2000:]}", flush=True)
            code = "hung"
        results.append((case, code, time.time() - start))
    return results


with concurrent.futures.ThreadPoolExecutor(8) as pool:
    done = [result for results in pool.map(work, range(8)) for result in results]
times = sorted(seconds for *_, seconds in done)
print(collections.Counter((case, code) for case, code, _ in done))
print(f"{len(times)} runs: median {times[len(times) // 2]:.1f} s, longest {times[-1]:.1f} s")
sys.exit(any(code == "hung" for _, code, _ in done))
