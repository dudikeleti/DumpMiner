"""Launches a launch-test build of the app several times and measures what the desktop app's performance gate names.

Each run opens a dump (DUMPMINER_LAUNCH_TEST_DUMP) and stays idle after the analysis (DUMPMINER_LAUNCH_TEST_IDLE_MS),
and the page prints measurements on the way (src-tauri/src/smoke.rs):

- first paint: from the launch to the page's first contentful paint, or to the open screen when the web view does
  not report paints; and from the launch to the open screen, painted and ready for a dump;
- progress: for each rule, from its progress reaching the page to the paint that shows it;
- idle memory: once the page is idle, the memory that only the app's processes use (USS): the shell, the web view's
  processes, the host and its engine. macOS gives USS only to root, so there it is each process's footprint, the
  measure Activity Monitor shows.

The first launch of a web view loads it from disk, so a first run that only shows the open screen is left out. Times
come from one wall clock: the script's launch time and the page's time origin, both milliseconds since the Unix epoch.
On Linux, run the script inside the display and D-Bus session the app needs (`dbus-run-session -- xvfb-run -a python3
...`), so that starting them is not counted.

Needs psutil. Prints a table, appends it to $GITHUB_STEP_SUMMARY when set, and writes the results as JSON with --out.
With --budgets, a JSON file of limits by system (sys.platform), it fails when a measure passes its system's limit. A
time limit applies to the fastest run, which one slow launch cannot move, while a change that slows the app slows every
run. A slower machine slows every run too, so only a system whose runners launch at a steady speed should have time
limits. A memory limit applies to the median.
"""

import argparse
import json
import os
import statistics
import subprocess
import sys
import tempfile
import threading
import time

import psutil

MARK = "launch test mark: "
REPORT = "launch test: "
MIB = 1024 * 1024

# What a budget can limit: how the table names it, its unit, and the measure of the summary the limit applies to.
BUDGETED = {
    "firstPaintMs": ("First paint after launch, fastest run", "ms", "fastestFirstPaintMs"),
    "openScreenMs": ("Open screen ready after launch, fastest run", "ms", "fastestOpenScreenMs"),
    "idleMemoryMiB": ("Idle memory after one analysis", "MiB", "idleMemoryMiB"),
}


def app_processes(app: psutil.Process, launched: float) -> list[psutil.Process]:
    """The app and every process that serves it: its descendants, and on macOS the WebKit services it started."""
    processes = [app]
    try:
        processes += app.children(recursive=True)
    except psutil.NoSuchProcess:
        pass
    if sys.platform == "darwin":
        # WebKit's XPC services are children of launchd, not of the app; the system runs its own, which belong to no app.
        user = os.getuid()
        for process in psutil.process_iter(["name", "create_time", "uids"]):
            name = process.info["name"] or ""
            uids = process.info["uids"]
            if name.startswith("com.apple.WebKit") and uids is not None and uids.real == user and process.info["create_time"] >= launched - 1:
                processes.append(process)
    return processes


def footprint(pid: int) -> int | None:
    with tempfile.TemporaryDirectory() as folder:
        path = os.path.join(folder, "footprint.json")
        try:
            subprocess.run(["footprint", "-j", path, "-p", str(pid)], capture_output=True, check=True, timeout=60)
            with open(path, encoding="utf-8") as file:
                document = json.load(file)
        except (OSError, subprocess.SubprocessError, json.JSONDecodeError):
            return None
    for process in document.get("processes", []):
        if process.get("pid") == pid:
            value = process.get("footprint") or process.get("phys_footprint")
            return int(value) if isinstance(value, (int, float)) else None
    return None


def memory(processes: list[psutil.Process]) -> dict:
    rows = []
    for process in processes:
        try:
            name = process.name()
            try:
                private = process.memory_full_info().uss
            except (psutil.AccessDenied, AttributeError):
                private = footprint(process.pid) if sys.platform == "darwin" else None
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            continue
        rows.append({"name": name, "pid": process.pid, "bytes": private})
    known = [row["bytes"] for row in rows if row["bytes"] is not None]
    # The host and its engines are the dumpminer executable; the shell is dumpminer-desktop.
    dumpminer = [row["bytes"] for row in rows if row["bytes"] is not None and row["name"].lower() in ("dumpminer", "dumpminer.exe")]
    return {
        "measure": "footprint" if sys.platform == "darwin" else "uss",
        "totalBytes": sum(known) if len(known) == len(rows) else None,
        "hostAndEnginesBytes": sum(dumpminer),
        "processes": rows,
    }


