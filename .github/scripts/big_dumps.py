# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Measures DumpMiner on large dumps for the big dumps workflow, and checks the results.

  big_dumps.py run --name NAME --results FILE --stdout FILE [--max-seconds S] [--max-private-mb M] [--status complete] -- COMMAND...
      Runs the command and records its time, its peak private memory and its peak mapped temporary files.
  big_dumps.py idle --name NAME --results FILE --dump DUMP [--max-private-mb M] -- ENGINE...
      Starts the engine (docs/engine.md), analyses the dump in it and records the private memory that the engine keeps
      while it waits for the next request.
  big_dumps.py evaluation FILE [--analysis FILE]
      Checks an evaluation report (dumpminer eval --json): every case analysed completely, every expected finding found,
      no finding with the wrong subjects or an unexpected problem. With the analysis report of the same dump, it also
      prints what each rule that missed concluded and found.
  big_dumps.py check --results FILE
      Fails when a recorded command failed or passed a limit.

Private memory is the RssAnon of the command's processes, summed and sampled four times a second. The maximum resident
set would also count the dump's pages that the operating system caches, which grow with the dump and cost the command
nothing. Mapped temporary files are DumpMiner's large arrays paged out to its temporary folder.
"""

import argparse
import json
import os
import subprocess
import sys
import time

SAMPLE_SECONDS = 0.25
# The engine gives memory back a second after its last answer, and what the array pools of .NET keep 40 seconds later.
IDLE_SECONDS = 45


def processes_under(root: int) -> list[int]:
    parents: dict[int, int] = {}
    for entry in os.listdir("/proc"):
        if not entry.isdigit():
            continue
        try:
            with open(f"/proc/{entry}/stat", encoding="utf-8") as stat:
                # The command name is in parentheses and may hold spaces; the parent follows the state.
                fields = stat.read().rsplit(")", 1)[1].split()
            parents[int(entry)] = int(fields[1])
        except (OSError, IndexError, ValueError):
            continue
    found = [root]
    for pid in found:
        found.extend(child for child, parent in parents.items() if parent == pid)
    return found


def private_bytes(pid: int) -> int:
    try:
        with open(f"/proc/{pid}/status", encoding="utf-8") as status:
            for line in status:
                if line.startswith("RssAnon:"):
                    return int(line.split()[1]) * 1024
    except OSError:
        pass
    return 0


def mapped_temporary_files(pid: int, seen: dict[str, int]) -> None:
    try:
        with open(f"/proc/{pid}/maps", encoding="utf-8") as maps:
            for line in maps:
                parts = line.split(maxsplit=5)
                if len(parts) == 6 and "/dumpminer-" in parts[5] and ".tmp" in parts[5]:
                    start, end = (int(address, 16) for address in parts[0].split("-"))
                    seen[parts[4]] = max(seen.get(parts[4], 0), end - start)
    except OSError:
        pass


def command_of(arguments: argparse.Namespace) -> list[str]:
    return arguments.command[1:] if arguments.command[:1] == ["--"] else arguments.command


def run(arguments: argparse.Namespace) -> int:
    command = command_of(arguments)
    started = time.monotonic()
    with open(arguments.stdout, "wb") as stdout:
        process = subprocess.Popen(command, stdout=stdout)
        peak_private = peak_mapped = 0
        while process.poll() is None:
            pids = processes_under(process.pid)
            peak_private = max(peak_private, sum(private_bytes(pid) for pid in pids))
            mapped: dict[str, int] = {}
            for pid in pids:
                mapped_temporary_files(pid, mapped)
            peak_mapped = max(peak_mapped, sum(mapped.values()))
            time.sleep(SAMPLE_SECONDS)
    seconds = time.monotonic() - started
    private_mb = peak_private / 2**20

    problems = []
    if process.returncode != 0:
        problems.append(f"exited with {process.returncode}")
    if arguments.max_seconds and seconds > arguments.max_seconds:
        problems.append(f"took {seconds:.1f} s, more than the limit of {arguments.max_seconds} s")
    if arguments.max_private_mb and private_mb > arguments.max_private_mb:
        problems.append(f"took {private_mb:,.0f} MB of private memory, more than the limit of {arguments.max_private_mb:,} MB")
    if arguments.status:
        status = reported_status(arguments.stdout)
        if status != arguments.status:
            problems.append(f"reported status {status}, not {arguments.status}")

    record(arguments, {
        "name": arguments.name,
        "seconds": round(seconds, 1),
        "peakPrivateMB": round(private_mb),
        "peakMappedMB": round(peak_mapped / 2**20),
        "exitCode": process.returncode,
        "maxSeconds": arguments.max_seconds,
        "maxPrivateMB": arguments.max_private_mb,
        "problems": problems,
    })
    return 0


def ask(engine: subprocess.Popen, number: int, method: str, parameters: dict) -> str | None:
    """Sends the engine one request and waits for its answer. Returns why it failed, or None."""
    try:
        engine.stdin.write(json.dumps({"jsonrpc": "2.0", "id": number, "method": method, "params": parameters}) + "\n")
        engine.stdin.flush()
    except BrokenPipeError:
        return f"{method}: the engine ended"
    for line in engine.stdout:
        message = json.loads(line)
        # Notifications of progress, which have no id, come before the answer.
        if message.get("id") == number:
            return f"{method}: {message['error']['message']}" if "error" in message else None
    return f"{method}: the engine ended"


def idle(arguments: argparse.Namespace) -> int:
    started = time.monotonic()
    engine = subprocess.Popen(command_of(arguments), stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")
    problem = ask(engine, 1, "open", {"path": arguments.dump}) or ask(engine, 2, "analyze", {})
    seconds = time.monotonic() - started
    answered_mb = private_bytes(engine.pid) / 2**20
    if not problem:
        time.sleep(IDLE_SECONDS)
    kept_mb = private_bytes(engine.pid) / 2**20
    engine.communicate()

    problems = [problem] if problem else []
    if arguments.max_private_mb and kept_mb > arguments.max_private_mb:
        problems.append(f"kept {kept_mb:,.0f} MB of private memory, more than the limit of {arguments.max_private_mb:,} MB")
    print(f"{answered_mb:,.0f} MB of private memory with the answer, {kept_mb:,.0f} MB {IDLE_SECONDS} s later")
    record(arguments, {
        "name": arguments.name,
        "seconds": round(seconds, 1),
        "peakPrivateMB": round(kept_mb),
        "peakMappedMB": 0,
        "exitCode": engine.returncode,
        "maxSeconds": 0,
        "maxPrivateMB": arguments.max_private_mb,
        "problems": problems,
    })
    return 0


def record(arguments: argparse.Namespace, result: dict) -> None:
    with open(arguments.results, "a", encoding="utf-8") as results:
        results.write(json.dumps(result) + "\n")
    print(json.dumps(result))
    for problem in result["problems"]:
        print(f"::error title={result['name']}::{problem}")


def reported_status(path: str) -> str | None:
    try:
        with open(path, encoding="utf-8") as output:
            document = json.load(output)
    except (OSError, ValueError):
        return None
    return document.get("status") if isinstance(document, dict) else None


def evaluation_problems(cases: list[dict]) -> list[str]:
    problems = []
    for case in cases:
        name = case["case"]
        if case["status"] != "complete":
            problems.append(f"{name}: the analysis is {case['status']}: {case.get('error') or 'see the rules'}")
        for expected in case["expected"]:
            if not expected["foundBy"]:
                subjects = ", ".join(s.get("id") or s.get("name") or str(s) for s in expected["subjects"])
                problems.append(f"{name}: {expected['problem']} ({subjects}) missed by {', '.join(expected['missedBy']) or 'every rule'}")
        for finding in case["findings"]:
            if finding["verdict"] in ("wrong-subjects", "unexpected"):
                problems.append(f"{name}: {finding['ruleId']} {finding['findingId']} ({finding['problem']}) is {finding['verdict']}")
    return problems


def missed_rules(cases: list[dict]) -> set[str]:
    return {rule for case in cases for expected in case["expected"] if not expected["foundBy"] for rule in expected["missedBy"]}


def explain_misses(rules: set[str], analysis: dict) -> list[str]:
    """What each rule that missed an expected finding concluded in the analysis of the same dump, and what it found."""
    lines = []
    findings = {f["id"]: f for f in analysis.get("findings", [])}
    for rule in analysis.get("rules", []):
        if rule["ruleId"] not in rules:
            continue
        lines.append(f"{rule['ruleId']} {rule['outcome']}: {rule.get('message') or ''}")
        for finding_id in rule.get("findingIds", []):
            finding = findings.get(finding_id, {})
            subjects = ", ".join(s.get("id") or str(s) for s in finding.get("subjects", []))
            lines.append(f"  {finding_id}: {finding.get('message', {}).get('text', '')} [{subjects}]")
    return lines


def evaluation(arguments: argparse.Namespace) -> int:
    with open(arguments.report, encoding="utf-8") as report:
        cases = json.load(report)["cases"]
    problems = evaluation_problems(cases)
    for problem in problems:
        print(f"::error title=Evaluation::{problem}")
    # The analysis of the same dump says why a rule missed: the dump itself stays on the runner.
    if problems and arguments.analysis and os.path.exists(arguments.analysis):
        with open(arguments.analysis, encoding="utf-8") as analysis:
            for line in explain_misses(missed_rules(cases), json.load(analysis)):
                print(line)
    print(f"{len(cases)} cases, {len(problems)} problems")
    return 1 if problems else 0


def check(arguments: argparse.Namespace) -> int:
    with open(arguments.results, encoding="utf-8") as results:
        recorded = [json.loads(line) for line in results if line.strip()]
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as out:
            out.write("\n## Time and memory\n\n")
            out.write("| Command | Time | Limit | Private memory, peak or kept | Limit | Mapped, peak | Result |\n")
            out.write("|---|---:|---:|---:|---:|---:|---|\n")
            for r in recorded:
                seconds_limit = f"{r['maxSeconds']} s" if r["maxSeconds"] else ""
                memory_limit = f"{r['maxPrivateMB']:,} MB" if r["maxPrivateMB"] else ""
                out.write(
                    f"| {r['name']} | {r['seconds']} s | {seconds_limit} | {r['peakPrivateMB']:,} MB | {memory_limit} | "
                    f"{r['peakMappedMB']:,} MB | {'; '.join(r['problems']) or 'ok'} |\n"
                )
    failed = [r["name"] for r in recorded if r["problems"]]
    if failed:
        print(f"::error title=Limits::{', '.join(failed)} failed or passed a limit")
    return 1 if failed else 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="action", required=True)
    measure = commands.add_parser("run")
    measure.add_argument("--name", required=True)
    measure.add_argument("--results", required=True)
    measure.add_argument("--stdout", required=True)
    measure.add_argument("--max-seconds", type=int, default=0)
    measure.add_argument("--max-private-mb", type=int, default=0)
    measure.add_argument("--status")
    measure.add_argument("command", nargs=argparse.REMAINDER)
    measure.set_defaults(handler=run)
    waiting = commands.add_parser("idle")
    waiting.add_argument("--name", required=True)
    waiting.add_argument("--results", required=True)
    waiting.add_argument("--dump", required=True)
    waiting.add_argument("--max-private-mb", type=int, default=0)
    waiting.add_argument("command", nargs=argparse.REMAINDER)
    waiting.set_defaults(handler=idle)
    evaluate = commands.add_parser("evaluation")
    evaluate.add_argument("report")
    evaluate.add_argument("--analysis", help="The analysis report (dumpminer analyze --json) of the same dump, to say why a rule missed.")
    evaluate.set_defaults(handler=evaluation)
    gate = commands.add_parser("check")
    gate.add_argument("--results", required=True)
    gate.set_defaults(handler=check)
    arguments = parser.parse_args(argv)
    return arguments.handler(arguments)


if __name__ == "__main__":
    sys.exit(main())
