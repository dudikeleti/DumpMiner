# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Checks that a dump gives the same reports on a computer that did not write it.

usage: other_computer.py read <dumpminer.dll> <corpus> <reports> [--program <folder>]
       other_computer.py compare <reports of the writer> <reports of the reader> [--other-system]

read runs `analyze` on the dump of every corpus case, every command that reads a dump on those of DEEP, and `eval` on
the corpus, and writes their JSON into <reports>. The computer that wrote the corpus reads it without --program, from
the files the program ran from; another one, which does not have them, names their folder.

compare lists every value that differs between the two, grouped by command and property, and exits with 1 when there
is any. What says where or when the tool ran, or from which copy of a file it read what both copies hold, does not count.

With --other-system, neither does what the reports say of assemblies that the process never loaded. The dump has no
build of them to look for, so the decompiler reads them only in the runtime's own folder, which a computer has for its
own system. The code it writes still has to be the same.
"""

import argparse
import collections
import concurrent.futures
import json
import pathlib
import re
import subprocess
import sys
import tempfile

# Cases that between them hold a crash in managed, unmanaged and runtime code, waits of every kind, async calls, code a
# profiler wrote, delegates, and every shape of object, on both runtimes.
DEEP = [
    "aspnetcore-slow-dependency.net11.0",
    "async-dropped-feeds.net11.0-runtime-async",
    "async-hang.net10.0",
    "async-lock-leak.net10.0",
    "async-lock-leak.net11.0",
    "deadlock.net11.0",
    "delegate-kinds.net11.0",
    "memory-shapes.net11.0",
    "native-crash.net11.0",
    "native-waits.net11.0",
    "object-headers.net11.0",
    "pool-consumers.net10.0",
    "profiler-rewritten-il.net11.0",
    "sleeping-pool.net10.0",
    "stack-overflow.net11.0",
    "type-layouts.net11.0",
    "unhandled-exception.net10.0",
    "unhandled-exception.net11.0",
]

PROGRAM = "DumpMiner.Corpus.dll"

COMMANDS = {
    "info": [],
    "modules": ["--image"],
    "memory": [],
    "retained": [],
    "threads": [],
    "locks": [],
    "types": [],
    "objects": ["--min-bytes", "20000"],
    "query": ["--ready", "biggest-collections"],
    "fields": ["--type", "System.Exception"],
    "handles": [],
    "finalizer": [],
    "segments": [],
    "strings": [],
    "sync-blocks": [],
    "verify-heap": [],
    "exceptions": [],
    "out-of-memory": [],
    "threadpool": [],
    "timers": [],
    "async": [],
    "runtime": [],
    "reproduce": [],
    "metadata": [PROGRAM],
    "decompile": [f"{PROGRAM}!DumpMiner.Corpus.ScenarioContext"],
}

# How many threads' stacks are read whole, and how many of the program's methods on them.
STACKS = 4
METHODS = 4

# The most seconds one command may take on a corpus dump, which it reads in a few.
TIMEOUT = 600


def run(tool: str, command: str, arguments: list[str], target: pathlib.Path) -> int:
    """Runs a command that writes JSON and keeps what it wrote; returns its exit code."""
    process = subprocess.Popen(
        ["dotnet", tool, command, *arguments, "--json"], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace"
    )
    try:
        stdout, stderr = process.communicate(timeout=TIMEOUT)
    except subprocess.TimeoutExpired:
        print(f"::group::{target.name}: no answer within {TIMEOUT} s\n{stacks(tool, process.pid)}\n::endgroup::", flush=True)
        process.kill()
        process.communicate()
        raise
    target.write_text(stdout, encoding="utf-8", newline="\n")
    if process.returncode not in (0, 1):
        print(f"{target.name}: exit code {process.returncode}: {stderr.strip()[-500:]}", flush=True)
    return process.returncode


def stacks(tool: str, command: int) -> str:
    """What a command that does not end waits for, and the engine process it reads the dump in: their threads and async
    calls, as dumpminer itself reads them from dumps of the two processes. On Linux alone."""
    if sys.platform != "linux":
        return "The stacks are read only on Linux."

    def output(*arguments: str) -> str:
        try:
            done = subprocess.run(arguments, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace", timeout=120, check=False)
            return done.stdout.strip()
        except (OSError, subprocess.TimeoutExpired) as error:
            return str(error)

    engines = output("pgrep", "--parent", str(command)).split()
    shown = []
    with tempfile.TemporaryDirectory() as folder:
        for process in [str(command), *engines]:
            maps = pathlib.Path("/proc", process, "maps")
            runtime = re.search(r"\S+(?=/libcoreclr\.so$)", maps.read_text(encoding="utf-8"), re.MULTILINE) if maps.exists() else None
            if runtime is None:
                shown.append(f"Process {process} has no .NET runtime, or ended.")
                continue
            dump = str(pathlib.Path(folder, f"{process}.dmp"))
            shown.append(output("sudo", f"{runtime[0]}/createdump", "--withheap", "--name", dump, process))
            output("sudo", "chmod", "a+r", dump)
            shown += [output("dotnet", tool, view, dump, "--offline") for view in ("threads", "async")]
    return "\n".join(shown)


def read_json(path: pathlib.Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8"))


def program_methods(stacks: list[dict]) -> list[str]:
    """The descriptors of the program's own methods on the stacks, each once, in the order they show."""
    frames = (frame for stack in stacks for frame in (stack.get("frames") or {}).get("items", []))
    methods = (frame["method"]["methodDesc"] for frame in frames if frame.get("module") == PROGRAM and frame.get("method"))
    return list(dict.fromkeys(methods))[:METHODS]