def run_once(app: str, dump: str | None, idle_ms: int, settle: float, timeout: float) -> dict:
    environment = dict(os.environ)
    environment.pop("DUMPMINER_LAUNCH_TEST_DUMP", None)
    if dump is not None:
        environment["DUMPMINER_LAUNCH_TEST_DUMP"] = dump
        environment["DUMPMINER_LAUNCH_TEST_IDLE_MS"] = str(idle_ms)

    marks: dict[str, dict] = {}
    report: dict | None = None
    sampled = threading.Event()
    result: dict = {}

    launched = time.time()
    process = subprocess.Popen([app], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=environment, text=True, encoding="utf-8", errors="replace")
    root = psutil.Process(process.pid)

    def sample() -> None:
        time.sleep(settle)
        result["idle"] = memory(app_processes(root, launched))
        sampled.set()

    timer = threading.Timer(timeout, process.kill)
    timer.start()
    try:
        assert process.stdout is not None
        for line in process.stdout:
            line = line.rstrip("\n")
            if line.startswith(MARK):
                mark = json.loads(line[len(MARK):])
                marks[mark["name"]] = mark
                if mark["name"] == "idle":
                    threading.Thread(target=sample, daemon=True).start()
            elif line.startswith(REPORT) and line[len(REPORT):].startswith("{"):
                report = json.loads(line[len(REPORT):])
        process.wait()
    finally:
        timer.cancel()

    if report is None:
        raise RuntimeError(f"The app exited with {process.returncode} without a report.")
    if "open" not in marks:
        raise RuntimeError("The page did not say when it showed the open screen.")
    if dump is not None:
        if report.get("phase") != "done":
            raise RuntimeError(f"The analysis did not end: {report}")
        if "idle" not in marks or not sampled.wait(10):
            raise RuntimeError("The page did not stay idle long enough to sample its memory.")

    opened = marks["open"]
    origin = opened["timeOriginEpochMs"] - launched * 1000
    paint = opened["firstContentfulPaintMs"]
    result.update({
        "firstPaintMs": round(origin + (paint if paint is not None else opened["shownMs"])),
        "firstPaintIsContentfulPaint": paint is not None,
        "openScreenMs": round(origin + opened["shownMs"]),
        "report": report,
    })
    if dump is not None:
        result["progressPaintMs"] = marks["idle"]["progressPaintMs"]
    return result


def median(values: list[float]) -> float | None:
    return statistics.median(values) if values else None


def read_budgets(path: str) -> dict[str, float]:
    """This system's limits from a file of limits by system; keys that start with $ are notes."""
    with open(path, encoding="utf-8") as file:
        document = json.load(file)
    limits = {key: value for key, value in document.get(sys.platform, {}).items() if not key.startswith("$")}
    unknown = sorted(set(limits) - set(BUDGETED))
    if unknown:
        raise ValueError(f"{path} limits {', '.join(unknown)} on {sys.platform}, which the script does not measure.")
    return limits


