# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Packs the practice dump that a release has, and checks what DumpMiner finds in one.

usage: practice_dump.py pack <corpus case> <zip>
       practice_dump.py check [--page <page>] <zip> <command that runs dumpminer>...

pack takes the folder that the corpus generator writes for the scenario tea-shop: the dump, the program's files and the
labels, which are the answers. The process gets an environment of its own there. pack fails all the same when the dump
holds something of the computer it was made on: one of its environment variables, a secret in one, the user's folder, the
folder of the source code or the computer's name.

check unpacks the zip into an empty folder, has dumpminer measure itself on it, and fails unless it finds every answer
and nothing else. With the page of that build, docs/practice.md, it also runs each command of it as a reader would, and
fails unless they say what the page quotes: its block quotes, line by line and in their order.
"""

import argparse
import concurrent.futures
import json
import mmap
import os
import pathlib
import re
import shlex
import shutil
import socket
import subprocess
import sys
import tempfile
import zipfile

SOURCE = pathlib.Path(__file__).resolve().parents[2]

FOLDER = "tea-shop"
DUMP = "dump.dmp"
ANSWERS = "labels.json"
PROGRAM = ["TeaShop.deps.json", "TeaShop.dll", "TeaShop.pdb", "TeaShop.runtimeconfig.json"]

# A download that a reader does not think twice about.
LARGEST = 15 * 1000 * 1000

ADDRESS = re.compile(r"\b0x[0-9a-f]{8,}\b")
SECRET = re.compile(r"TOKEN|SECRET|PASSWORD|CREDENTIAL|_KEY$", re.IGNORECASE)

README = """\
A dump to practise on with DumpMiner
====================================

The tea shop's nightly run mails the receipts of the day's orders. Tonight it crashed. Why?

  dump.dmp     the memory of its process, written by .NET when it crashed, on Linux
  program/     the program's own files
  labels.json  the answers, as DumpMiner's tests read them

    dumpminer analyze dump.dmp --program program

Or open dump.dmp in the desktop app, on Windows or Linux. The walk-through is at
https://github.com/dudikeleti/DumpMiner/blob/{commit}/docs/practice.md

DumpMiner on a Mac opens only the dumps of a Mac. The walk-through says how to make one with this program there.