def read(tool: str, corpus: pathlib.Path, reports: pathlib.Path, program: str | None) -> int:
    reports.mkdir(parents=True, exist_ok=True)
    given = ["--program", program] if program else []
    cases = {dump.parent.name: dump for dump in sorted(corpus.rglob("dump.dmp"))}
    if missing := [case for case in DEEP if case not in cases]:
        print(f"::error::The corpus lacks {', '.join(missing)}.")
        return 1

    codes = {}

    def report(name: str, command: str, arguments: list[str]) -> dict:
        target = reports / f"{name}.json"
        codes[name] = run(tool, command, [*arguments, *given], target)
        return read_json(target)

    def every_command(case: str) -> None:
        dump = str(cases[case])
        for command, arguments in COMMANDS.items():
            report(f"{case}.{command}", command, [dump, *arguments])
        threads = [group["threads"][0]["managedThreadId"] for group in read_json(reports / f"{case}.threads.json")["groups"]]
        stacks = [report(f"{case}.stack-{thread}", "stack", [dump, "--thread", str(thread), "--top", "0"]) for thread in threads[:STACKS]]
        for number, method in enumerate(program_methods(stacks)):
            report(f"{case}.method-{number}", "method", [dump, method])
            report(f"{case}.csharp-{number}", "decompile", [dump, method])

    with concurrent.futures.ThreadPoolExecutor() as pool:
        work = [pool.submit(report, f"{case}.analyze", "analyze", [str(dump)]) for case, dump in cases.items()]
        work += [pool.submit(every_command, case) for case in DEEP]
        for done in concurrent.futures.as_completed(work):
            done.result()
    report("corpus.eval", "eval", [str(corpus)])
    (reports / "all.exit-codes.json").write_text(json.dumps(codes, indent=1, sort_keys=True), encoding="utf-8", newline="\n")
    print(f"{len(cases)} dumps read, {len(codes)} reports written.")
    return 0


# Where and when the tool ran, where it found a file whose build the dump records, and what only the file itself holds:
# a loaded image has no signature, and another copy of the same build can have one of its own.
PLACE_AND_TIME = re.compile(
    r"""
      ^\.(tool|timing)\.
    | (^|\.)(durationMs|elapsedMs)$
    | ^\.dump\.(path|programFiles\.folder)$
    | \.(dac\.(path|source|verification)|dacNotes|symbolNotes)(\.|\[|$)
    | ^\.sandbox\.kind$
    | ^\.images\[\d+\]\.signature\.(held|certificateType)$
    """,
    re.VERBOSE,
)

# The copy of a file that each computer read, of which the name counts.
COPY = re.compile(r"\.(readOnThisMachine\[\d+\]\.path|images\[\d+\]\.sourcePath|program\[\d+\]\.path)$")

# How a file that both computers read was looked for, and that it is another copy of the build than the process's.
LOOKUP_NOTES = re.compile(r"^(Downloaded|Found|Tried to download) | has the same build but is not the very file the process loaded: ")

# A file that a report may lack because of the network, not because of DumpMiner.
FAILED_DOWNLOAD = re.compile(r"^(Could not|Tried to) download | answered \d{3} ")

# What a report says of assemblies that the process never loaded.
NEVER_LOADED = "readOnThisMachine"
NEVER_LOADED_NOTES = ("The process had not loaded ", "Neither the dump nor this machine holds ")

# The same file, said to be where each computer has it.
PLACES = {"on this machine", "in the program's folder", "in the symbol cache", "from a symbol server"}
SOURCES = {"local-file", "program-folder", "symbol-cache", "symbol-server"}


def values(document: object, path: str = "") -> dict[str, object]:
    """Every value of a JSON document by its path; a list's length too, so that a missing item shows as one."""
    if isinstance(document, dict):
        return {key: value for name, item in document.items() for key, value in values(item, f"{path}.{name}").items()}
    if isinstance(document, list):
        found = {f"{path}.count": len(document)}
        for index, item in enumerate(document):
            found.update(values(item, f"{path}[{index}]"))
        return found
    return {path: document}