def over_budget(summary: dict, limits: dict[str, float]) -> list[str]:
    """What passed its limit, or was not measured although it has one."""
    problems = []
    for key, limit in limits.items():
        label, unit, measure = BUDGETED[key]
        value = summary.get(measure)
        if value is None:
            problems.append(f"{label}: not measured, budget {limit:,.0f} {unit}")
        elif value > limit:
            problems.append(f"{label}: {value:,.0f} {unit}, budget {limit:,.0f} {unit}")
    return problems


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("app", help="the launch-test build of the app")
    parser.add_argument("dump", help="a dump for the app to open")
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--idle-ms", type=int, default=8000, help="how long the page stays idle after the analysis")
    parser.add_argument("--settle", type=float, default=3.0, help="seconds of idleness before the memory is sampled")
    parser.add_argument("--timeout", type=float, default=300.0, help="seconds a run may take")
    parser.add_argument("--out", help="where to write the results as JSON")
    parser.add_argument("--budgets", help="a JSON file of limits by system; fails when a measure passes one")
    arguments = parser.parse_args()
    limits = read_budgets(arguments.budgets) if arguments.budgets else {}

    run_once(arguments.app, None, 0, 0, arguments.timeout)
    runs = [run_once(arguments.app, arguments.dump, arguments.idle_ms, arguments.settle, arguments.timeout) for _ in range(arguments.runs)]

    progress = [ms for run in runs for ms in run["progressPaintMs"]]
    summary = {
        "system": sys.platform,
        "runs": len(runs),
        "firstPaintMs": median([run["firstPaintMs"] for run in runs]),
        "fastestFirstPaintMs": min(run["firstPaintMs"] for run in runs),
        "firstPaintIsContentfulPaint": all(run["firstPaintIsContentfulPaint"] for run in runs),
        "openScreenMs": median([run["openScreenMs"] for run in runs]),
        "fastestOpenScreenMs": min(run["openScreenMs"] for run in runs),
        "idleMemoryMiB": median([run["idle"]["totalBytes"] / MIB for run in runs if run["idle"]["totalBytes"] is not None]),
        "idleHostAndEnginesMiB": median([run["idle"]["hostAndEnginesBytes"] / MIB for run in runs]),
        "idleMemoryMeasure": runs[0]["idle"]["measure"],
        "progressPaintMaxMs": max(progress) if progress else None,
        "progressPaintMedianMs": median(progress),
        "progressCount": len(progress),
    }

    def number(value: float | None, unit: str) -> str:
        return "n/a" if value is None else f"{value:,.0f} {unit}"

    def budget(key: str, applies_to: str) -> str:
        return f"{number(limits[key], BUDGETED[key][1])} on the {applies_to}" if key in limits else "none"

    problems = over_budget(summary, limits)
    table = "\n".join([
        f"### Desktop app launch on {sys.platform} ({len(runs)} runs after a warm-up launch)",
        "",
        "| Measure | Median | Fastest | Budget |",
        "|---|---|---|---|",
        f"| First paint after launch{'' if summary['firstPaintIsContentfulPaint'] else ' (open screen: no paint timing in this web view)'} | {number(summary['firstPaintMs'], 'ms')} | {number(summary['fastestFirstPaintMs'], 'ms')} | {budget('firstPaintMs', 'fastest')} |",
        f"| Open screen ready after launch | {number(summary['openScreenMs'], 'ms')} | {number(summary['fastestOpenScreenMs'], 'ms')} | {budget('openScreenMs', 'fastest')} |",
        f"| Idle memory after one analysis ({summary['idleMemoryMeasure']}) | {number(summary['idleMemoryMiB'], 'MiB')} | | {budget('idleMemoryMiB', 'median')} |",
        f"| of which host and engine | {number(summary['idleHostAndEnginesMiB'], 'MiB')} | | none |",
        f"| Progress from the host to the screen, slowest of {summary['progressCount']} | {number(summary['progressPaintMaxMs'], 'ms')} | | none |",
        f"| Progress from the host to the screen, median | {number(summary['progressPaintMedianMs'], 'ms')} | | none |",
        "",
        *([f"Over budget: {problem}." for problem in problems] + [""] if problems else []),
    ])
    print(table)
    for index, run in enumerate(runs, 1):
        processes = ", ".join(f"{row['name']} {number(None if row['bytes'] is None else row['bytes'] / MIB, 'MiB')}" for row in run["idle"]["processes"])
        print(f"run {index}: first paint {run['firstPaintMs']} ms, open screen {run['openScreenMs']} ms, idle: {processes}")
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as file:
            file.write(table + "\n")
    if arguments.out:
        with open(arguments.out, "w", encoding="utf-8") as file:
            json.dump({"summary": summary, "runs": runs}, file, indent=2)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
