"""Launch a built shell several times and record start-up time, transfer time and idle memory.

Each run starts the shell with DM_SPIKE_METRICS pointing at a fresh file. The shell writes it
twice: once the page has rendered the engine's result (phase "rendered"; the page then stays
idle, and the script samples idle memory), and once the page has timed two large transfers
(phase "done"). The script then ends the process tree. Times come from one wall clock: the script's launch time and the shell's own
timestamps are both milliseconds since the Unix epoch on the same machine.

Memory is the sum over the shell's process and every web view process that serves it:
- Windows (WebView2) and Linux (WebKitGTK): descendants of the shell process.
- macOS (WKWebView): WebKit's XPC services are children of launchd, not of the app, so the
  script adds the com.apple.WebKit.* processes that started after the shell did.
USS is the memory only these processes use; RSS also counts shared libraries. macOS gives USS
only to root, so there the script records each process's footprint (`footprint`), the measure
Activity Monitor shows.
"""

import argparse
import json
import os
import platform
import statistics
import subprocess
import sys
import tempfile
import time

import psutil


def tree(root: psutil.Process, launched: float) -> list[psutil.Process]:
    processes = [root]
    try:
        processes += root.children(recursive=True)
    except psutil.NoSuchProcess:
        pass
    if sys.platform == "darwin":
        # Only this user's WebKit services: the system runs its own, which belong to no shell.
        user = os.getuid()
        for process in psutil.process_iter(["name", "create_time", "uids"]):
            name = process.info["name"] or ""
            uids = process.info["uids"]
            if (name.startswith("com.apple.WebKit") and uids is not None and uids.real == user
                    and process.info["create_time"] >= launched - 1):
                processes.append(process)
    return processes


def footprint(pid: int) -> int | None:
    """macOS's own measure of a process's memory (what Activity Monitor shows); USS needs root there."""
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
    total_rss = total_uss = 0
    rows = []
    for process in processes:
        try:
            name = process.name()
            info = process.memory_info()
            try:
                uss = process.memory_full_info().uss
            except (psutil.AccessDenied, AttributeError):
                uss = footprint(process.pid) if sys.platform == "darwin" else None
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            continue
        total_rss += info.rss
        if uss is not None:
            total_uss += uss
        rows.append({"name": name, "pid": process.pid, "rssBytes": info.rss, "ussBytes": uss})
    return {"rssBytes": total_rss, "ussBytes": total_uss if all(row["ussBytes"] is not None for row in rows) else None,
            "processes": rows}


def end(processes: list[psutil.Process]) -> None:
    for process in reversed(processes):
        try:
            process.kill()
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            pass
    psutil.wait_procs(processes, timeout=10)


def read_metrics(path: str) -> dict | None:
    try:
        with open(path, encoding="utf-8") as file:
            return json.load(file)
    except (FileNotFoundError, json.JSONDecodeError):
        return None
    except PermissionError:
        # Windows refuses the open while the shell renames a new version over the file; read it next time.
        return None


def wait_for_phase(path: str, phases: set[str], process: subprocess.Popen, deadline: float) -> dict:
    while True:
        metrics = read_metrics(path)
        if metrics and metrics.get("phase") in phases | {"failed"}:
            if metrics["phase"] == "failed":
                raise RuntimeError(f"The page reported an error: {metrics.get('error')}")
            return metrics
        if process.poll() is not None:
            crash = path + ".crash"
            detail = open(crash, encoding="utf-8").read() if os.path.exists(crash) else "no crash report"
            raise RuntimeError(f"The shell exited with {process.returncode} before it reached {sorted(phases)}: {detail}")
        if time.time() > deadline:
            raise TimeoutError(f"The shell did not reach {sorted(phases)} in time.")
        time.sleep(0.02)