def comparable(document: object) -> dict[str, object]:
    return {path: without_place(path, value) for path, value in values(without_lookups(document)).items() if not PLACE_AND_TIME.search(path)}


def without_lookups(report: object) -> object:
    if not isinstance(report, dict) or not isinstance(report.get("images"), list):
        return report
    return {**report, "images": [{**image, "notes": [note for note in image["notes"] if not LOOKUP_NOTES.search(note)]} for image in report["images"]]}


def without_place(path: str, value: object) -> object:
    if not isinstance(value, str):
        return value
    if COPY.search(path):
        # The symbol cache keeps names in lower case, as symbol servers do.
        return re.split(r"[/\\]", value)[-1].lower()
    if value in SOURCES:
        return "file"
    for place in PLACES:
        value = value.replace(place, "in a file")
    return value


def without_never_loaded(report: dict) -> dict:
    notes = [note for note in report.get("notes") or [] if not note.startswith(NEVER_LOADED_NOTES)]
    return {name: notes if name == "notes" else value for name, value in report.items() if name != NEVER_LOADED}


def failed_downloads(path: pathlib.Path) -> list[str]:
    dump = read_json(path).get("dump") if path.exists() else None
    return [note for note in (dump or {}).get("symbolNotes") or [] if FAILED_DOWNLOAD.search(note)]


def command_of(report: str) -> str:
    """The command that wrote a report named <case>.<command>[-<number>].json."""
    return re.sub(r"-\d+$", "", report.removesuffix(".json").rsplit(".", 1)[-1])


def differences(writer: pathlib.Path, reader: pathlib.Path, other_system: bool = False) -> tuple[collections.Counter, dict[tuple[str, str], list[tuple[str, str, object, object]]]]:
    """How many reports there are of each command, and the values that differ by command and property."""
    compared: collections.Counter = collections.Counter()
    found = collections.defaultdict(list)
    for name in sorted({path.name for side in (writer, reader) for path in side.glob("*.json")}):
        command = command_of(name)
        compared[command] += 1
        if not (writer / name).exists() or not (reader / name).exists():
            found[command, "(the report)"].append((name, "", (writer / name).exists(), (reader / name).exists()))
            continue
        reports = [read_json(side / name) for side in (writer, reader)]
        left, right = (comparable(without_never_loaded(report) if other_system else report) for report in reports)
        for path in sorted(left.keys() | right.keys()):
            ours, theirs = left.get(path, "(none)"), right.get(path, "(none)")
            if ours != theirs:
                found[command, re.sub(r"\[\d+\]", "[]", path)].append((name, path, ours, theirs))
    return compared, dict(found)


def compare(writer: pathlib.Path, reader: pathlib.Path, other_system: bool = False) -> int:
    compared, found = differences(writer, reader, other_system)
    if not compared:
        print("::error::There are no reports to compare.")
        return 1

    differing = collections.Counter(command for command, report in {(command, row[0]) for (command, _), rows in found.items() for row in rows})
    print("| Command | Reports | Different |\n| --- | ---: | ---: |")
    for command in sorted(compared):
        print(f"| {command} | {compared[command]} | {differing[command]} |")
    for (command, path), rows in sorted(found.items(), key=lambda item: (item[0][0], -len(item[1]))):
        print(f"\n{command} {path}: {len(rows)} in {len({row[0] for row in rows})} reports")
        for name, place, ours, theirs in rows[:3]:
            print(f"  {name} {place}\n    written there: {str(ours)[:400]}\n    read here    : {str(theirs)[:400]}")
    for name in sorted({row[0] for rows in found.values() for row in rows}):
        for note in failed_downloads(reader / name):
            print(f"\n{name}: a download failed here: {note}")
    if found:
        print(f"\n::error::{sum(differing.values())} of {sum(compared.values())} reports differ from those of the computer that wrote the dumps.")
        return 1
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest="command", required=True)
    reading = commands.add_parser("read")
    reading.add_argument("tool")
    reading.add_argument("corpus", type=pathlib.Path)
    reading.add_argument("reports", type=pathlib.Path)
    reading.add_argument("--program")
    comparing = commands.add_parser("compare")
    comparing.add_argument("writer", type=pathlib.Path)
    comparing.add_argument("reader", type=pathlib.Path)
    comparing.add_argument("--other-system", action="store_true")
    arguments = parser.parse_args()
    if arguments.command == "read":
        return read(arguments.tool, arguments.corpus, arguments.reports, arguments.program)
    return compare(arguments.writer, arguments.reader, arguments.other_system)


if __name__ == "__main__":
    sys.exit(main())
