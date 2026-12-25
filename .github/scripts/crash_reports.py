# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Prints why programs crashed, from the reports that macOS writes: a job's log has no more than the exit code.

  crash_reports.py [--minutes M] [--top N] FOLDER
      Prints the N newest reports of the last M minutes, the newest first: the program, the exception and its signal,
      the memory region of the fault address and the frames of the thread that crashed.

A report (.ips) is a line of JSON about the report, then a JSON object about the crash.
"""

import argparse
import json
import sys
import time
from pathlib import Path

FRAMES = 25


def describe(text: str) -> list[str]:
    about, _, body = text.partition("\n")
    program = json.loads(about).get("app_name", "?")
    crash = json.loads(body)
    lines = [f"{crash.get('procName', program)} ({crash.get('captureTime', 'time unknown')})"]
    for part in ("exception", "termination"):
        if part in crash:
            lines.append(f"  {part}: {json.dumps(crash[part])}")
    if "vmRegionInfo" in crash:
        lines += [f"  {line}" for line in crash["vmRegionInfo"].splitlines()]

    images = crash.get("usedImages", [])
    thread = next((thread for thread in crash.get("threads", []) if thread.get("triggered")), {})
    for frame in thread.get("frames", [])[:FRAMES]:
        index = frame.get("imageIndex", -1)
        image = images[index].get("name", "?") if 0 <= index < len(images) else "?"
        place = f"{frame['symbol']}+{frame.get('symbolLocation', 0)}" if "symbol" in frame else f"+{frame.get('imageOffset', 0):#x}"
        lines.append(f"    {image} {place}")
    return lines


def newest(folder: Path, minutes: float, top: int) -> list[Path]:
    since = time.time() - minutes * 60
    reports = [(report.stat().st_mtime, report) for report in folder.glob("*.ips")]
    return [report for written, report in sorted(reports, reverse=True) if written >= since][:top]


def main(arguments: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--minutes", type=float, default=5)
    parser.add_argument("--top", type=int, default=3)
    options = parser.parse_args(arguments)

    reports = newest(options.folder, options.minutes, options.top)
    if not reports:
        print(f"No program crashed in the last {options.minutes:g} minutes, by the reports in {options.folder}.")
    for report in reports:
        try:
            print("\n".join(describe(report.read_text(encoding="utf-8"))))
        except (ValueError, OSError) as error:
            print(f"{report.name} can't be read: {error}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