The shop, its orders and its customers are made up. The program is a part of DumpMiner (Apache License 2.0, LICENSE.txt).
The dump also holds parts of the .NET runtime (MIT License, dotnet/LICENSE.txt and dotnet/ThirdPartyNotices.txt).
"""


class PracticeError(Exception):
    pass


def traces(dump: bytes | mmap.mmap, environment: dict[str, str], folders: list[str], host: str) -> list[str]:
    """What a dump holds of the computer it was made on, by name: a secret is not told."""
    # In a process, each variable comes after the zero that ends the one before.
    found = [f"the environment variable {name}" for name in environment if len(name) > 2 and dump.find(f"\0{name}=".encode()) >= 0]
    found += [f"the value of {name}" for name, value in environment.items() if SECRET.search(name) and len(value) >= 8 and holds(dump, value)]
    found += [f"the folder {folder}" for folder in folders if len(folder) > 1 and holds(dump, folder)]
    # A short name, such as vm, is a part of many words.
    if len(host) >= 6 and holds(dump, host):
        found.append(f"the computer's name, {host}")
    return found


def holds(dump: bytes | mmap.mmap, text: str) -> bool:
    return any(dump.find(text.encode(encoding)) >= 0 for encoding in ("utf-8", "utf-16-le"))


def dotnet_folder() -> pathlib.Path:
    """The .NET that ran the program."""
    if not (dotnet := shutil.which("dotnet")):
        raise PracticeError("there is no dotnet on PATH")
    return pathlib.Path(dotnet).resolve().parent


def pack(case: pathlib.Path, target: pathlib.Path) -> int:
    """Writes the zip and returns its size."""
    license_text = (SOURCE / "LICENSE").read_text(encoding="utf-8")
    program = sorted(path.name for path in (case / "program").iterdir())
    if program != PROGRAM:
        raise PracticeError(f"the program's files are {program}, not {PROGRAM}")
    for name in [DUMP, ANSWERS, *(f"program/{file}" for file in PROGRAM)]:
        with open(case / name, "rb") as file, mmap.mmap(file.fileno(), 0, access=mmap.ACCESS_READ) as content:
            if found := traces(content, dict(os.environ), [str(pathlib.Path.home()), str(SOURCE)], socket.gethostname()):
                raise PracticeError(f"{name} holds {', '.join(found)}")
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        # The walk-through as it was when the dump was made: its quotes are of this dump.
        commit = json.loads((case / ANSWERS).read_text(encoding="utf-8"))["generator"]["version"].partition("+")[2]
        archive.writestr(f"{FOLDER}/README.txt", README.format(commit=commit or "master"))
        archive.writestr(f"{FOLDER}/LICENSE.txt", license_text)
        for name in ["LICENSE.txt", "ThirdPartyNotices.txt"]:
            archive.write(dotnet_folder() / name, f"{FOLDER}/dotnet/{name}")
        for name in [DUMP, ANSWERS, *(f"program/{file}" for file in PROGRAM)]:
            archive.write(case / name, f"{FOLDER}/{name}")
    size = target.stat().st_size
    if size > LARGEST:
        raise PracticeError(f"the zip has {size:,} bytes, more than {LARGEST:,}")
    return size


def mistakes(evaluation: dict) -> list[str]:
    """What an evaluation says that DumpMiner got wrong, or did not get, on the one dump it read."""
    wrong = []
    [case] = evaluation["cases"]
    if case["status"] != "complete":
        wrong.append(f"the analysis is {case['status']}: {case['error']}")
    if not case["expected"]:
        wrong.append("there are no answers")
    wrong += [f"{expected['problem']} was not found" for expected in case["expected"] if not expected["foundBy"]]
    wrong += [f"{finding['ruleId']} is no answer" for finding in case["findings"] if finding["verdict"] not in ("hit", "tolerated")]

    [crash] = case["crashes"]
    if crash["verdict"] != "right" or not crash["originFound"] or crash["unexpected"]:
        wrong.append(f"what was null is {crash['verdict']}: {crash['named']}")
    comparison = crash["comparison"]
    if comparison["verdict"] != "right" or comparison["mistakes"] or sorted(comparison["found"]) != sorted(comparison["traits"]):
        wrong.append(f"the comparison is {comparison['verdict']}: {comparison['mistakes']}, {comparison['found']}")
    usage = crash["usage"]
    if usage["silent"] or sorted(usage["reported"]) != sorted(usage["unchecked"]):
        wrong.append(f"the uses without a check are {usage['reported']}, not {usage['unchecked']}")
    wrong += [f"{name} has {usage[name]}" for name in ("wrong", "settersMissed", "writersMissed", "makersWrong") if usage[name]]
    return wrong


def commands_and_quotes(page: str) -> tuple[list[list[str]], list[list[str]]]:
    """The dumpminer commands of a page, without the dumpminer, and its block quotes, as lines without the empty ones."""
    commands, quotes = [], []
    shell = quoting = False
    for line in page.splitlines():
        if line.startswith("```"):
            shell = line == "```shell"
        elif shell and line.startswith("dumpminer "):
            commands.append(shlex.split(line)[1:])
        if line.startswith(">"):
            if not quoting:
                quotes.append([])
            if text := line[1:].strip():
                quotes[-1].append(text)
        quoting = line.startswith(">")
    return commands, quotes


def says(output: str, quote: list[str]) -> bool:
    """Whether an output has the lines of a quote, in their order, whole or after a label such as F1. Addresses differ from
    dump to dump."""
    lines = iter(ADDRESS.sub("0x\u2026", line.strip()) for line in output.splitlines())
    return all(any(line == text or line.endswith(f" {text}") for line in lines) for text in quote)


def misquotes(commands: list[list[str]], quotes: list[list[str]], outputs: list[str]) -> list[str]:
    wrong = [f"no command of the page says {quote[0]!r}, or not the lines after it" for quote in quotes if not any(says(output, quote) for output in outputs)]
    wrong += [
        f"the page quotes nothing of dumpminer {shlex.join(command)}" for command, output in zip(commands, outputs) if not any(says(output, quote) for quote in quotes)
    ]
    return wrong if commands and quotes else ["the page has no command, or no quote"]


def check(archive: pathlib.Path, page: str | None, dumpminer: list[str]) -> list[str]:
    dumpminer = [str(pathlib.Path(part).resolve()) if pathlib.Path(part).is_file() else part for part in dumpminer]
    with tempfile.TemporaryDirectory() as folder:
        with zipfile.ZipFile(archive) as packed:
            packed.extractall(folder)
        shop = pathlib.Path(folder, FOLDER)

        def output(arguments: list[str]) -> str:
            run = subprocess.run([*dumpminer, *arguments], cwd=shop, stdout=subprocess.PIPE, encoding="utf-8", check=False)
            # Exit code 1: the analysis found a problem.
            if run.returncode not in (0, 1):
                raise PracticeError(f"dumpminer {shlex.join(arguments)} ended with exit code {run.returncode}")
            return run.stdout

        commands, quotes = commands_and_quotes(page or "")
        with concurrent.futures.ThreadPoolExecutor() as pool:
            evaluation, *outputs = pool.map(output, [["eval", str(shop), "--program", "program", "--json"], *commands])
        return mistakes(json.loads(evaluation)) + (misquotes(commands, quotes, outputs) if page else [])


def main() -> int:
    # A quote can have characters that the console of a Windows runner has not.
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    packing = commands.add_parser("pack")
    packing.add_argument("case", type=pathlib.Path)
    packing.add_argument("zip", type=pathlib.Path)
    checking = commands.add_parser("check")
    checking.add_argument("--page", type=pathlib.Path)
    checking.add_argument("zip", type=pathlib.Path)
    checking.add_argument("dumpminer", nargs="+")
    arguments = parser.parse_args()
    try:
        if arguments.command == "pack":
            print(f"{arguments.zip}: {pack(arguments.case, arguments.zip):,} bytes")
            return 0
        wrong = check(arguments.zip, arguments.page and arguments.page.read_text(encoding="utf-8"), arguments.dumpminer)
    except PracticeError as error:
        print(f"::error::{error}.")
        return 1
    for mistake in wrong:
        print(f"::error::{mistake}.")
    if not wrong:
        print("Every answer was found, and nothing else." + (" The commands of the page say what it quotes." if arguments.page else ""))
    return 1 if wrong else 0


if __name__ == "__main__":
    sys.exit(main())