def run_once(command: list[str], dump: str | None, settle: float, timeout: float) -> dict:
    with tempfile.TemporaryDirectory() as folder:
        metrics_path = os.path.join(folder, "metrics.json")
        # The page stays idle twice as long as the script waits, so the sample falls inside the idle time.
        environment = dict(os.environ, DM_SPIKE_METRICS=metrics_path, DM_SPIKE_SETTLE_MS=str(int(settle * 2000)))
        if dump:
            environment["DM_SPIKE_DUMP"] = dump
        launched = time.time()
        process = subprocess.Popen(command, env=environment)
        root = psutil.Process(process.pid)
        deadline = launched + timeout
        try:
            wait_for_phase(metrics_path, {"rendered", "done"}, process, deadline)
            time.sleep(settle)
            idle = memory(tree(root, launched))
            metrics = wait_for_phase(metrics_path, {"done"}, process, deadline)
            busy = memory(tree(root, launched))
        finally:
            end(tree(root, launched))
        launched_ms = launched * 1000
        return {
            "readyMs": metrics["readyEpochMs"] - launched_ms,
            "renderedMs": metrics["renderedEpochMs"] - launched_ms,
            "engineMs": metrics.get("engineMs"),
            "ipc1MiBMs": metrics.get("ipc1MiBMs"),
            "ipc10MiBMs": metrics.get("ipc10MiBMs"),
            "idleRssBytes": idle["rssBytes"],
            "idleUssBytes": idle["ussBytes"],
            "afterTransfersUssBytes": busy["ussBytes"],
            "idleProcesses": idle["processes"],
            "userAgent": metrics.get("userAgent"),
        }


def summarize(runs: list[dict]) -> dict:
    def median(key: str, values: list[dict]) -> float | None:
        numbers = [run[key] for run in values if run.get(key) is not None]
        return statistics.median(numbers) if numbers else None

    keys = ["readyMs", "renderedMs", "engineMs", "ipc1MiBMs", "ipc10MiBMs", "idleRssBytes", "idleUssBytes", "afterTransfersUssBytes"]
    return {
        "median": {key: median(key, runs) for key in keys},
        "min": {key: min((run[key] for run in runs if run.get(key) is not None), default=None) for key in keys},
        "max": {key: max((run[key] for run in runs if run.get(key) is not None), default=None) for key in keys},
        "runs": len(runs),
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--shell", action="append", required=True, metavar="NAME=EXECUTABLE",
                        help="A shell to measure; repeat for each shell. Runs alternate between shells.")
    parser.add_argument("--runs", type=int, default=6, help="Measured runs per shell, after one unmeasured warm-up run each.")
    parser.add_argument("--dump", help="Dump for the engine to analyse; without it the engine lists its rules.")
    parser.add_argument("--settle", type=float, default=3.0, help="Seconds to wait before sampling idle memory.")
    parser.add_argument("--timeout", type=float, default=180.0)
    parser.add_argument("--output", required=True)
    options = parser.parse_args()
    shells = dict(entry.split("=", 1) for entry in options.shell)

    # The first launch of anything that uses the system web view loads it from disk, which would
    # favour whichever shell runs second; one warm-up run of each makes the runs comparable.
    for name, executable in shells.items():
        run_once([executable], options.dump, options.settle, options.timeout)
        print(f"{name} warm-up run done", flush=True)

    runs: dict[str, list[dict]] = {name: [] for name in shells}
    for index in range(options.runs):
        for name, executable in shells.items():
            result = run_once([executable], options.dump, options.settle, options.timeout)
            print(f"{name} run {index + 1}: ready {result['readyMs']:.0f} ms, rendered {result['renderedMs']:.0f} ms, "
                  f"engine {result['engineMs']:.0f} ms, 10 MiB {result['ipc10MiBMs']:.0f} ms, "
                  f"idle USS {(result['idleUssBytes'] or 0) / 2**20:.1f} MiB, RSS {result['idleRssBytes'] / 2**20:.1f} MiB, "
                  f"{len(result['idleProcesses'])} processes", flush=True)
            runs[name].append(result)

    document = {
        "os": platform.system(),
        "osVersion": platform.version(),
        "platform": platform.platform(),
        "machine": platform.machine(),
        "cpus": psutil.cpu_count(),
        "memoryBytes": psutil.virtual_memory().total,
        "dump": os.path.basename(options.dump) if options.dump else None,
        "shells": {name: {"summary": summarize(results), "runs": results} for name, results in runs.items()},
    }
    with open(options.output, "w", encoding="utf-8") as file:
        json.dump(document, file, indent=2)
    return 0


if __name__ == "__main__":
    sys.exit(main())
