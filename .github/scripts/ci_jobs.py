# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Chooses the CI jobs a pull request needs from the files it changes.

Reads the changed paths, one per line, on standard input. Each path falls in one area:

- docs: documentation that nothing builds, runs or tests: docs/ except docs/rules/ and docs/practice.md, skills/, the
  Markdown files at the root, every README.md, and GitHub's issue and pull request templates.
- desktop: the desktop app (desktop/), which its own jobs build and test against the host on the corpus.
- engine: everything else, including docs/rules/ (built into the engine and read by its tests), docs/practice.md (whose
  commands and quotes a corpus job runs and compares), schemas, goldens, build files and workflows. A path no rule names is engine, so a new kind of file runs every job until it is placed.

Engine runs every job, the .NET tool's among them. Otherwise desktop runs the desktop jobs and docs runs the build on
Linux. No paths at all, as when the changes cannot be listed, run every job. With --all, every job runs whatever the
input.

Writes the choice as name=value lines to $GITHUB_OUTPUT (standard output without it) and a summary to
$GITHUB_STEP_SUMMARY when that is set.
"""

import argparse
import json
import os
import sys
from dataclasses import dataclass

ENGINE = "engine"
DESKTOP = "desktop"
DOCS = "docs"

ALL_SYSTEMS = ["ubuntu-latest", "windows-latest", "macos-latest"]


def area(path: str) -> str:
    """The area of a repository path, with forward slashes."""
    if path.startswith("docs/rules/") or path == "docs/practice.md":
        return ENGINE
    if path.startswith(("docs/", "skills/", ".github/ISSUE_TEMPLATE/")) or path == ".github/PULL_REQUEST_TEMPLATE.md":
        return DOCS
    if ("/" not in path and path.endswith(".md")) or path.endswith("/README.md"):
        return DOCS
    if path.startswith("desktop/"):
        return DESKTOP
    return ENGINE


@dataclass(frozen=True)
class Jobs:
    build_systems: list[str]
    corpus: bool
    desktop: bool
    tool: bool

    def outputs(self) -> dict[str, str]:
        return {
            "build": str(bool(self.build_systems)).lower(),
            "build-systems": json.dumps(self.build_systems),
            "corpus": str(self.corpus).lower(),
            "desktop": str(self.desktop).lower(),
            "tool": str(self.tool).lower(),
        }


EVERY_JOB = Jobs(build_systems=ALL_SYSTEMS, corpus=True, desktop=True, tool=True)


def choose(paths: list[str]) -> Jobs:
    areas = {area(path) for path in paths}
    if not areas or ENGINE in areas:
        return EVERY_JOB
    return Jobs(build_systems=["ubuntu-latest"] if DOCS in areas else [], corpus=False, desktop=DESKTOP in areas, tool=False)


def summary(paths: list[str], jobs: Jobs, everything: bool) -> str:
    lines = ["### Jobs for these changes", ""]
    if everything:
        lines.append("Every job runs: this run is not for a pull request.")
    elif jobs == EVERY_JOB:
        engine = [path for path in paths if area(path) == ENGINE]
        lines.append(
            f"Every job runs: {len(engine)} of the changed files can change the engine, such as `{engine[0]}`."
            if engine
            else "Every job runs: the changed files could not be listed."
        )
    else:
        chosen = []
        if jobs.build_systems:
            chosen.append(f"build and test on {', '.join(jobs.build_systems)}")
        if jobs.desktop:
            chosen.append("the desktop app's jobs")
        lines.append(f"Only {' and '.join(chosen)}: no changed file can change the engine.")
    if paths:
        lines += ["", "| Area | Changed file |", "| --- | --- |"]
        lines += [f"| {area(path)} | `{path}` |" for path in sorted(paths)]
    return "\n".join(lines) + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--all", action="store_true", help="run every job, whatever the changed files")
    arguments = parser.parse_args()

    paths = [line.strip() for line in sys.stdin if line.strip()]
    jobs = EVERY_JOB if arguments.all else choose(paths)

    text = "".join(f"{name}={value}\n" for name, value in jobs.outputs().items())
    if output := os.environ.get("GITHUB_OUTPUT"):
        with open(output, "a", encoding="utf-8") as file:
            file.write(text)
    else:
        sys.stdout.write(text)
    if step_summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(step_summary, "a", encoding="utf-8") as file:
            file.write(summary(paths, jobs, arguments.all))
    return 0


if __name__ == "__main__":
    sys.exit(main())
